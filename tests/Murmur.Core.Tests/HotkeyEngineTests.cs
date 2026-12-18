using Murmur.Core.Hotkeys;
using static Murmur.Core.Hotkeys.HotkeyAction;

namespace Murmur.Core.Tests;

public class HotkeyEngineTests
{
    private long _now = 1_000;
    private const int Backtick = VirtualKeys.Oem3;

    private KeyDecision Down(HotkeyEngine e, int vk, int afterMs = 10) { _now += afterMs; return e.Process(new KeyEvent(vk, true, false, _now)); }
    private KeyDecision Up(HotkeyEngine e, int vk, int afterMs = 10) { _now += afterMs; return e.Process(new KeyEvent(vk, false, false, _now)); }

    private static HotkeyEngine Hold() => new(Hotkey.Default, HotkeyMode.Hold);
    private static HotkeyEngine Toggle() => new(Hotkey.Default, HotkeyMode.Toggle);

    [Fact]
    public void Hold_starts_on_chord_and_stops_on_release_of_main_key()
    {
        var e = Hold();
        Assert.False(Down(e, VirtualKeys.LMenu).Swallow);
        var start = Down(e, Backtick);
        Assert.True(start.Swallow);
        // The mask key is tapped while Alt is still down, before Start.
        Assert.Equal([MaskModifiers, Start], start.Actions);
        Assert.True(e.IsRecording);

        var stop = Up(e, Backtick, afterMs: 800);
        Assert.True(stop.Swallow);
        Assert.Equal([Stop], stop.Actions);
        Assert.False(e.IsRecording);

        var altUp = Up(e, VirtualKeys.LMenu);
        Assert.False(altUp.Swallow);                  // apps must see Alt go up
        Assert.Empty(altUp.Actions);
    }

    [Fact]
    public void Hold_stops_when_alt_is_released_first()
    {
        var e = Hold();
        Down(e, VirtualKeys.RMenu);
        Assert.Equal([MaskModifiers, Start], Down(e, Backtick).Actions);
        var altUp = Up(e, VirtualKeys.RMenu, afterMs: 900);
        Assert.Equal([Stop], altUp.Actions);
        Assert.False(altUp.Swallow);
        // The backtick release that follows is still ours, so no stray ` is typed.
        var keyUp = Up(e, Backtick);
        Assert.True(keyUp.Swallow);
        Assert.Empty(keyUp.Actions);
    }

    [Fact]
    public void Auto_repeat_is_swallowed_without_new_actions()
    {
        var e = Hold();
        Down(e, VirtualKeys.LMenu);
        Down(e, Backtick);
        for (int i = 0; i < 5; i++)
        {
            var r = Down(e, Backtick, afterMs: 30);
            Assert.True(r.Swallow);
            Assert.Empty(r.Actions);
        }
        Assert.Equal([Stop], Up(e, Backtick, afterMs: 400).Actions);
    }

    [Fact]
    public void Short_tap_is_cancelled_not_sent()
    {
        var e = Hold();
        Down(e, VirtualKeys.LMenu);
        Down(e, Backtick);
        Assert.Equal([Cancel], Up(e, Backtick, afterMs: 100).Actions);
    }

    [Fact]
    public void Backtick_alone_types_normally()
    {
        var e = Hold();
        Assert.Equal(KeyDecision.PassThrough, Down(e, Backtick));
        Assert.Equal(KeyDecision.PassThrough, Up(e, Backtick));
        Assert.False(e.IsRecording);
    }

    [Fact]
    public void Extra_modifiers_do_not_trigger()
    {
        var e = Hold();
        Down(e, VirtualKeys.LControl);
        Down(e, VirtualKeys.LMenu);
        Assert.Equal(KeyDecision.PassThrough, Down(e, Backtick));
        Assert.Equal(KeyDecision.PassThrough, Up(e, Backtick));
        // No chord fired, so Alt's release is left alone.
        Assert.Empty(Up(e, VirtualKeys.LMenu).Actions);
    }

    [Fact]
    public void Plain_alt_press_is_not_masked()
    {
        var e = Hold();
        Down(e, VirtualKeys.LMenu);
        Assert.Empty(Up(e, VirtualKeys.LMenu).Actions);
    }

    [Fact]
    public void Toggle_starts_then_stops_on_second_chord()
    {
        var e = Toggle();
        Down(e, VirtualKeys.LMenu);
        Assert.Equal([MaskModifiers, Start], Down(e, Backtick).Actions);
        Assert.True(Up(e, Backtick).Swallow);
        Assert.Empty(Up(e, VirtualKeys.LMenu).Actions);
        Assert.True(e.IsRecording);              // still recording after letting go

        // A fresh Alt press gets its own mask.
        Down(e, VirtualKeys.LMenu, afterMs: 2000);
        Assert.Equal([MaskModifiers, Stop], Down(e, Backtick).Actions);
        Up(e, Backtick);
        Up(e, VirtualKeys.LMenu);
        Assert.False(e.IsRecording);
    }

