using System.Diagnostics;
using Murmur.Core.Audio;
using Murmur.Core.Settings;
using Murmur.Core.Text;
using Murmur.Core.Transcription;

namespace Murmur.Core.Dictation;

/// <summary>A problem the user can act on, worded for the overlay.</summary>
public sealed class DictationException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Captures the microphone for one take.</summary>
public interface IAudioRecorder
{
    /// <summary>Opens the microphone and starts capturing. Level reports 0..1.</summary>
    Task StartAsync(IProgress<double> level, CancellationToken ct);

    /// <summary>Stops and returns the take as 16 kHz mono samples.</summary>
    Task<float[]> StopAsync();

    /// <summary>Stops and throws the take away.</summary>
    Task CancelAsync();
}

public enum InsertOutcome
{
    /// <summary>Pasted at the cursor.</summary>
    Pasted,
    /// <summary>Left on the clipboard for the user to paste, because pasting wasn't safe.</summary>
    CopiedOnly,
}

/// <summary>Puts text at the cursor of the app in front.</summary>
public interface ITextInserter
{
    Task<InsertOutcome> InsertAsync(string text, CancellationToken ct);
}

/// <summary>
/// The real dictation: record, send to GenieX, insert. Long takes are split
/// into clips GenieX can take; silent takes never reach the model. Audio
/// stays in memory and is dropped when the take ends.
/// </summary>
public sealed class GenieXDictationPipeline : IDictationPipeline
{
    private readonly IAudioRecorder _recorder;
    private readonly Func<ITranscriber> _transcriber;
    private readonly ITextInserter _inserter;
    private readonly Func<bool> _isWarm;
    private readonly Action<string> _log;
    private readonly Func<bool>? _serverMissing;
    private readonly Func<GenieXException, bool>? _serverFailed;
    private readonly Func<MurmurSettings> _settings;
    private readonly Action? _timedOut;

    /// <param name="transcriber">Current client; settings can change between takes.</param>
    /// <param name="isWarm">True once the model has been loaded, which allows a short timeout.</param>
    /// <param name="log">Timings and errors. Never given dictated text.</param>
    /// <param name="serverMissing">Called when GenieX isn't running; returns true if it is being started again.</param>
    /// <param name="settings">Current settings for the prompt and the text rules; defaults when null.</param>
    /// <param name="serverFailed">Called first on any GenieX error; returns true if GenieX is being restarted the safer way.</param>
    /// <param name="timedOut">Called when GenieX didn't answer in time, so the app can check the model again.</param>
    public GenieXDictationPipeline(IAudioRecorder recorder, Func<ITranscriber> transcriber, ITextInserter inserter,
        Func<bool> isWarm, Action<string>? log = null, Func<bool>? serverMissing = null, Func<MurmurSettings>? settings = null,
        Func<GenieXException, bool>? serverFailed = null, Action? timedOut = null)
    {
        _timedOut = timedOut;
        _serverFailed = serverFailed;
        _settings = settings ?? (() => new MurmurSettings());
        _recorder = recorder;
        _transcriber = transcriber;
        _inserter = inserter;
        _isWarm = isWarm;
        _log = log ?? (_ => { });
        _serverMissing = serverMissing;
    }

    /// <summary>
    /// Also log the model's text and the final text, to see which step changed what. Off unless the
    /// user turns it on (MURMUR_LOG_TEXT=1), because the log is otherwise free of anything they said.
    /// </summary>
    public bool LogText { get; set; }

    /// <summary>Per clip, once the model is loaded.</summary>
    public TimeSpan WarmTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Per clip, while the model may still be loading.</summary>
    public TimeSpan ColdTimeout { get; set; } = TimeSpan.FromSeconds(120);

    public Task StartAsync(IProgress<double> level, CancellationToken ct) => _recorder.StartAsync(level, ct);

    public Task CancelAsync() => _recorder.CancelAsync();

    /// <summary>Murmur's own pass after the model: fillers, self-corrections, lists, then the text rules.</summary>
    public static string ShapeText(string raw, MurmurSettings settings, out int fillers, out int corrections, out int lists)
    {
        var text = raw;
        fillers = corrections = lists = 0;
        if (settings.CleanupEnabled)
        {
            text = SpokenCleanup.RemoveFillers(text, out fillers);
            text = SpokenCleanup.ApplySelfCorrections(text, out corrections);
        }
        if (settings.FormattingEnabled)
        {
            text = SpokenCleanup.MakeLists(text, out lists);
            // Close up the items first, so a list the model spread over blank lines is numbered as one.
            text = SpokenCleanup.SpaceLists(text);
            text = SpokenCleanup.SetListStyle(text, settings.ListStyle);
        }
        return TextRules.For(settings).Apply(text);
    }

