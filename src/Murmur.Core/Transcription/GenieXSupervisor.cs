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
    /// <summary>Turned off from the tray, so the NPU and memory are free for other models.</summary>
    Off,
}

/// <summary>
/// Where the speech engine stands, in words for the tray. <see cref="Npu"/> says
/// what GenieX's log showed about the NPU, once the model is loaded.
/// </summary>
public sealed record SpeechState(SpeechStatus Status, string Message, ComputeKind Compute = ComputeKind.Unknown, string? NpuText = null)
{
    public bool IsReady => Status == SpeechStatus.Ready;
    public bool IsBusy => Status is SpeechStatus.Checking or SpeechStatus.StartingServer or SpeechStatus.LoadingModel;

    /// <summary>A problem that stops dictation until it is fixed or rechecked.</summary>
    public bool IsProblem => Status is SpeechStatus.NotRunning or SpeechStatus.NotFound or SpeechStatus.Failed;
}

/// <summary>The words Murmur shows for each GenieX problem, with what to do about it.</summary>
public static class SpeechMessages
{
    public const string NotRunning = "GenieX isn't running. Start it, or turn on \"Start GenieX automatically\" in Settings.";
    public const string NotFound = "Murmur couldn't find geniex.exe. Install GenieX, or set where it is in Settings.";
    public const string Stopped = "GenieX stopped. Murmur is starting it again.";
    public const string Off = "Dictation is off and the NPU is free. Turn it on from the tray menu.";
    public const string OffButExternal = "Dictation is off, but GenieX was started outside Murmur, so it's still running and holding the model. Close it to free the NPU.";
    public const string StoppedWhileLoading = "GenieX stopped while loading the speech model. Choose Restart GenieX in the tray menu.";
    public const string NpuFailed = "GenieX couldn't load the model on the NPU. Choose Restart GenieX in the tray menu; if that doesn't help, restart the laptop.";
    public const string OnCpu = "Ready, but GenieX is using the CPU, not the NPU, so dictation will be slow. Choose Restart GenieX in the tray menu.";

    public static string StartTimeout(TimeSpan t) =>
        $"GenieX didn't start within {t.TotalSeconds:0} seconds. Choose Restart GenieX in the tray menu.";

    public static string LoadTimeout(TimeSpan t) =>
        $"The speech model didn't load within {t.TotalSeconds:0} seconds. Choose Restart GenieX in the tray menu.";

    public static string ModelMissing(string model) =>
        $"GenieX doesn't have the speech model yet. Download it with: geniex pull {model}";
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

    /// <summary>
    /// The GenieX that an earlier Murmur started and is still running (Murmur was closed
    /// without quitting, or crashed), so it can be stopped like one started now; null if none.
    /// </summary>
    IStartedServer? Adopt();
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

    /// <summary>The file GenieX's output goes to, or null when it isn't kept.</summary>
    string? LogPath { get; }

    void Stop();
}

