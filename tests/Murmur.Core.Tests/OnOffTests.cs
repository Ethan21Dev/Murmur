using Murmur.Core.Settings;
using Murmur.Core.Transcription;

namespace Murmur.Core.Tests;

public sealed class OnOffTests
{
    private const string NpuLog = "ggml-hex: Hexagon Arch version v73";

    private static GenieXSupervisor New(FakeLauncher l, List<string>? lines = null) =>
        new(l, log: lines is null ? null : lines.Add, readLog: _ => NpuLog)
        {
            PollInterval = TimeSpan.FromMilliseconds(5),
            StartTimeout = TimeSpan.FromMilliseconds(300),
        };

    // Up once Murmur has started a GenieX that is still running.
    private static FakeServer ServerFor(FakeLauncher l) =>
        new() { UpAfterChecks = _ => l.Started.Count > 0 && !l.Started[^1].HasExited };

    [Fact]
    public async Task Off_stops_murmurs_geniex_to_free_the_npu()
    {
        var l = new FakeLauncher("geniex.exe");
        var sup = New(l);
        await sup.EnsureReadyAsync(ServerFor(l), new MurmurSettings());
        Assert.True(sup.State.IsReady);

        sup.TurnOff();
        Assert.True(l.Started[0].Stopped);
        Assert.Equal(SpeechStatus.Off, sup.State.Status);
        Assert.Equal(SpeechMessages.Off, sup.State.Message);
        Assert.False(sup.State.IsProblem);
        Assert.False(sup.OwnsServer);
    }

    [Fact]
    public async Task While_off_nothing_starts_geniex_again()
    {
        var l = new FakeLauncher("geniex.exe");
        var server = ServerFor(l);
        var sup = New(l);
        await sup.EnsureReadyAsync(server, new MurmurSettings());
        sup.TurnOff();

        await sup.EnsureReadyAsync(server, new MurmurSettings());
        await sup.RestartAsync(server, new MurmurSettings());
        Assert.False(sup.NeedsCheck());
        Assert.False(sup.FallBack("test"));
        Assert.Single(l.Launched);
        Assert.Equal(SpeechStatus.Off, sup.State.Status);
    }

    [Fact]
    public async Task On_starts_geniex_and_loads_the_model_again()
    {
        var l = new FakeLauncher("geniex.exe");
        var server = ServerFor(l);
        var sup = New(l);
        await sup.EnsureReadyAsync(server, new MurmurSettings());
        sup.TurnOff();

        await sup.TurnOnAsync(server, new MurmurSettings());
        Assert.False(sup.IsOff);
        Assert.True(sup.State.IsReady);
        Assert.Equal(2, l.Launched.Count);
        Assert.Equal(ComputeKind.Npu, sup.State.Compute);
    }

    [Fact]
    public async Task Off_during_a_start_stops_it_and_stays_off()
    {
        var l = new FakeLauncher("geniex.exe");
        GenieXSupervisor? sup = null;
        // GenieX never answers, so the start is still polling when dictation is turned off.
        var server = new FakeServer { UpAfterChecks = _ => false };
        l.OnLaunch = (_, _) => Task.Run(async () => { await Task.Delay(30); sup!.TurnOff(); });
        sup = New(l);
        sup.StartTimeout = TimeSpan.FromSeconds(5);
        await sup.EnsureReadyAsync(server, new MurmurSettings());
        Assert.Equal(SpeechStatus.Off, sup.State.Status);
        Assert.True(l.Started[0].Stopped);
        Assert.Single(l.Launched);
        Assert.False(sup.UsesHostBufWorkaround);
    }

    [Fact]
    public async Task Geniex_started_outside_murmur_is_left_running_and_said_so()
    {
        var l = new FakeLauncher("geniex.exe");
        var sup = New(l);
        await sup.EnsureReadyAsync(new FakeServer(), new MurmurSettings());
        sup.TurnOff();
        Assert.Equal(SpeechMessages.OffButExternal, sup.State.Message);
        Assert.Empty(l.Launched);
    }

    [Fact]
    public async Task Quitting_stops_only_murmurs_own_geniex()
    {
        var l = new FakeLauncher("geniex.exe");
        var sup = New(l);
        await sup.EnsureReadyAsync(ServerFor(l), new MurmurSettings());
        sup.StopOwnServer("Murmur is quitting");
        Assert.True(l.Started[0].Stopped);

        var outside = New(new FakeLauncher("geniex.exe"));
        await outside.EnsureReadyAsync(new FakeServer(), new MurmurSettings());
        outside.StopOwnServer("Murmur is quitting"); // nothing to stop, no error
        Assert.False(outside.OwnsServer);
    }

    [Fact]
    public async Task A_geniex_an_earlier_murmur_started_is_taken_back_and_can_be_stopped()
    {
        var earlier = new FakeStarted { LogPath = "geniex.log" };
        var l = new FakeLauncher("geniex.exe") { Earlier = earlier };
        var lines = new List<string>();
        var sup = New(l, lines);
        await sup.EnsureReadyAsync(new FakeServer(), new MurmurSettings());
        Assert.True(sup.OwnsServer);
        Assert.Empty(l.Launched);
        Assert.Equal(ComputeKind.Npu, sup.State.Compute);
        Assert.Contains(lines, s => s.StartsWith("Using the GenieX an earlier Murmur started"));

        sup.TurnOff();
        Assert.True(earlier.Stopped);
        Assert.Equal(SpeechMessages.Off, sup.State.Message);
    }

    [Fact]
    public void Starting_off_still_frees_a_geniex_an_earlier_murmur_left_running()
    {
        var earlier = new FakeStarted();
        var sup = New(new FakeLauncher("geniex.exe") { Earlier = earlier });
        sup.TurnOff();
        Assert.True(earlier.Stopped);
        Assert.Equal(SpeechStatus.Off, sup.State.Status);
    }

    [Fact]
    public void The_switch_is_on_by_default_and_remembered()
    {
        Assert.True(new MurmurSettings().DictationOn);
        Assert.False(new MurmurSettings { DictationOn = false }.Clone().DictationOn);
        var path = Path.Combine(Path.GetTempPath(), "murmur-onoff-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new SettingsStore(path);
            store.Save(new MurmurSettings { DictationOn = false });
            Assert.False(store.Load().Settings.DictationOn);
        }
        finally { File.Delete(path); }
    }
}
