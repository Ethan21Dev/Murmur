using Murmur.Core.Hotkeys;
using Murmur.Core.Overlay;

namespace Murmur.Core.Dictation;

/// <summary>What a finished take produced. OverlayText overrides the default success wording.</summary>
public sealed record DictationResult(string Text, string? OverlayText = null);

/// <summary>
/// The part of a dictation that happens after the hotkey: record, transcribe,
/// insert. The app uses <see cref="GenieXDictationPipeline"/>;
/// <see cref="ShellCheckPipeline"/> only drives the overlay, for tests.
/// </summary>
public interface IDictationPipeline
{
    /// <summary>Starts capturing audio. Level reports 0..1 while recording.</summary>
    Task StartAsync(IProgress<double> level, CancellationToken ct);

    /// <summary>Stops capturing and turns the audio into text at the cursor.</summary>
    Task<DictationResult> FinishAsync(CancellationToken ct);

    /// <summary>Stops capturing and throws the audio away.</summary>
    Task CancelAsync();
}

/// <summary>
/// Joins hotkey actions, the pipeline and the overlay. One dictation at a
/// time: a Start while a previous take is still processing is ignored.
/// </summary>
public sealed class DictationCoordinator
{
    private readonly IDictationPipeline _pipeline;
    private readonly OverlayController _overlay;
    private readonly Action _recordingEnded;
    private readonly Func<string?>? _cannotStart;
    private CancellationTokenSource? _cts;
    private Task _current = Task.CompletedTask;

    /// <param name="recordingEnded">Called when a take ends on its own (error), so the hotkey engine can reset.</param>
    /// <param name="cannotStart">
    /// Asked before recording; a message means dictation can't work right now (GenieX isn't running,
    /// for example), so the overlay shows it at once instead of after the user has spoken.
    /// </param>
    public DictationCoordinator(IDictationPipeline pipeline, OverlayController overlay, Action recordingEnded,
        Func<string?>? cannotStart = null)
    {
        _cannotStart = cannotStart;
        _pipeline = pipeline;
        _overlay = overlay;
        _recordingEnded = recordingEnded;
    }

    public bool IsBusy { get; private set; }

    /// <summary>Text of the last successful dictation, for logs and tests.</summary>
    public string? LastText { get; private set; }

    public Task HandleAsync(HotkeyAction action) => action switch
    {
        HotkeyAction.Start => StartAsync(),
        HotkeyAction.Stop => FinishAsync(),
        HotkeyAction.Cancel => CancelAsync(),
        _ => Task.CompletedTask,
    };

    private async Task StartAsync()
    {
        if (IsBusy) return;
        if (_cannotStart?.Invoke() is { Length: > 0 } why)
        {
            _overlay.ShowError(why);
            _recordingEnded();
            return;
        }
        IsBusy = true;
        _cts = new CancellationTokenSource();
        _overlay.ShowRecording();
        try
        {
            _current = _pipeline.StartAsync(new Progress<double>(_overlay.SetLevel), _cts.Token);
            await _current.ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail(ex.Message);
        }
    }

    private async Task FinishAsync()
    {
        if (!IsBusy || _cts is null) return;
        _overlay.ShowProcessing();
        try
        {
            var result = await _pipeline.FinishAsync(_cts.Token).ConfigureAwait(true);
            LastText = result.Text;
            _overlay.ShowSuccess(result.OverlayText ?? (string.IsNullOrWhiteSpace(result.Text) ? "Nothing heard" : "Inserted"));
            Done();
        }
        catch (OperationCanceledException)
        {
            _overlay.Hide();
            Done();
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    private async Task CancelAsync()
    {
        if (!IsBusy) return;
        _cts?.Cancel();
        try { await _pipeline.CancelAsync().ConfigureAwait(true); }
        catch (Exception) { /* cancelling must never surface an error */ }
        _overlay.Hide();
        Done();
    }

    private void Fail(string message)
    {
        _overlay.ShowError(message);
        Done();
        _recordingEnded();
    }

    private void Done()
    {
        IsBusy = false;
        _cts?.Dispose();
        _cts = null;
    }
}

/// <summary>
/// Stand-in for the real pipeline (used in M2 and in tests): no microphone and no typing. It shows a
/// moving level while the hotkey is held, then "Processing" briefly, then
/// success, so the hotkey and overlay can be checked on the laptop.
/// </summary>
public sealed class ShellCheckPipeline : IDictationPipeline
{
    private readonly TimeProvider _time;
    private CancellationTokenSource? _levelCts;

    public ShellCheckPipeline(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    public int ProcessingMs { get; set; } = 500;

    public Task StartAsync(IProgress<double> level, CancellationToken ct)
    {
        _levelCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _levelCts.Token;
        _ = Task.Run(async () =>
        {
            var start = _time.GetTimestamp();
            while (!token.IsCancellationRequested)
            {
                var t = _time.GetElapsedTime(start).TotalSeconds;
                level.Report(0.35 + 0.3 * Math.Sin(t * 7) + 0.15 * Math.Sin(t * 13));
                try { await Task.Delay(TimeSpan.FromMilliseconds(50), _time, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }, CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task<DictationResult> FinishAsync(CancellationToken ct)
    {
        _levelCts?.Cancel();
        await Task.Delay(TimeSpan.FromMilliseconds(ProcessingMs), _time, ct).ConfigureAwait(false);
        return new DictationResult("", "Hotkey works");
    }

    public Task CancelAsync()
    {
        _levelCts?.Cancel();
        return Task.CompletedTask;
    }
}