/// <summary>
/// Gets GenieX ready before the first dictation: starts the server when it
/// isn't running (if allowed), then sends a short silent clip so the model is
/// loaded on the NPU. A cold load took about 10 s in the M1 gate.
/// Murmur starts GenieX without GGML_HEXAGON_HOSTBUF=0, which a Dec 18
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
    private readonly Func<string, string?> _readLog;
    private readonly Func<string, long?> _logLength;
    private IStartedServer? _started;
    private bool _startedWithWorkaround;
    private int _npuReads;
    private bool _bigLogNoted;

    /// <summary>
    /// GenieX's log runs at debug level, the level that shows the NPU lines (a Dec 18
    /// test run: about 54 KB after start and a few takes). Past this size Murmur
    /// notes it once in its own log, so the level can be lowered if debug turns out costly.
    /// </summary>
    public const long BigLogBytes = 20L * 1024 * 1024;

    /// <param name="readLog">Reads GenieX's log file; null when it can't be read. Defaults to the file system.</param>
    /// <param name="logLength">Size of GenieX's log file in bytes; null when it can't be read. Defaults to the file system.</param>
    public GenieXSupervisor(IGenieXLauncher launcher, TimeProvider? time = null, Action<string>? log = null,
        Func<string, string?>? readLog = null, Func<string, long?>? logLength = null)
    {
        _launcher = launcher;
        _time = time ?? TimeProvider.System;
        _log = log ?? (_ => { });
        _readLog = readLog ?? ReadLogFile;
        _logLength = logLength ?? (path => File.Exists(path) ? new FileInfo(path).Length : null);
    }

    /// <summary>What GenieX's log showed about the NPU, after the last model load.</summary>
    public NpuCheck Npu { get; private set; } = NpuCheck.None;

    /// <summary>True when the server in use is one Murmur started, so it can be stopped and its log read.</summary>
    public bool OwnsServer => _started is not null;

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
            if (!CanFallBack || IsOff) return false;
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
            if (IsOff) return Task.CompletedTask;
            if (!_running.IsCompleted) return _running;
            _running = RunAsync(server, settings, ct);
            return _running;
        }
    }

    /// <summary>True while dictation is turned off from the tray.</summary>
    public bool IsOff { get; private set; }

    /// <summary>
    /// Turns dictation off to free the NPU and memory: stops the GenieX Murmur started (or an
    /// earlier Murmur started), which unloads the model. A GenieX started outside Murmur is
    /// left running, and the message says so. Takes effect at once, also during a start.
    /// </summary>
    public void TurnOff()
    {
        lock (_gate)
        {
            IsOff = true;
            _started ??= _launcher.Adopt();
            bool stopped = _started is not null;
            if (stopped)
            {
                _log("Turned off: stopping the GenieX Murmur started, to free the NPU");
                StopStarted();
            }
            else _log(_externalInUse ? "Turned off: GenieX was started outside Murmur, so it keeps running" : "Turned off");
            Set(SpeechStatus.Off, !stopped && _externalInUse ? SpeechMessages.OffButExternal : SpeechMessages.Off);
        }
    }

    /// <summary>Turns dictation back on: starts GenieX if needed and loads the model.</summary>
    public Task TurnOnAsync(IGenieXServer server, MurmurSettings settings, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!IsOff) return _running.IsCompleted ? Task.CompletedTask : _running;
            IsOff = false;
            _log("Turned on");
            // A start that was under way when dictation was turned off ends quietly; start again after it.
            var previous = _running;
            _running = previous.IsCompleted
                ? RunAsync(server, settings, ct)
                : previous.ContinueWith(_ => RunAsync(server, settings, ct), CancellationToken.None,
                    TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            return _running;
        }
    }

    /// <summary>When Murmur quits: stops the GenieX it started, so the model doesn't stay loaded. Never one started outside Murmur.</summary>
    public void StopOwnServer(string reason)
    {
        lock (_gate)
        {
            if (_started is null) return;
            _log($"{reason}: stopping the GenieX Murmur started");
            StopStarted();
        }
    }

    private bool _externalInUse;

    private async Task RunAsync(IGenieXServer server, MurmurSettings settings, CancellationToken ct)
    {
        try
        {
            Set(SpeechStatus.Checking, "Checking GenieX");
            bool up = await server.IsUpAsync(ct).ConfigureAwait(false);
            if (up)
            {
                lock (_gate)
                {
                    if (_started is null && _launcher.Adopt() is { } earlier)
                    {
                        _started = earlier;
                        _bigLogNoted = false;
                        _log("Using the GenieX an earlier Murmur started" + (earlier.LogPath is null ? "" : $" (log {earlier.LogPath})"));
                    }
                    _externalInUse = _started is null;
                }
            }
            if (!up)
            {
                if (!settings.LaunchGenieX)
                {
                    Set(SpeechStatus.NotRunning, SpeechMessages.NotRunning);
                    return;
                }
                var exe = _launcher.Find(settings.GeniexPath);
                if (exe is null)
                {
                    Set(SpeechStatus.NotFound, SpeechMessages.NotFound);
                    return;
                }
                Set(SpeechStatus.StartingServer, "Starting GenieX");
                if (!await LaunchAsync(server, exe, UsesHostBufWorkaround, ct).ConfigureAwait(false))
                {
                    if (IsOff) return;
                    if (!FallBack("it didn't start")) { Fail(); return; }
                    if (!await LaunchAsync(server, exe, true, ct).ConfigureAwait(false)) { Fail(); return; }
                }

                void Fail() => Set(SpeechStatus.Failed, SpeechMessages.StartTimeout(StartTimeout));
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
                    Set(SpeechStatus.Failed, SpeechMessages.StartTimeout(StartTimeout));
                    return;
                }
                Set(SpeechStatus.LoadingModel, "Loading the speech model");
                await WarmUpAsync(server, settings, ct).ConfigureAwait(false);
            }
            _npuReads = 0;
            ReadNpu();
            if (Npu.Kind == ComputeKind.Cpu)
            {
                _log("GenieX is not on the NPU: " + string.Join(" | ", Npu.Problems));
                Set(SpeechStatus.Ready, SpeechMessages.OnCpu);
            }
            else Set(SpeechStatus.Ready, "Ready");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Quitting.
        }
        catch (GenieXException ex)
        {
            _log($"GenieX warm-up failed ({ex.Kind}: {ex.Detail ?? ex.Message})");
            ReadNpu();
            Set(SpeechStatus.Failed, ex.Kind switch
            {
                GenieXError.Timeout => SpeechMessages.LoadTimeout(WarmUpTimeout),
                _ when Npu.Kind == ComputeKind.Cpu => SpeechMessages.NpuFailed,
                _ when IsModelMissing(ex) => SpeechMessages.ModelMissing(settings.Model),
                GenieXError.NotRunning => SpeechMessages.StoppedWhileLoading,
                _ => ex.Message + ". Choose Restart GenieX in the tray menu.",
            });
        }
        catch (Exception ex)
        {
            Set(SpeechStatus.Failed, "GenieX couldn't be started: " + ex.Message);
        }
    }

    /// <summary>
    /// Restart GenieX from the tray: stops the server Murmur started, if any, and gets
    /// ready again. A server started outside Murmur is left running and checked again.
    /// While a start is already under way, that start is returned.
    /// </summary>
    public Task RestartAsync(IGenieXServer server, MurmurSettings settings, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (IsOff) return Task.CompletedTask;
            if (!_running.IsCompleted) return _running;
            if (_started is not null)
            {
                _log("Restart GenieX: stopping the GenieX Murmur started");
                StopStarted();
            }
            else _log("Restart GenieX: GenieX wasn't started by Murmur, so it is only checked again");
            _running = RunAsync(server, settings, ct);
            return _running;
        }
    }

    /// <summary>
    /// Called on a timer while Murmur runs. Returns true when Murmur should get GenieX
    /// ready again: the GenieX it started has exited, or GenieX wasn't running or
    /// wasn't found (it may be there now). Never true while a start is under way or
    /// after a failure, so a broken GenieX isn't restarted over and over.
    /// </summary>
    public bool NeedsCheck()
    {
        lock (_gate)
        {
            if (IsOff || !_running.IsCompleted) return false;
            if (_started is { HasExited: true })
            {
                _log("The GenieX Murmur started has exited");
                StopStarted();
                Set(SpeechStatus.NotRunning, SpeechMessages.Stopped);
                return true;
            }
            NoteBigLog();
            if (State.IsReady && Npu.Kind == ComputeKind.Unknown && _started is not null && _npuReads < NpuReadTries)
            {
                // GenieX may write its NPU lines a little after the first answer.
                var before = Npu.Kind;
                ReadNpu();
                if (Npu.Kind != before)
                    Set(SpeechStatus.Ready, Npu.Kind == ComputeKind.Cpu ? SpeechMessages.OnCpu : "Ready");
            }
            return State.Status is SpeechStatus.NotRunning or SpeechStatus.NotFound;
        }
    }

    private static bool IsModelMissing(GenieXException ex) =>
        ex.Kind == GenieXError.ServerError && ex.Detail is { } d
        && (d.StartsWith("HTTP 404", StringComparison.Ordinal)
            || System.Text.RegularExpressions.Regex.IsMatch(d, @"model.{0,40}(not (found|downloaded|available|installed))|no such model|unknown model|pull",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase));

    /// <summary>How many times the log is read for NPU lines after a model load: once at once, then on the 30-second checks.</summary>
    public const int NpuReadTries = 5;

    private void NoteBigLog()
    {
        if (_bigLogNoted || _started?.LogPath is not { } path) return;
        long? size;
        try { size = _logLength(path); }
        catch (Exception) { return; }
        if (size is not > BigLogBytes) return;
        _bigLogNoted = true;
        _log($"GenieX's log is {size.Value / (1024 * 1024)} MB ({path}). It is replaced each time Murmur starts GenieX; " +
             "if it keeps growing this fast, start Murmur with MURMUR_GENIEX_LOG=info.");
    }

    private void ReadNpu()
    {
        _npuReads++;
        var path = _started?.LogPath;
        if (path is null) { Npu = NpuCheck.None; return; }
        string? text;
        try { text = _readLog(path); }
        catch (Exception ex) { _log("Reading GenieX's log failed: " + ex.Message); text = null; }
        var check = NpuEvidence.Read(text);
        // Also say so when nothing was found, on the first read after a load and on the last try.
        bool unknownWorthSaying = check.Kind == ComputeKind.Unknown && (_npuReads == 1 || _npuReads == NpuReadTries);
        if (check.Kind != Npu.Kind || check.Arch != Npu.Arch || unknownWorthSaying)
        {
            _log(check.Kind switch
            {
                ComputeKind.Npu => "GenieX log shows the NPU: " + string.Join(" | ", check.Evidence.Take(3)),
                ComputeKind.Cpu => "GenieX log shows an NPU problem: " + string.Join(" | ", check.Problems.Take(3)),
                _ => (_npuReads >= NpuReadTries ? "GenieX log still doesn't show NPU lines, so the NPU is not confirmed (" : "GenieX log doesn't show NPU lines yet (")
                     + (text is null ? "no log" : $"{text.Length} chars read") + ")",
            });
        }
        Npu = check;
    }

    /// <summary>Reads the start of GenieX's log (its load lines come first), while GenieX keeps writing it.</summary>
    public static string? ReadLogFile(string path)
    {
        if (!File.Exists(path)) return null;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[(int)Math.Min(fs.Length, 2_000_000)];
        int read = 0, n;
        while (read < buf.Length && (n = fs.Read(buf, read, buf.Length - read)) > 0) read += n;
        return System.Text.Encoding.UTF8.GetString(buf, 0, read);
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
            if (IsOff) return false;
            StopStarted();
            started = _launcher.Launch(exe, workaround);
            _started = started;
            _startedWithWorkaround = workaround;
            _bigLogNoted = false;
        }
        var start = _time.GetTimestamp();
        while (_time.GetElapsedTime(start) < StartTimeout && !IsOff)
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
        // Once turned off, a start still under way can't change what the user sees.
        if (IsOff && status != SpeechStatus.Off) return;
        string? npuText = status != SpeechStatus.Ready ? null
            : _started is null ? "not confirmed: GenieX was started outside Murmur, so its log can't be read"
            : Npu.Label;
        State = new SpeechState(status, message, status == SpeechStatus.Ready ? Npu.Kind : ComputeKind.Unknown, npuText);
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
            // Where the GenieX v0.13.0 installer put it on the test laptop (Dec 18).
            yield return Path.Combine(local, "GenieX CLI", "geniex.exe");
            yield return Path.Combine(local, "Programs", "GenieX CLI", "geniex.exe");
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