    [Fact]
    public void Escape_cancels_a_recording_and_is_swallowed()
    {
        var e = Toggle();
        Down(e, VirtualKeys.LMenu);
        Down(e, Backtick);
        Up(e, Backtick);
        Up(e, VirtualKeys.LMenu);
        var esc = Down(e, VirtualKeys.Escape);
        Assert.True(esc.Swallow);
        Assert.Equal([Cancel], esc.Actions);
        Assert.False(e.IsRecording);
    }

    [Fact]
    public void Escape_passes_through_when_idle()
    {
        Assert.Equal(KeyDecision.PassThrough, Down(Hold(), VirtualKeys.Escape));
    }

    [Fact]
    public void Injected_keys_are_ignored()
    {
        var e = Hold();
        _now += 10;
        Assert.Equal(KeyDecision.PassThrough, e.Process(new KeyEvent(VirtualKeys.LMenu, true, true, _now)));
        // The injected Alt did not count as held, so the chord does not fire.
        Assert.Equal(KeyDecision.PassThrough, Down(e, Backtick));
    }

    [Fact]
    public void Paused_engine_lets_everything_through_and_cancels_a_take()
    {
        var e = Toggle();
        Down(e, VirtualKeys.LMenu);
        Down(e, Backtick);
        Assert.Equal([Cancel], e.SetPaused(true));
        Up(e, Backtick);
        Up(e, VirtualKeys.LMenu);
        Down(e, VirtualKeys.LMenu);
        Assert.Equal(KeyDecision.PassThrough, Down(e, Backtick));
        Assert.Empty(e.SetPaused(false));
    }

    [Fact]
    public void Configure_switches_chord_and_cancels_a_take()
    {
        var e = Toggle();
        Down(e, VirtualKeys.LMenu);
        Down(e, Backtick);
        Up(e, Backtick);
        Up(e, VirtualKeys.LMenu);
        Assert.Equal([Cancel], e.Configure(new Hotkey(Modifiers.Ctrl, VirtualKeys.F1 + 8), HotkeyMode.Hold));

        Down(e, VirtualKeys.RControl);
        // Ctrl is not Alt or Win, so no mask is needed.
        Assert.Equal([Start], Down(e, VirtualKeys.F1 + 8).Actions);
        Assert.Equal([Stop], Up(e, VirtualKeys.RControl, afterMs: 600).Actions);
    }

    [Fact]
    public void Win_chord_is_masked_too()
    {
        var e = new HotkeyEngine(new Hotkey(Modifiers.Win, VirtualKeys.Space), HotkeyMode.Hold);
        Down(e, VirtualKeys.LWin);
        Assert.Equal([MaskModifiers, Start], Down(e, VirtualKeys.Space).Actions);
        Assert.Equal([Stop], Up(e, VirtualKeys.LWin, afterMs: 700).Actions);
    }

    [Fact]
    public void Mask_is_sent_once_while_alt_stays_down()
    {
        var e = Hold();
        Down(e, VirtualKeys.LMenu);
        Assert.Equal([MaskModifiers, Start], Down(e, Backtick).Actions);
        Up(e, Backtick, afterMs: 500);
        Assert.Equal([Start], Down(e, Backtick).Actions);   // second take, Alt never released
    }

    [Fact]
    public void Function_key_alone_works_without_modifiers()
    {
        var e = new HotkeyEngine(new Hotkey(Modifiers.None, VirtualKeys.F1 + 12), HotkeyMode.Hold);
        Assert.Equal([Start], Down(e, VirtualKeys.F1 + 12).Actions);
        Assert.Equal([Stop], Up(e, VirtualKeys.F1 + 12, afterMs: 500).Actions);
    }

    [Fact]
    public void Recording_ended_elsewhere_lets_the_next_chord_start()
    {
        var e = Toggle();
        Down(e, VirtualKeys.LMenu);
        Down(e, Backtick);
        Up(e, Backtick);
        e.NotifyRecordingEnded();
        Assert.Equal([Start], Down(e, Backtick).Actions);   // Alt still held: already masked
    }

    [Fact]
    public void Missed_modifier_release_is_fixed_by_sync()
    {
        var e = Hold();
        Down(e, VirtualKeys.LMenu);
        e.SyncModifiers(Modifiers.None);          // the hook never saw Alt go up
        Assert.Equal(KeyDecision.PassThrough, Down(e, Backtick));
    }
}
