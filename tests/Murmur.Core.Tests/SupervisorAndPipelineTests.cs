using Murmur.Core.Dictation;
using Murmur.Core.Overlay;
using Murmur.Core.Settings;
using Murmur.Core.Transcription;

namespace Murmur.Core.Tests;

internal sealed class FakeServer : IGenieXServer
{
    public Func<int, bool> UpAfterChecks { get; set; } = _ => true;
    public Func<byte[], string> Answer { get; set; } = _ => "";
    public Exception? Throw { get; set; }
    public int UpChecks { get; private set; }
    public List<(int WavBytes, double Seconds, TimeSpan Timeout)> Calls { get; } = [];
    public List<TranscriptPrompt> Prompts { get; } = [];
    public int? PromptTokens { get; set; }

    public Task<bool> IsUpAsync(CancellationToken ct) => Task.FromResult(UpAfterChecks(++UpChecks));

    public Task<TranscriptReply> TranscribeAsync(byte[] wav, double seconds, TranscriptPrompt prompt, TimeSpan timeout, CancellationToken ct)
    {
        Calls.Add((wav.Length, seconds, timeout));
        Prompts.Add(prompt);
        if (Throw is not null) throw Throw;
        return Task.FromResult(new TranscriptReply(Answer(wav), PromptTokens, PromptTokens is null ? null : 5));
    }
}

internal sealed class FakeLauncher(string? found) : IGenieXLauncher
{
    public List<string> Launched { get; } = [];
    public string? Find(string? configuredPath) => found;
    public void Launch(string exePath) => Launched.Add(exePath);
}

internal sealed class FakeRecorder(float[] take) : IAudioRecorder
{
    public bool Started, Cancelled;
    public Task StartAsync(IProgress<double> level, CancellationToken ct) { Started = true; return Task.CompletedTask; }
    public Task<float[]> StopAsync() => Task.FromResult(take);
    public Task CancelAsync() { Cancelled = true; return Task.CompletedTask; }
}

internal sealed class FakeInserter : ITextInserter
{
    public List<string> Inserted { get; } = [];
    public InsertOutcome Outcome { get; set; } = InsertOutcome.Pasted;
    public Task<InsertOutcome> InsertAsync(string text, CancellationToken ct) { Inserted.Add(text); return Task.FromResult(Outcome); }
}

public sealed class SupervisorTests
{
    private static GenieXSupervisor New(FakeLauncher l) => new(l)
    {
        PollInterval = TimeSpan.FromMilliseconds(5),
        StartTimeout = TimeSpan.FromMilliseconds(300),
    };

    [Fact]
    public async Task Running_server_is_warmed_up_with_silence()
    {
        var server = new FakeServer();
        var l = new FakeLauncher("geniex.exe");
        var sup = New(l);
        var seen = new List<SpeechStatus>();
        sup.StateChanged += s => seen.Add(s.Status);
        await sup.EnsureReadyAsync(server, new MurmurSettings());
        Assert.True(sup.State.IsReady);
        Assert.Empty(l.Launched);
        Assert.Equal([SpeechStatus.Checking, SpeechStatus.LoadingModel, SpeechStatus.Ready], seen);
        Assert.Equal(0.5, Assert.Single(server.Calls).Seconds);
    }

    [Fact]
    public async Task Stopped_server_is_started_when_allowed()
    {
        var server = new FakeServer { UpAfterChecks = n => n >= 3 };
        var l = new FakeLauncher(@"C:\GenieX\geniex.exe");
        var sup = New(l);
        await sup.EnsureReadyAsync(server, new MurmurSettings());
        Assert.Equal([@"C:\GenieX\geniex.exe"], l.Launched);
        Assert.True(sup.State.IsReady);
    }

    [Fact]
    public async Task Stopped_server_is_left_alone_when_auto_start_is_off()
    {
        var l = new FakeLauncher("geniex.exe");
        var sup = New(l);
        await sup.EnsureReadyAsync(new FakeServer { UpAfterChecks = _ => false }, new MurmurSettings { LaunchGenieX = false });
        Assert.Equal(SpeechStatus.NotRunning, sup.State.Status);
        Assert.Empty(l.Launched);
    }

    [Fact]
    public async Task Missing_geniex_says_where_to_set_it()
    {
        var sup = New(new FakeLauncher(null));
        await sup.EnsureReadyAsync(new FakeServer { UpAfterChecks = _ => false }, new MurmurSettings());
        Assert.Equal(SpeechStatus.NotFound, sup.State.Status);
        Assert.Contains("Settings", sup.State.Message);
    }

    [Fact]
    public async Task Server_that_never_answers_fails_after_the_timeout()
    {
        var sup = New(new FakeLauncher("geniex.exe"));
        await sup.EnsureReadyAsync(new FakeServer { UpAfterChecks = _ => false }, new MurmurSettings());
        Assert.Equal(SpeechStatus.Failed, sup.State.Status);
    }

    [Fact]
    public async Task Warm_up_error_is_reported()
    {
        var sup = New(new FakeLauncher("geniex.exe"));
        var server = new FakeServer { Throw = new GenieXException(GenieXError.ServerError, "GenieX returned an error (500); see the log") };
        await sup.EnsureReadyAsync(server, new MurmurSettings());
        Assert.Equal(SpeechStatus.Failed, sup.State.Status);
        Assert.Contains("500", sup.State.Message);
    }