/// <summary>The cmd.exe line Murmur runs GenieX with, so its output goes to a log file.</summary>
public static class GenieXCommand
{
    /// <summary>
    /// "C:\...\geniex.exe" serve ... > "C:\...\geniex.log" 2>&amp;1. Paths are quoted; a path
    /// holding a quote or % can't be passed safely through cmd and is refused.
    /// </summary>
    public static string Line(string exePath, IEnumerable<string> arguments, string logPath)
    {
        foreach (var p in new[] { exePath, logPath })
            if (p.Contains('"') || p.Contains('%')) throw new ArgumentException("A path for GenieX can't contain a quote mark or a percent sign.", nameof(exePath));
        foreach (var a in arguments)
            if (a.Any(c => c is '"' or '&' or '|' or '<' or '>' or '^' or '%' or ' '))
                throw new ArgumentException($"GenieX argument \"{a}\" has a character cmd.exe would treat specially.", nameof(arguments));
        return $"\"{exePath}\" {string.Join(' ', arguments)} > \"{logPath}\" 2>&1";
    }
}

/// <summary>The GENIEX_LOG level Murmur gives the GenieX it starts.</summary>
public static class GenieXLogLevel
{
    /// <summary>
    /// GenieX prints its Hexagon/HTP lines only at debug (Dec 18 on the test laptop: none at info),
    /// and Murmur needs them to show that the model runs on the NPU.
    /// </summary>
    public const string Default = "debug";
}