    /// <summary>
    /// Runs the text pass once on made-up text at start, so the first real take doesn't pay for
    /// loading that code (17 to 31 ms on the laptop). Nothing is logged or pasted.
    /// </summary>
    public static void WarmUpText(MurmurSettings settings)
    {
        var all = settings.Clone();
        all.CleanupEnabled = all.FormattingEnabled = true;
        ShapeText(TranscriptRequest.Join(["Um, send it Tuesday, no, Wednesday.", "I need to buy eggs, milk and bread."]), all, out _, out _, out _);
    }

    public async Task<DictationResult> FinishAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var audio = await _recorder.StopAsync().ConfigureAwait(true);
        double seconds = audio.Length / (double)AudioConverter.TargetRate;
        long stopMs = sw.ElapsedMilliseconds;

        if (!SpeechAudio.HasSpeech(audio))
        {
            _log($"Take {seconds:0.0} s: no speech heard, nothing sent");
            return new DictationResult("", "Didn't hear anything");
        }

        // Only the speech goes to the model: quiet before, after and in long pauses costs model time.
        var trimmed = SpeechAudio.TrimSilence(audio);
        double sentSeconds = trimmed.Length / (double)AudioConverter.TargetRate;
        audio = trimmed;

        var settings = _settings();
        var prompt = TranscriptPrompt.For(settings);
        var transcriber = _transcriber();
        var timeout = _isWarm() ? WarmTimeout : ColdTimeout;
        var parts = new List<string>();
        int? promptTokens = null, outputTokens = null;
        try
        {
            foreach (var clip in SpeechAudio.Split(audio))
            {
                var wav = AudioConverter.ToWav(clip);
                var reply = await transcriber.TranscribeAsync(wav, clip.Length / (double)AudioConverter.TargetRate, prompt, timeout, ct).ConfigureAwait(true);
                parts.Add(reply.Text);
                if (reply.PromptTokens is int p) promptTokens = (promptTokens ?? 0) + p;
                if (reply.OutputTokens is int o) outputTokens = (outputTokens ?? 0) + o;
            }
        }
        catch (GenieXException ex)
        {
            _log($"Take {seconds:0.0} s: GenieX {ex.Kind}: {ex.Detail}");
            if (ex.Kind != GenieXError.Timeout && _serverFailed?.Invoke(ex) == true)
            {
                throw new DictationException("GenieX had a problem, so Murmur is restarting it. Try again in a moment", ex);
            }
            if (ex.Kind == GenieXError.NotRunning)
            {
                if (_serverMissing?.Invoke() == true)
                    throw new DictationException("GenieX isn't running; Murmur is starting it. Try again in a moment", ex);
                throw new DictationException(SpeechMessages.NotRunning.TrimEnd('.'), ex);
            }
            if (ex.Kind == GenieXError.Timeout)
            {
                _timedOut?.Invoke();
                throw new DictationException(ex.Message + ". Try again; if it keeps happening, choose Restart GenieX in the tray menu", ex);
            }
            throw new DictationException(ex.Message, ex);
        }
        long modelMs = sw.ElapsedMilliseconds - stopMs;

        var raw = TranscriptRequest.Join(parts);
        var text = ShapeText(raw, settings, out int fillers, out int corrections, out int lists);
        long rulesMs = sw.ElapsedMilliseconds - stopMs - modelMs;
        if (text.Length == 0)
        {
            _log($"Take {seconds:0.0} s: model returned no words ({modelMs} ms)");
            return new DictationResult("", "Didn't catch any words");
        }

        var outcome = await _inserter.InsertAsync(text, ct).ConfigureAwait(true);
        long pasteMs = sw.ElapsedMilliseconds - stopMs - modelMs - rulesMs;
        // Timings and sizes only; the dictated text is logged only when LogText is on.
        string tokens = promptTokens is null && outputTokens is null ? "" : $", tokens in {promptTokens?.ToString() ?? "?"} out {outputTokens?.ToString() ?? "?"}";
        _log($"Take {seconds:0.0} s, sent {sentSeconds:0.0} s of speech, {parts.Count} clip(s), {text.Length} chars, {outcome}: " +
             $"stop {stopMs} ms, model {modelMs} ms, rules {rulesMs} ms, paste {pasteMs} ms, release to text {sw.ElapsedMilliseconds} ms " +
             $"(cleanup {(settings.CleanupEnabled ? "on" : "off")}, formatting {(settings.FormattingEnabled ? "on" : "off")}, " +
             $"style {settings.Style}, prompt {prompt.System.Length} chars{tokens}; " +
             $"model gave {LineCount(raw)} line(s), Murmur removed {fillers} filler(s), fixed {corrections} self-correction(s) and made {lists} list(s))");
        if (LogText)
        {
            _log("Model text: " + raw.ReplaceLineEndings(" | "));
            _log("Final text: " + text.ReplaceLineEndings(" | "));
        }
        return outcome == InsertOutcome.Pasted
            ? new DictationResult(text)
            : new DictationResult(text, "Copied. Press Ctrl+V to paste");
    }

    private static int LineCount(string s) => s.Length == 0 ? 0 : s.Count(c => c == '\n') + 1;
}
