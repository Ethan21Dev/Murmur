using Murmur.Core.Dictation;
using Murmur.Core.Hotkeys;
using Murmur.Core.Overlay;

namespace Murmur.Core.Tests;

public class OverlayControllerTests
{
    [Fact]
    public void Starts_hidden()
    {
        var o = new OverlayController();
        Assert.False(o.Current.Visible);
    }

    [Fact]
    public void Success_fades_after_its_time()
    {
        var t = new ManualTime();
        var o = new OverlayController(t);
        o.ShowRecording();
        o.ShowProcessing();
        o.ShowSuccess("Inserted");
        Assert.Equal(OverlayState.Success, o.Current.State);
        t.Advance(800); o.Tick();
        Assert.Equal(OverlayState.Success, o.Current.State);
        t.Advance(200); o.Tick();
        Assert.Equal(OverlayState.Hidden, o.Current.State);
    }

    [Fact]
    public void Error_stays_longer_than_success()
    {
        var t = new ManualTime();
        var o = new OverlayController(t);
        o.ShowError("GenieX isn't running");
        t.Advance(5000); o.Tick();
        Assert.Equal(OverlayState.Error, o.Current.State);
        Assert.Equal("GenieX isn't running", o.Current.Text);
        t.Advance(1000); o.Tick();
        Assert.False(o.Current.Visible);
    }

    [Fact]
    public void A_new_recording_cancels_a_pending_fade()
    {
        var t = new ManualTime();
        var o = new OverlayController(t);
        o.ShowSuccess();
        o.ShowRecording();
        t.Advance(5000); o.Tick();
        Assert.Equal(OverlayState.Recording, o.Current.State);
    }

    [Fact]
    public void Level_only_applies_while_recording_and_is_clamped()
    {
        var o = new OverlayController();
        o.SetLevel(0.5);
        Assert.Equal(0, o.Current.Level);
        o.ShowRecording();
        o.SetLevel(2);
        Assert.Equal(1, o.Current.Level);
        o.SetLevel(double.NaN);
        Assert.Equal(0, o.Current.Level);
    }

    [Fact]
    public void Changed_fires_once_per_change()
    {
        var o = new OverlayController();
        var seen = new List<OverlayState>();
        o.Changed += v => seen.Add(v.State);
        o.ShowRecording();
        o.ShowRecording();
        o.ShowProcessing();
        o.Hide();
        Assert.Equal([OverlayState.Recording, OverlayState.Processing, OverlayState.Hidden], seen);
    }

    [Fact]
    public void Empty_error_text_gets_a_default()
    {
        var o = new OverlayController();
        o.ShowError(" ");
        Assert.Equal("Something went wrong", o.Current.Text);
    }
}

public class DictationCoordinatorTests
{
    private sealed class FakePipeline : IDictationPipeline
    {
        public Exception? StartError, FinishError;
        public DictationResult Result = new("hello world");
        public int Starts, Finishes, Cancels;
        public Task StartAsync(IProgress<double> level, CancellationToken ct)
        {
            Starts++;
            return StartError is null ? Task.CompletedTask : Task.FromException(StartError);
        }
        public Task<DictationResult> FinishAsync(CancellationToken ct)
        {
            Finishes++;
            return FinishError is null ? Task.FromResult(Result) : Task.FromException<DictationResult>(FinishError);
        }
        public Task CancelAsync() { Cancels++; return Task.CompletedTask; }
    }

    private static (DictationCoordinator, FakePipeline, OverlayController, Func<int>) Make()
    {
        var p = new FakePipeline();
        var o = new OverlayController();
        int ended = 0;
        var c = new DictationCoordinator(p, o, () => ended++);
        return (c, p, o, () => ended);
    }

    [Fact]
    public async Task Start_then_stop_shows_recording_then_success()
    {
        var (c, p, o, _) = Make();
        await c.HandleAsync(HotkeyAction.Start);
        Assert.Equal(OverlayState.Recording, o.Current.State);
        Assert.True(c.IsBusy);
        await c.HandleAsync(HotkeyAction.Stop);
        Assert.Equal(OverlayState.Success, o.Current.State);
        Assert.Equal("Inserted", o.Current.Text);
        Assert.Equal("hello world", c.LastText);
        Assert.False(c.IsBusy);
        Assert.Equal((1, 1, 0), (p.Starts, p.Finishes, p.Cancels));
    }

    [Fact]
    public async Task Pipeline_wording_overrides_success_text()
    {
        var (c, p, o, _) = Make();
        p.Result = new DictationResult("", "Hotkey works");
        await c.HandleAsync(HotkeyAction.Start);
        await c.HandleAsync(HotkeyAction.Stop);
        Assert.Equal("Hotkey works", o.Current.Text);
    }

    [Fact]
    public async Task Empty_text_says_nothing_heard()
    {
        var (c, p, o, _) = Make();
        p.Result = new DictationResult("  ");
        await c.HandleAsync(HotkeyAction.Start);
        await c.HandleAsync(HotkeyAction.Stop);
        Assert.Equal("Nothing heard", o.Current.Text);
    }

    [Fact]
    public async Task Cancel_hides_the_overlay()
    {
        var (c, p, o, _) = Make();
        await c.HandleAsync(HotkeyAction.Start);
        await c.HandleAsync(HotkeyAction.Cancel);
        Assert.False(o.Current.Visible);
        Assert.Equal(1, p.Cancels);
        Assert.False(c.IsBusy);
    }

    [Fact]
    public async Task Start_failure_shows_error_and_resets_the_hotkey()
    {
        var (c, p, o, ended) = Make();
        p.StartError = new InvalidOperationException("Microphone is off");
        await c.HandleAsync(HotkeyAction.Start);
        Assert.Equal(OverlayState.Error, o.Current.State);
        Assert.Equal("Microphone is off", o.Current.Text);
        Assert.Equal(1, ended());
        Assert.False(c.IsBusy);
    }

    [Fact]
    public async Task Finish_failure_shows_error()
    {
        var (c, p, o, ended) = Make();
        p.FinishError = new TimeoutException("GenieX took too long");
        await c.HandleAsync(HotkeyAction.Start);
        await c.HandleAsync(HotkeyAction.Stop);
        Assert.Equal("GenieX took too long", o.Current.Text);
        Assert.Equal(1, ended());
    }

    [Fact]
    public async Task Stop_without_start_does_nothing()
    {
        var (c, p, o, _) = Make();
        await c.HandleAsync(HotkeyAction.Stop);
        await c.HandleAsync(HotkeyAction.Cancel);
        Assert.False(o.Current.Visible);
        Assert.Equal((0, 0, 0), (p.Starts, p.Finishes, p.Cancels));
    }

    [Fact]
    public async Task Second_start_while_busy_is_ignored()
    {
        var (c, p, _, _) = Make();
        await c.HandleAsync(HotkeyAction.Start);
        await c.HandleAsync(HotkeyAction.Start);
        Assert.Equal(1, p.Starts);
    }

    [Fact]
    public async Task Shell_check_pipeline_reports_hotkey_works()
    {
        var o = new OverlayController();
        var c = new DictationCoordinator(new ShellCheckPipeline { ProcessingMs = 10 }, o, () => { });
        await c.HandleAsync(HotkeyAction.Start);
        await Task.Delay(120);
        await c.HandleAsync(HotkeyAction.Stop);
        Assert.Equal("Hotkey works", o.Current.Text);
    }
}
