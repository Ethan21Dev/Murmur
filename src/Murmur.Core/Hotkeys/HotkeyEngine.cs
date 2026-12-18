namespace Murmur.Core.Hotkeys;

public enum HotkeyMode
{
    /// <summary>Hold the chord to record; releasing it stops.</summary>
    Hold,
    /// <summary>Press the chord to start, press it again to stop.</summary>
    Toggle,
}

public enum HotkeyAction
{
    /// <summary>Start recording.</summary>
    Start,
    /// <summary>Stop recording and process what was said.</summary>
    Stop,
    /// <summary>Stop recording and throw the audio away (Esc, or a tap too short to be speech).</summary>
    Cancel,
    /// <summary>
    /// Tap <see cref="VirtualKeys.MaskKey"/> now, while the chord's Alt/Win is
    /// still down. The app then sees another key between Alt/Win going down
    /// and up, so their release does not open its menu bar or the Start menu.
    /// Sent once per chord press, before the Start/Stop it goes with.
    /// </summary>
    MaskModifiers,
}

/// <summary>One key event from the low-level keyboard hook.</summary>
public readonly record struct KeyEvent(int VirtualKey, bool IsDown, bool IsInjected, long TimestampMs);

/// <summary>What the hook should do with the key, and what Murmur should do.</summary>
public readonly record struct KeyDecision(bool Swallow, IReadOnlyList<HotkeyAction> Actions)
{
    public static readonly KeyDecision PassThrough = new(false, []);
}

/// <summary>
/// The hotkey state machine. It sees every key event (from a
/// WH_KEYBOARD_LL hook on Windows), keeps track of which modifiers are down,
/// and decides whether to swallow the event and which dictation action to
/// take. It has no Windows dependencies, so it is unit-tested directly.
/// </summary>
public sealed class HotkeyEngine
{
    private Modifiers _held = Modifiers.None;
    private bool _mainDown;          // the main key's press was ours (swallowed)
    private bool _masked;            // mask key already tapped since the hotkey's Alt/Win went down
    private long _startedAt;

    public HotkeyEngine(Hotkey hotkey, HotkeyMode mode)
    {
        Hotkey = hotkey;
        Mode = mode;
    }

    public Hotkey Hotkey { get; private set; }
    public HotkeyMode Mode { get; private set; }

    /// <summary>
    /// Hold mode: a press shorter than this is treated as an accidental tap
    /// and cancelled rather than sent for transcription.
    /// </summary>
    public int MinHoldMs { get; set; } = 250;

    /// <summary>True while a recording started by this engine is running.</summary>
    public bool IsRecording { get; private set; }

    /// <summary>While paused every key passes through and nothing fires.</summary>
    public bool IsPaused { get; private set; }

    /// <summary>Changes the hotkey or mode. Any recording in progress is cancelled.</summary>
    public IReadOnlyList<HotkeyAction> Configure(Hotkey hotkey, HotkeyMode mode)
    {
        var actions = CancelIfRecording();
        Hotkey = hotkey;
        Mode = mode;
        _mainDown = false;
        return actions;
    }

    /// <summary>Pauses or resumes. Pausing cancels a recording in progress.</summary>
    public IReadOnlyList<HotkeyAction> SetPaused(bool paused)
    {
        IsPaused = paused;
        return paused ? CancelIfRecording() : [];
    }

    /// <summary>
    /// Tells the engine the recording ended for another reason (for example
    /// the recorder failed), so the next chord starts a new one.
    /// </summary>
    public void NotifyRecordingEnded() => IsRecording = false;

    /// <summary>
    /// Replaces the engine's idea of which modifiers are held with the real
    /// keyboard state. The hook can miss a release (for example across the
    /// lock screen), so the host calls this when it can read the state.
    /// </summary>
    public void SyncModifiers(Modifiers actuallyHeld) => _held = actuallyHeld;

    public KeyDecision Process(KeyEvent e)
    {
        // Keys Murmur (or another tool) injected never count as typing, and
        // must not change our idea of which modifiers are physically held.
        if (e.IsInjected) return KeyDecision.PassThrough;

        var mod = VirtualKeys.ModifierOf(e.VirtualKey);
        if (mod != Modifiers.None) return ProcessModifier(e, mod);

        if (e.VirtualKey == Hotkey.Key) return ProcessMainKey(e);

        if (e.VirtualKey == VirtualKeys.Escape && e.IsDown && IsRecording && !IsPaused)
        {
            IsRecording = false;
            return new KeyDecision(true, [HotkeyAction.Cancel]);
        }

        return KeyDecision.PassThrough;
    }

    private KeyDecision ProcessModifier(KeyEvent e, Modifiers mod)
    {
        if (e.IsDown)
        {
            _held |= mod;
            return KeyDecision.PassThrough;
        }

        _held &= ~mod;
        var actions = new List<HotkeyAction>(1);

        // Hold mode: letting go of any of the chord's modifiers ends the take.
        if (IsRecording && Mode == HotkeyMode.Hold && Hotkey.Modifiers.HasFlag(mod))
        {
            actions.Add(EndHold(e.TimestampMs));
            // _mainDown stays set: the main key's release is still ours to swallow.
        }

        if ((_held & MaskedModifiers) == Modifiers.None)
            _masked = false;

        // Modifier releases are never swallowed: apps must see them, or they
        // would think Alt is still down.
        return new KeyDecision(false, actions);
    }

    private KeyDecision ProcessMainKey(KeyEvent e)
    {
        if (e.IsDown)
        {
            // Auto-repeat of a key we already took: keep swallowing it.
            if (_mainDown) return new KeyDecision(true, []);

            if (IsPaused || _held != Hotkey.Modifiers) return KeyDecision.PassThrough;

            _mainDown = true;
            var actions = new List<HotkeyAction>(2);
            if (!_masked && (Hotkey.Modifiers & MaskedModifiers) != Modifiers.None)
            {
                actions.Add(HotkeyAction.MaskModifiers);
                _masked = true;
            }
            if (!IsRecording)
            {
                IsRecording = true;
                _startedAt = e.TimestampMs;
                actions.Add(HotkeyAction.Start);
            }
            else if (Mode == HotkeyMode.Toggle)
            {
                IsRecording = false;
                actions.Add(HotkeyAction.Stop);
            }
            return new KeyDecision(true, actions);
        }

        // Key up: swallow it only if we swallowed its press.
        if (!_mainDown) return KeyDecision.PassThrough;
        _mainDown = false;
        if (IsRecording && Mode == HotkeyMode.Hold)
            return new KeyDecision(true, [EndHold(e.TimestampMs)]);
        return new KeyDecision(true, []);
    }

    // A lone press and release of these opens a menu (Alt) or the Start menu (Win).
    private const Modifiers MaskedModifiers = Modifiers.Alt | Modifiers.Win;

    private HotkeyAction EndHold(long now)
    {
        IsRecording = false;
        return now - _startedAt < MinHoldMs ? HotkeyAction.Cancel : HotkeyAction.Stop;
    }

    private IReadOnlyList<HotkeyAction> CancelIfRecording()
    {
        if (!IsRecording) return [];
        IsRecording = false;
        return [HotkeyAction.Cancel];
    }
}
