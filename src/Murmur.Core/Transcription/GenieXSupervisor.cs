using Murmur.Core.Audio;
using Murmur.Core.Settings;

namespace Murmur.Core.Transcription;

public enum SpeechStatus
{
    Checking,
    StartingServer,
    LoadingModel,
    Ready,
    /// <summary>GenieX isn't running and Murmur may not start it.</summary>
    NotRunning,
    /// <summary>geniex.exe could not be found.</summary>
    NotFound,
    Failed,
}

/// <summary>Where the speech engine stands, in words for the tray.</summary>
public sealed record SpeechState(SpeechStatus Status, string Message)
{
    public bool IsReady => Status == SpeechStatus.Ready;
    public bool IsBusy => Status is SpeechStatus.Checking or SpeechStatus.StartingServer or SpeechStatus.LoadingModel;
}

/// <summary>The GenieX server as the supervisor sees it.</summary>
public interface IGenieXServer : ITranscriber
{
    Task<bool> IsUpAsync(CancellationToken ct);
}

/// <summary>Finds and starts geniex.exe. The Windows app does the real work.</summary>
public interface IGenieXLauncher
{
    /// <summary>Full path to geniex.exe, or null when it can't be found.</summary>
    string? Find(string? configuredPath);

    /// <summary>Starts `geniex serve` in the background with GGML_HEXAGON_HOSTBUF=0.</summary>
    void Launch(string exePath);
}

/// <summary>
/// Gets GenieX ready before the first dictation: starts the server when it
/// isn't running (if allowed), then sends a short silent clip so the model is
/// loaded on the NPU. A cold load took about 10 s in the M1 gate.
/// </summary>
public sealed class GenieXSupervisor
{
    private readonly IGenieXLauncher _launcher;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private Task _running = Task.CompletedTask;

    public GenieXSupervisor(IGenieXLauncher launcher, TimeProvider? time = null)
    {
        _launcher = launcher;
        _time = time ?? TimeProvider.System;
    }

    public TimeSpan StartTimeout { get; set; } = TimeSpan.FromSeconds(120);
    public TimeSpan WarmUpTimeout { get; set; } = TimeSpan.FromSeconds(180);
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    public SpeechState State { get; private set; } = new(SpeechStatus.Checking, "Checking GenieX");

    /// <summary>Raised on whatever thread the work runs on.</summary>
    public event Action<SpeechState>? StateChanged;

    /// <summary>Starts getting ready unless that is already under way. Never throws.</summary>
    public Task EnsureReadyAsync(IGenieXServer server, MurmurSettings settings, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!_running.IsCompleted) return _running;
            _running = RunAsync(server, settings, ct);
            return _running;
        }
    }

    private async Task RunAsync(IGenieXServer server, MurmurSettings settings, CancellationToken ct)
    {
        try
        {
            Set(SpeechStatus.Checking, "Checking GenieX");
            if (!await server.IsUpAsync(ct).ConfigureAwait(false))
            {
                if (!settings.LaunchGenieX)
                {
                    Set(SpeechStatus.NotRunning, "GenieX isn't running. Start it, or let Murmur start it in Settings.");
                    return;
                }
                var exe = _launcher.Find(settings.GeniexPath);
                if (exe is null)
                {
                    Set(SpeechStatus.NotFound, "Murmur couldn't find geniex.exe. Set its location in Settings.");
                    return;
                }
                Set(SpeechStatus.StartingServer, "Starting GenieX");
                _launcher.Launch(exe);
                if (!await WaitUntilUpAsync(server, ct).ConfigureAwait(false))
                {
                    Set(SpeechStatus.Failed, $"GenieX didn't start within {StartTimeout.TotalSeconds:0} seconds.");
                    return;
                }
            }

            Set(SpeechStatus.LoadingModel, "Loading the speech model");
            var silence = AudioConverter.ToWav(new float[AudioConverter.TargetRate / 2]);
            // Same prompt as a real take, so the server can keep its opening ready.
            await server.TranscribeAsync(silence, 0.5, TranscriptPrompt.For(settings), WarmUpTimeout, ct).ConfigureAwait(false);
            Set(SpeechStatus.Ready, "Ready");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Quitting.
        }
        catch (GenieXException ex)
        {
            Set(SpeechStatus.Failed, ex.Message + ".");
        }
        catch (Exception ex)
        {
            Set(SpeechStatus.Failed, "GenieX couldn't be started: " + ex.Message);
        }
    }

    private async Task<bool> WaitUntilUpAsync(IGenieXServer server, CancellationToken ct)
    {
        var start = _time.GetTimestamp();
        while (_time.GetElapsedTime(start) < StartTimeout)
        {
            await Task.Delay(PollInterval, _time, ct).ConfigureAwait(false);
            if (await server.IsUpAsync(ct).ConfigureAwait(false)) return true;
        }
        return false;
    }

    private void Set(SpeechStatus status, string message)
    {
        State = new SpeechState(status, message);
        StateChanged?.Invoke(State);
    }
}

/// <summary>Where geniex.exe usually lives. The GenieX installer doesn't add itself to PATH.</summary>
public static class GeniexLocator
{
    public static IEnumerable<string> Candidates(Func<string, string?> env)
    {
        foreach (var dir in (env("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            yield return Path.Combine(dir.Trim('"'), "geniex.exe");
        if (env("LOCALAPPDATA") is { Length: > 0 } local)
        {
            yield return Path.Combine(local, "Programs", "GenieX", "geniex.exe");
            yield return Path.Combine(local, "GenieX", "geniex.exe");
        }
        if (env("ProgramFiles") is { Length: > 0 } pf) yield return Path.Combine(pf, "GenieX", "geniex.exe");
        if (env("USERPROFILE") is { Length: > 0 } home) yield return Path.Combine(home, ".geniex", "bin", "geniex.exe");
    }

    /// <summary>The configured path if it exists, otherwise the first candidate that does.</summary>
    public static string? Find(string? configured, Func<string, bool> exists, Func<string, string?> env)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return exists(configured) ? configured : null;
        return Candidates(env).FirstOrDefault(exists);
    }
}
