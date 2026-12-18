using Murmur.Core.Dictation;
using Murmur.Core.Overlay;
using Murmur.Core.Settings;
using Murmur.Core.Transcription;

namespace Murmur.Core.Tests;

public sealed class NpuEvidenceTests
{
    // Lines in the shape the M1 gate saw on the test laptop (Dec 18).
    private const string NpuLog = """
        ggml-hex: Hexagon backend (experimental) : allocating new registry : ndev 1
        ggml-hex: Hexagon Arch version v73
        ggml-hex: allocating new session: HTP0
        load_tensors:   HTP0 model buffer size =  1234.56 MiB
        srv  update_slots: all slots are idle
        """;

    [Fact]
    public void Hexagon_lines_mean_the_npu_with_its_version()
    {
        var c = NpuEvidence.Read(NpuLog);
        Assert.Equal(ComputeKind.Npu, c.Kind);
        Assert.Equal("v73", c.Arch);
        Assert.Equal("NPU (Hexagon v73)", c.Label);
        Assert.Contains(c.Evidence, l => l.Contains("HTP0"));
    }

    [Theory]
    [InlineData("ggml-hex: Device 'HTP0' not found")]
    [InlineData("llama: falling back to CPU")]
    [InlineData("load_tensors: offloaded 0/35 layers to GPU")]
    [InlineData("ggml-hex: buffer mapping failed")]
    public void An_npu_error_means_the_cpu_even_with_hexagon_lines(string problem)
    {
        var c = NpuEvidence.Read(NpuLog + "\n" + problem);
        Assert.Equal(ComputeKind.Cpu, c.Kind);
        Assert.Equal("CPU, not the NPU", c.Label);
        Assert.Single(c.Problems);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("srv  listening on 127.0.0.1:18181")]
    public void No_hexagon_lines_is_not_confirmed(string? log)
    {
        var c = NpuEvidence.Read(log);
        Assert.Equal(ComputeKind.Unknown, c.Kind);
        Assert.Equal("not confirmed", c.Label);
    }

    [Fact]
    public void Lines_are_cleaned_of_colour_and_prefixes()
    {
        Assert.Equal("ggml-hex: allocating new session: HTP0",
            NpuEvidence.Clean("\u001b[32m12:00:01 I ggml-hex: allocating new session: HTP0\u001b[0m\r"));
    }
}

public sealed class RecoveryTests
{
    private static GenieXSupervisor New(FakeLauncher l, string? log, List<string>? lines = null) =>
        new(l, log: lines is null ? null : lines.Add, readLog: _ => log)
        {
            PollInterval = TimeSpan.FromMilliseconds(5),
            StartTimeout = TimeSpan.FromMilliseconds(300),
        };

    private const string NpuLog = "ggml-hex: Hexagon Arch version v73\nggml-hex: allocating new session: HTP0";

    [Fact]
    public async Task Ready_server_that_murmur_started_reports_the_npu()
    {
        var sup = New(new FakeLauncher("geniex.exe"), NpuLog);
        await sup.EnsureReadyAsync(new FakeServer { UpAfterChecks = n => n >= 2 }, new MurmurSettings());
        Assert.True(sup.State.IsReady);
        Assert.Equal(ComputeKind.Npu, sup.State.Compute);
        Assert.Equal("NPU (Hexagon v73)", sup.State.NpuText);
        Assert.Equal("Ready", sup.State.Message);
    }

    [Fact]
    public async Task Cpu_fallback_is_ready_but_says_so()
    {
        var lines = new List<string>();
        var sup = New(new FakeLauncher("geniex.exe"), "llama: falling back to CPU", lines);
        await sup.EnsureReadyAsync(new FakeServer { UpAfterChecks = n => n >= 2 }, new MurmurSettings());
        Assert.True(sup.State.IsReady);
        Assert.Equal(ComputeKind.Cpu, sup.State.Compute);
        Assert.Equal(SpeechMessages.OnCpu, sup.State.Message);
        Assert.Contains(lines, l => l.Contains("not on the NPU"));
    }

    [Fact]
    public async Task Server_started_outside_murmur_is_not_confirmed_and_never_read()
    {
        bool read = false;
        var sup = new GenieXSupervisor(new FakeLauncher("geniex.exe"), readLog: _ => { read = true; return NpuLog; });
        await sup.EnsureReadyAsync(new FakeServer(), new MurmurSettings());
        Assert.True(sup.State.IsReady);
        Assert.Equal(ComputeKind.Unknown, sup.State.Compute);
        Assert.Contains("started outside Murmur", sup.State.NpuText);
        Assert.False(read);
        Assert.False(sup.OwnsServer);
    }

