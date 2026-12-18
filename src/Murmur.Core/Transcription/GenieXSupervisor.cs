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

    /// <summary>
    /// Starts `geniex serve` in the background. With <paramref name="hostBufWorkaround"/> it sets
    /// GGML_HEXAGON_HOSTBUF=0, the older workaround that reads audio about a third slower.
    /// </summary>
    IStartedServer Launch(string exePath, bool hostBufWorkaround);
}

/// <summary>How Murmur starts `geniex serve`.</summary>
public static class GenieXLaunch
{
    /// <summary>
    /// Seconds GenieX keeps the model loaded with no requests. GenieX's default
    /// is 300, so a take after a five-minute break reloaded the model (13.4 s on
    /// Dec 18). 24 hours keeps it loaded through a working day.
    /// </summary>
    public const int KeepAliveSeconds = 86400;

    public static IReadOnlyList<string> Arguments { get; } =
        ["serve", "--think=false", "--keepalive", KeepAliveSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)];
}

/// <summary>A GenieX server that Murmur started.</summary>
public interface IStartedServer
{
    bool HasExited { get; }
    void Stop();
}

/// <summary>
/// Gets GenieX ready before the first dictation: starts the server when it
/// isn't running (if allowed), then sends a short silent clip so the model is
/// loaded on the NPU. A cold load took about 10 s in the M1 gate.
/// Murmur starts GenieX without GGML_HEXAGON_HOSTBUF=0, which Ethan's Dec 18
/// speed test showed reads audio about 35% faster with the same words. If a
/// server started that way won't start, or fails a request, Murmur restarts it
/// with HOSTBUF=0 for the rest of the session and says so in the log.
/// </summary>
public sealed class GenieXSupervisor
{
    private readonly IGenieXLauncher _launcher;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly object _gate = new();
    private Task _running = Task.CompletedTask;
    private IStartedServer? _started;
    private bool _startedWithWorkaround;

    public GenieXSupervisor(IGenieXLauncher launcher, TimeProvider? time = null, Action<string>? log = null)
    {
        _launcher = launcher;
        _time = time ?? TimeProvider.System;
        _log = log ?? (_ => { });
    }

    /// <summary>True once Murmur has fallen back to GGML_HEXAGON_HOSTBUF=0 this session.</summary>
    public bool UsesHostBufWorkaround { get; private set; }

    /// <summary>
    /// True when the server running now is one Murmur started without the
    /// workaround, so a failure there can be retried with HOSTBUF=0.
    /// </summary>
    public bool CanFallBack => _started is not null && !_startedWithWorkaround && !UsesHostBufWorkaround;

    /// <summary>
    /// After a request failed on a server Murmur started without the workaround:
    /// stops it and switches to HOSTBUF=0 for the next start. Returns false when
    /// there is nothing to fall back to. The caller then calls EnsureReadyAsync.
    /// </summary>
    public bool FallBack(string reason)
    {
        lock (_gate)
        {
            if (!CanFallBack) return false;
            _log($"GenieX without GGML_HEXAGON_HOSTBUF: {reason}. Restarting it with GGML_HEXAGON_HOSTBUF=0 for this session.");
            UsesHostBufWorkaround = true;
            StopStarted();
            Set(SpeechStatus.StartingServer, "Restarting GenieX");
            return true;
        }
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
                if (!await LaunchAsync(server, exe, UsesHostBufWorkaround, ct).ConfigureAwait(false))
                {
                    if (!FallBack("it didn't start")) { Fail(); return; }
                    if (!await LaunchAsync(server, exe, true, ct).ConfigureAwait(false)) { Fail(); return; }
                }

                void Fail() => Set(SpeechStatus.Failed, $"GenieX didn't start within {StartTimeout.TotalSeconds:0} seconds.");
            }

            Set(SpeechStatus.LoadingModel, "Loading the speech model");
            try
            {
                await WarmUpAsync(server, settings, ct).ConfigureAwait(false);
            }
            catch (GenieXException ex) when (ex.Kind != GenieXError.Timeout && CanFallBack)
            {
                FallBack($"the model warm-up failed ({ex.Kind}: {ex.Detail ?? ex.Message})");
                var exe = _launcher.Find(settings.GeniexPath);
                if (exe is null || !await LaunchAsync(server, exe, true, ct).ConfigureAwait(false))
                {
                    Set(SpeechStatus.Failed, $"GenieX didn't start within {StartTimeout.TotalSeconds:0} seconds.");
                    return;
                }
                Set(SpeechStatus.LoadingModel, "Loading the speech model");
                await WarmUpAsync(server, settings, ct).ConfigureAwait(false);
            }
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

    private Task WarmUpAsync(IGenieXServer server, MurmurSettings settings, CancellationToken ct)
    {
        var silence = AudioConverter.ToWav(new float[AudioConverter.TargetRate / 2]);
        // Same prompt as a real take, so the server can keep its opening ready.
        return server.TranscribeAsync(silence, 0.5, TranscriptPrompt.For(settings), WarmUpTimeout, ct);
    }

    /// <summary>Starts GenieX and waits until it answers; false if it exits or never answers.</summary>
    private async Task<bool> LaunchAsync(IGenieXServer server, string exe, bool workaround, CancellationToken ct)
    {
        IStartedServer started;
        lock (_gate)
        {
            StopStarted();
            started = _launcher.Launch(exe, workaround);
            _started = started;
            _startedWithWorkaround = workaround;
        }
        var start = _time.GetTimestamp();
        while (_time.GetElapsedTime(start) < StartTimeout)
        {
            await Task.Delay(PollInterval, _time, ct).ConfigureAwait(false);
            if (await server.IsUpAsync(ct).ConfigureAwait(false)) return true;
            if (started.HasExited)
            {
                _log($"GenieX exited before it answered ({(workaround ? "with" : "without")} GGML_HEXAGON_HOSTBUF=0)");
                return false;
            }
        }
        return false;
    }

    private void StopStarted()
    {
        try { _started?.Stop(); }
        catch (Exception ex) { _log("Stopping GenieX failed: " + ex.Message); }
        _started = null;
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