    [Fact]
    public void Locator_prefers_the_configured_path_then_path_then_usual_places()
    {
        var env = new Dictionary<string, string?> { ["PATH"] = "/a;/b".Replace(';', Path.PathSeparator), ["LOCALAPPDATA"] = "/local" };
        string? Env(string k) => env.GetValueOrDefault(k);
        var local = Path.Combine("/local", "Programs", "GenieX", "geniex.exe");
        Assert.Equal(local, GeniexLocator.Find(null, p => p == local, Env));
        Assert.Equal(Path.Combine("/b", "geniex.exe"), GeniexLocator.Find(null, p => p == local || p == Path.Combine("/b", "geniex.exe"), Env));
        Assert.Equal("/x/geniex.exe", GeniexLocator.Find("/x/geniex.exe", _ => true, Env));
        Assert.Null(GeniexLocator.Find("/x/geniex.exe", p => p == local, Env));
        Assert.Null(GeniexLocator.Find(null, _ => false, Env));
    }
}

public sealed class PipelineTests
{
    private static float[] Speech(double seconds) => AudioTests.Sine(220, seconds, amp: 0.2f);

    private static (GenieXDictationPipeline P, FakeServer S, FakeInserter I) New(float[] take, bool warm = true, Func<bool>? missing = null)
    {
        var s = new FakeServer { Answer = _ => "Hello there." };
        var i = new FakeInserter();
        var p = new GenieXDictationPipeline(new FakeRecorder(take), () => s, i, () => warm, serverMissing: missing);
        return (p, s, i);
    }

    [Fact]
    public async Task Speech_is_transcribed_and_inserted()
    {
        var (p, s, i) = New(Speech(2));
        var r = await p.FinishAsync(default);
        Assert.Equal("Hello there.", r.Text);
        Assert.Null(r.OverlayText);
        Assert.Equal(["Hello there."], i.Inserted);
        Assert.Equal(TimeSpan.FromSeconds(20), Assert.Single(s.Calls).Timeout);
    }

    [Fact]
    public async Task Cold_model_gets_the_long_timeout()
    {
        var (p, s, _) = New(Speech(1), warm: false);
        await p.FinishAsync(default);
        Assert.Equal(TimeSpan.FromSeconds(120), Assert.Single(s.Calls).Timeout);
    }

    [Fact]
    public async Task Silence_never_reaches_the_model()
    {
        var (p, s, i) = New(new float[32000]);
        var r = await p.FinishAsync(default);
        Assert.Equal("Didn't hear anything", r.OverlayText);
        Assert.Empty(s.Calls);
        Assert.Empty(i.Inserted);
    }

    [Fact]
    public async Task No_words_back_inserts_nothing()
    {
        var (p, s, i) = New(Speech(1));
        s.Answer = _ => "  ";
        var r = await p.FinishAsync(default);
        Assert.Equal("Didn't catch any words", r.OverlayText);
        Assert.Empty(i.Inserted);
    }

    [Fact]
    public async Task Long_take_is_sent_in_clips_and_joined()
    {
        var (p, s, i) = New(Speech(40));
        int n = 0;
        s.Answer = _ => ++n == 1 ? "First part." : "Second part.";
        await p.FinishAsync(default);
        Assert.Equal(2, s.Calls.Count);
        Assert.Equal(["First part. Second part."], i.Inserted);
    }

    [Fact]
    public async Task Missing_server_is_restarted_and_explained()
    {
        bool asked = false;
        var (p, s, i) = New(Speech(1), missing: () => asked = true);
        s.Throw = new GenieXException(GenieXError.NotRunning, "GenieX isn't running");
        var ex = await Assert.ThrowsAsync<DictationException>(() => p.FinishAsync(default));
        Assert.True(asked);
        Assert.Contains("starting it", ex.Message);
        Assert.Empty(i.Inserted);
    }

    [Fact]
    public async Task Missing_server_that_may_not_be_started_says_so()
    {
        var (p, s, _) = New(Speech(1), missing: () => false);
        s.Throw = new GenieXException(GenieXError.NotRunning, "GenieX isn't running. Start it, or let Murmur start it in Settings");
        var ex = await Assert.ThrowsAsync<DictationException>(() => p.FinishAsync(default));
        Assert.Equal("GenieX isn't running. Start it, or let Murmur start it in Settings", ex.Message);
    }

    [Fact]
    public async Task Text_left_on_the_clipboard_says_how_to_paste()
    {
        var (p, _, i) = New(Speech(1));
        i.Outcome = InsertOutcome.CopiedOnly;
        var r = await p.FinishAsync(default);
        Assert.Equal("Copied. Press Ctrl+V to paste", r.OverlayText);
    }

    [Fact]
    public async Task Coordinator_shows_the_error_and_resets_the_hotkey()
    {
        var (p, s, _) = New(Speech(1));
        s.Throw = new GenieXException(GenieXError.Timeout, "GenieX didn't answer within 20 seconds");
        var overlay = new OverlayController(new ManualTime());
        bool reset = false;
        var c = new DictationCoordinator(p, overlay, () => reset = true);
        await c.HandleAsync(Hotkeys.HotkeyAction.Start);
        await c.HandleAsync(Hotkeys.HotkeyAction.Stop);
        Assert.Equal(OverlayState.Error, overlay.Current.State);
        Assert.Equal("GenieX didn't answer within 20 seconds", overlay.Current.Text);
        Assert.True(reset);
    }
}