    [Fact]
    public async Task Npu_load_failure_says_what_to_do()
    {
        var l = new FakeLauncher("geniex.exe");
        var server = new FakeServer { UpAfterChecks = n => n >= 2 };
        var sup = New(l, "ggml-hex: Failed to create device");
        // The warm-up fails with and without the HOSTBUF workaround, so the error is shown.
        server.Throw = new GenieXException(GenieXError.ServerError, "GenieX returned an error (500); see the log", "HTTP 500: load failed");
        await sup.EnsureReadyAsync(server, new MurmurSettings());
        Assert.Equal(SpeechStatus.Failed, sup.State.Status);
        Assert.Equal(SpeechMessages.NpuFailed, sup.State.Message);
        Assert.Equal([false, true], l.Workaround);
    }

    [Fact]
    public async Task Missing_model_says_how_to_download_it()
    {
        var server = new FakeServer { Throw = new GenieXException(GenieXError.ServerError, "GenieX returned an error (404); see the log", "HTTP 404: model not found") };
        var sup = New(new FakeLauncher("geniex.exe"), null);
        await sup.EnsureReadyAsync(server, new MurmurSettings());
        Assert.Equal(SpeechStatus.Failed, sup.State.Status);
        Assert.Equal(SpeechMessages.ModelMissing(new MurmurSettings().Model), sup.State.Message);
        Assert.Contains("geniex pull google/gemma-4-E2B", sup.State.Message);
    }

    [Fact]
    public async Task Warm_up_timeout_points_to_restart()
    {
        var server = new FakeServer { Throw = new GenieXException(GenieXError.Timeout, "GenieX didn't answer within 180 seconds") };
        var sup = New(new FakeLauncher("geniex.exe"), null);
        await sup.EnsureReadyAsync(server, new MurmurSettings());
        Assert.Equal(SpeechMessages.LoadTimeout(sup.WarmUpTimeout), sup.State.Message);
        Assert.Contains("Restart GenieX", sup.State.Message);
    }

    [Fact]
    public async Task Start_timeout_points_to_restart()
    {
        var sup = New(new FakeLauncher("geniex.exe"), null);
        await sup.EnsureReadyAsync(new FakeServer { UpAfterChecks = _ => false }, new MurmurSettings());
        Assert.Equal(SpeechStatus.Failed, sup.State.Status);
        Assert.Contains("Restart GenieX", sup.State.Message);
    }

    [Fact]
    public async Task Exited_server_is_noticed_and_started_again()
    {
        var l = new FakeLauncher("geniex.exe");
        int ups = 0;
        bool down = false;
        var server = new FakeServer { UpAfterChecks = _ => !down && ++ups >= 2 };
        var sup = New(l, NpuLog);
        await sup.EnsureReadyAsync(server, new MurmurSettings());
        Assert.False(sup.NeedsCheck());

        l.Started[0].HasExited = true; // GenieX closed or crashed
        down = true;
        Assert.True(sup.NeedsCheck());
        Assert.Equal(SpeechStatus.NotRunning, sup.State.Status);
        Assert.Equal(SpeechMessages.Stopped, sup.State.Message);

        down = false; ups = 0;
        await sup.EnsureReadyAsync(server, new MurmurSettings());
        Assert.True(sup.State.IsReady);
        Assert.Equal(2, l.Launched.Count);
    }

    [Fact]
    public async Task Not_running_and_not_found_are_checked_again_but_failures_are_not()
    {
        var off = New(new FakeLauncher("geniex.exe"), null);
        await off.EnsureReadyAsync(new FakeServer { UpAfterChecks = _ => false }, new MurmurSettings { LaunchGenieX = false });
        Assert.True(off.NeedsCheck());

        var missing = New(new FakeLauncher(null), null);
        await missing.EnsureReadyAsync(new FakeServer { UpAfterChecks = _ => false }, new MurmurSettings());
        Assert.True(missing.NeedsCheck());

        var failed = New(new FakeLauncher("geniex.exe"), null);
        await failed.EnsureReadyAsync(new FakeServer { UpAfterChecks = _ => false }, new MurmurSettings());
        Assert.Equal(SpeechStatus.Failed, failed.State.Status);
        Assert.False(failed.NeedsCheck());
    }

