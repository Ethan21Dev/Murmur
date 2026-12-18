namespace Murmur.Core.Overlay;

public enum OverlayState
{
    Hidden,
    Recording,
    Processing,
    Success,
    Error,
}

/// <summary>What the overlay pill should show right now.</summary>
public sealed record OverlayView(OverlayState State, string Text, double Level)
{
    public bool Visible => State != OverlayState.Hidden;
}

/// <summary>
/// The overlay's state and timing, with no UI code: the WPF window renders
/// <see cref="Current"/> and calls <see cref="Tick"/> on a timer.
/// Success fades after <see cref="SuccessMs"/>, errors after <see cref="ErrorMs"/>.
/// </summary>
public sealed class OverlayController
{
    private readonly TimeProvider _time;
    private DateTimeOffset? _hideAt;

    public OverlayController(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        Current = new OverlayView(OverlayState.Hidden, "", 0);
    }

    public int SuccessMs { get; set; } = 900;
    public int ErrorMs { get; set; } = 6000;

    public OverlayView Current { get; private set; }

    public event Action<OverlayView>? Changed;

    public void ShowRecording() => Set(new OverlayView(OverlayState.Recording, "Listening", 0), null);

    /// <summary>Microphone level 0..1 while recording; ignored in other states.</summary>
    public void SetLevel(double level)
    {
        if (Current.State != OverlayState.Recording) return;
        level = double.IsNaN(level) ? 0 : Math.Clamp(level, 0, 1);
        if (Math.Abs(level - Current.Level) < 0.01) return;
        Set(Current with { Level = level }, null, keepTimer: true);
    }

    public void ShowProcessing() => Set(new OverlayView(OverlayState.Processing, "Transcribing", 0), null);

    public void ShowSuccess(string text = "Done") =>
        Set(new OverlayView(OverlayState.Success, text, 0), _time.GetUtcNow().AddMilliseconds(SuccessMs));

    public void ShowError(string message) =>
        Set(new OverlayView(OverlayState.Error, string.IsNullOrWhiteSpace(message) ? "Something went wrong" : message, 0),
            _time.GetUtcNow().AddMilliseconds(ErrorMs));

    public void Hide() => Set(new OverlayView(OverlayState.Hidden, "", 0), null);

    /// <summary>Hides the pill once its display time has passed.</summary>
    public void Tick()
    {
        if (_hideAt is { } at && _time.GetUtcNow() >= at) Hide();
    }

    private void Set(OverlayView view, DateTimeOffset? hideAt, bool keepTimer = false)
    {
        if (!keepTimer) _hideAt = hideAt;
        if (view == Current) return;
        Current = view;
        Changed?.Invoke(view);
    }
}
