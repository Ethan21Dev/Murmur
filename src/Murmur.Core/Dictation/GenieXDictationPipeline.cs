using System.Diagnostics;
using Murmur.Core.Audio;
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

    /// <param name="transcriber">Current client; settings can change between takes.</param>
    /// <param name="isWarm">True once the model has been loaded, which allows a short timeout.</param>
    /// <param name="log">Timings and errors. Never given dictated text.</param>
    /// <param name="serverMissing">Called when GenieX isn't running; returns true if it is being started again.</param>
    public GenieXDictationPipeline(IAudioRecorder recorder, Func<ITranscriber> transcriber, ITextInserter inserter,
        Func<bool> isWarm, Action<string>? log = null, Func<bool>? serverMissing = null)
    {
        _recorder = recorder;
        _transcriber = transcriber;
        _inserter = inserter;
        _isWarm = isWarm;
        _log = log ?? (_ => { });
        _serverMissing = serverMissing;
    }

    /// <summary>Per clip, once the model is loaded.</summary>
    public TimeSpan WarmTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Per clip, while the model may still be loading.</summary>
    public TimeSpan ColdTimeout { get; set; } = TimeSpan.FromSeconds(120);

    public Task StartAsync(IProgress<double> level, CancellationToken ct) => _recorder.StartAsync(level, ct);

    public Task CancelAsync() => _recorder.CancelAsync();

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

        var transcriber = _transcriber();
        var timeout = _isWarm() ? WarmTimeout : ColdTimeout;
        var parts = new List<string>();
        try
        {
            foreach (var clip in SpeechAudio.Split(audio))
            {
                var wav = AudioConverter.ToWav(clip);
                parts.Add(await transcriber.TranscribeAsync(wav, clip.Length / (double)AudioConverter.TargetRate, timeout, ct).ConfigureAwait(true));
            }
        }
        catch (GenieXException ex)
        {
            _log($"Take {seconds:0.0} s: GenieX {ex.Kind}: {ex.Detail}");
            if (ex.Kind == GenieXError.NotRunning && _serverMissing?.Invoke() == true)
            {
                throw new DictationException("GenieX isn't running; Murmur is starting it. Try again in a moment", ex);
            }
            throw new DictationException(ex.Message, ex);
        }
        long modelMs = sw.ElapsedMilliseconds - stopMs;

        var text = TranscriptRequest.Join(parts);
        if (text.Length == 0)
        {
            _log($"Take {seconds:0.0} s: model returned no words ({modelMs} ms)");
            return new DictationResult("", "Didn't catch any words");
        }

        var outcome = await _inserter.InsertAsync(text, ct).ConfigureAwait(true);
        _log($"Take {seconds:0.0} s, {parts.Count} clip(s), {text.Length} chars, {outcome}: stop {stopMs} ms, model {modelMs} ms, release to text {sw.ElapsedMilliseconds} ms");
        return outcome == InsertOutcome.Pasted
            ? new DictationResult(text)
            : new DictationResult(text, "Copied. Press Ctrl+V to paste");
    }
}