    [Fact]
    public async Task Not_running_recovers_once_geniex_is_started_by_hand()
    {
        bool up = false;
        var server = new FakeServer { UpAfterChecks = _ => up };
        var sup = New(new FakeLauncher("geniex.exe"), null);
        var settings = new MurmurSettings { LaunchGenieX = false };
        await sup.EnsureReadyAsync(server, settings);
        Assert.Equal(SpeechStatus.NotRunning, sup.State.Status);
        up = true;
        Assert.True(sup.NeedsCheck());
        await sup.EnsureReadyAsync(server, settings);
        Assert.True(sup.State.IsReady);
    }

    [Fact]
    public async Task Restart_stops_murmurs_geniex_and_starts_it_again()
    {
        var l = new FakeLauncher("geniex.exe");
        bool afterStop = false;
        var server = new FakeServer { UpAfterChecks = _ => afterStop ? l.Started.Count == 2 : l.Started.Count == 1 };
        var sup = New(l, NpuLog);
        await sup.EnsureReadyAsync(server, new MurmurSettings());
        afterStop = true;
        await sup.RestartAsync(server, new MurmurSettings());
        Assert.True(l.Started[0].Stopped);
        Assert.Equal(2, l.Launched.Count);
        Assert.True(sup.State.IsReady);
    }

    [Fact]
    public async Task Restart_leaves_a_geniex_started_outside_murmur_running()
    {
        var l = new FakeLauncher("geniex.exe");
        var lines = new List<string>();
        var sup = New(l, null, lines);
        var server = new FakeServer();
        await sup.EnsureReadyAsync(server, new MurmurSettings());
        await sup.RestartAsync(server, new MurmurSettings());
        Assert.Empty(l.Launched);
        Assert.True(sup.State.IsReady);
        Assert.Contains(lines, s => s.Contains("only checked again"));
    }

    [Fact]
    public async Task Npu_lines_written_late_are_picked_up_on_the_next_check()
    {
        string? log = "srv listening";
        var sup = new GenieXSupervisor(new FakeLauncher("geniex.exe"), readLog: _ => log)
        { PollInterval = TimeSpan.FromMilliseconds(5) };
        await sup.EnsureReadyAsync(new FakeServer { UpAfterChecks = n => n >= 2 }, new MurmurSettings());
        Assert.Equal(ComputeKind.Unknown, sup.State.Compute);
        log = NpuLog;
        Assert.False(sup.NeedsCheck());
        Assert.Equal(ComputeKind.Npu, sup.State.Compute);
    }
}

public sealed class GenieXLogTests
{
    private const string NpuLog = "ggml-hex: Hexagon Arch version v73, DMA64 disabled";

    [Fact]
    public void Geniex_is_started_at_debug_so_the_npu_lines_show() =>
        Assert.Equal("debug", GenieXLogLevel.Default);

    [Fact]
    public void The_line_geniex_wrote_on_the_laptop_confirms_the_npu()
    {
        // From a debug run on the test laptop, Dec 18.
        var c = NpuEvidence.Read("Dec 18 14:45:58.163 DBG go\\ml.go:271 [ML] [plugins/llama_cpp/src/plugin.cpp:83:ggml_to_geniex_log] ggml-hex: Hexagon Arch version v73, DMA64 disabled\n"
            + "Dec 18 14:45:58.163 DBG go\\ml.go:271 [ML] [plugins/llama_cpp/src/plugin.cpp:83:ggml_to_geniex_log] ggml-hex: device 0: HTP0 (phys=0, virt=0, domain=cdsp:3)");
        Assert.Equal(ComputeKind.Npu, c.Kind);
        Assert.Equal("NPU (Hexagon v73)", c.Label);
    }

    [Fact]
    public async Task No_npu_lines_is_written_to_the_log_on_the_first_and_last_try()
    {
        var lines = new List<string>();
        var sup = new GenieXSupervisor(new FakeLauncher("geniex.exe"), log: lines.Add, readLog: _ => "srv listening")
        { PollInterval = TimeSpan.FromMilliseconds(5) };
        await sup.EnsureReadyAsync(new FakeServer { UpAfterChecks = n => n >= 2 }, new MurmurSettings());
        Assert.Single(lines, l => l.StartsWith("GenieX log doesn't show NPU lines yet"));
        for (int i = 0; i < 10; i++) sup.NeedsCheck();
        Assert.Single(lines, l => l.StartsWith("GenieX log still doesn't show NPU lines"));
        Assert.Equal(2, lines.Count(l => l.Contains("NPU lines")));
    }

    [Fact]
    public async Task A_big_geniex_log_is_noted_once()
    {
        var lines = new List<string>();
        long size = 1000;
        var sup = new GenieXSupervisor(new FakeLauncher("geniex.exe"), log: lines.Add, readLog: _ => NpuLog, logLength: _ => size)
        { PollInterval = TimeSpan.FromMilliseconds(5) };
        await sup.EnsureReadyAsync(new FakeServer { UpAfterChecks = n => n >= 2 }, new MurmurSettings());
        sup.NeedsCheck();
        Assert.DoesNotContain(lines, l => l.Contains("MB"));
        size = GenieXSupervisor.BigLogBytes + 1;
        sup.NeedsCheck();
        sup.NeedsCheck();
        Assert.Single(lines, l => l.StartsWith("GenieX's log is 20 MB"));
    }

    [Fact]
    public async Task A_geniex_started_outside_murmur_has_no_log_to_measure()
    {
        bool asked = false;
        var sup = new GenieXSupervisor(new FakeLauncher("geniex.exe"), logLength: _ => { asked = true; return long.MaxValue; });
        await sup.EnsureReadyAsync(new FakeServer(), new MurmurSettings());
        sup.NeedsCheck();
        Assert.False(asked);
    }
}

public sealed class CannotStartTests
{
    private sealed class CountingPipeline : IDictationPipeline
    {
        public int Starts;
        public Task StartAsync(IProgress<double> level, CancellationToken ct) { Starts++; return Task.CompletedTask; }
        public Task<DictationResult> FinishAsync(CancellationToken ct) => Task.FromResult(new DictationResult("hi"));
        public Task CancelAsync() => Task.CompletedTask;
    }

    [Fact]
    public async Task A_known_problem_is_shown_before_recording()
    {
        var p = new CountingPipeline();
        var overlay = new OverlayController(new ManualTime());
        bool reset = false;
        var c = new DictationCoordinator(p, overlay, () => reset = true, () => SpeechMessages.NotRunning);
        await c.HandleAsync(Hotkeys.HotkeyAction.Start);
        Assert.Equal(0, p.Starts);
        Assert.False(c.IsBusy);
        Assert.True(reset);
        Assert.Equal(OverlayState.Error, overlay.Current.State);
        Assert.Equal(SpeechMessages.NotRunning, overlay.Current.Text);
    }

    [Fact]
    public async Task No_problem_records_as_usual()
    {
        var p = new CountingPipeline();
        var c = new DictationCoordinator(p, new OverlayController(new ManualTime()), () => { }, () => null);
        await c.HandleAsync(Hotkeys.HotkeyAction.Start);
        Assert.Equal(1, p.Starts);
        Assert.True(c.IsBusy);
    }

    [Fact]
    public async Task Timeout_asks_the_app_to_check_the_model_again()
    {
        bool asked = false;
        var s = new FakeServer { Throw = new GenieXException(GenieXError.Timeout, "GenieX didn't answer within 20 seconds") };
        var p = new GenieXDictationPipeline(new FakeRecorder(AudioTests.Sine(220, 1, amp: 0.2f)), () => s, new FakeInserter(), () => true,
            timedOut: () => asked = true);
        await Assert.ThrowsAsync<DictationException>(() => p.FinishAsync(default));
        Assert.True(asked);
    }
}

public sealed class GenieXCommandTests
{
    [Fact]
    public void Paths_with_spaces_are_quoted_and_output_goes_to_the_log()
    {
        var line = GenieXCommand.Line(@"C:\Users\User\AppData\Local\GenieX CLI\geniex.exe", GenieXLaunch.Arguments,
            @"C:\Users\User\AppData\Local\Murmur\logs\geniex.log");
        Assert.Equal("\"C:\\Users\\User\\AppData\\Local\\GenieX CLI\\geniex.exe\" serve --think=false --keepalive 86400 " +
            "> \"C:\\Users\\User\\AppData\\Local\\Murmur\\logs\\geniex.log\" 2>&1", line);
    }

    [Theory]
    [InlineData("C:\\a\"b\\geniex.exe")]
    [InlineData("C:\\%TEMP%\\geniex.exe")]
    public void Paths_cmd_would_misread_are_refused(string exe) =>
        Assert.Throws<ArgumentException>(() => GenieXCommand.Line(exe, ["serve"], @"C:\log.txt"));

    [Fact]
    public void Arguments_cmd_would_misread_are_refused() =>
        Assert.Throws<ArgumentException>(() => GenieXCommand.Line(@"C:\geniex.exe", ["serve", "a&b"], @"C:\log.txt"));
}
