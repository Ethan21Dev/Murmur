using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Murmur.App.Audio;
using Murmur.App.Insert;
using Murmur.App.Native;
using Murmur.Core.Dictation;
using Murmur.Core.Hotkeys;
using Murmur.Core.Overlay;
using Murmur.Core.Settings;
using Murmur.Core.Transcription;

namespace Murmur.App;

/// <summary>
/// Wires the app together: one instance, settings, hotkey hook, overlay,
/// tray, and the dictation pipeline (microphone, GenieX, paste). GenieX is
/// started and the model warmed up in the background at launch.
/// </summary>
public partial class App : Application
{
    private SingleInstance? _instance;
    private SettingsStore _store = null!;
    private MurmurSettings _settings = null!;
    private HotkeyEngine _engine = null!;
    private OverlayController _overlay = null!;
    private DictationCoordinator _dictation = null!;
    private KeyboardHook? _hook;
    private TrayIcon? _tray;
    private SettingsWindow? _settingsWindow;
    private GenieXSupervisor _supervisor = null!;
    private GenieXClient _client = null!;
    private readonly CancellationTokenSource _quit = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool background = e.Args.Any(a => string.Equals(a, "--background", StringComparison.OrdinalIgnoreCase))
            || StartupRegistration.StartedAtSignIn();

        _instance = SingleInstance.TryClaim();
        if (_instance is null)
        {
            // Another Murmur is running; it has been asked to open its settings.
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUnhandledException;
        Log.Write($"Murmur {typeof(App).Assembly.GetName().Version} starting{(background ? " (background)" : "")}" +
            (StartupRegistration.IsPackaged ? ", installed from the MSIX" : ", run from source"));

        _store = new SettingsStore(SettingsStore.DefaultPath());
        var loaded = _store.Load();
        _settings = loaded.Settings;
        foreach (var r in loaded.Repairs) Log.Write("Settings: " + r);
        if (loaded.Repairs.Count > 0) TrySave();

        _engine = new HotkeyEngine(_settings.GetHotkey(), _settings.HotkeyMode);
        _overlay = new OverlayController();
        _ = new OverlayWindow(_overlay); // shows itself when the overlay has something to say
        _supervisor = new GenieXSupervisor(new GenieXLauncher(), log: Log.Write);
        _supervisor.StateChanged += state => Dispatcher.BeginInvoke(() => OnSpeechState(state));
        _client = NewClient();
        var pipeline = new GenieXDictationPipeline(
            new MicrophoneRecorder(() => _settings.MicrophoneId),
            () => _client,
            new ClipboardInserter(),
            () => _supervisor.State.IsReady,
            Log.Write,
            serverMissing: () =>
            {
                if (!_settings.LaunchGenieX) return false;
                Dispatcher.BeginInvoke(EnsureSpeech);
                return true;
            },
            settings: () => _settings,
            serverFailed: ex =>
            {
                if (!_settings.LaunchGenieX || !_supervisor.CanFallBack) return false;
                Dispatcher.BeginInvoke(() =>
                {
                    if (_supervisor.FallBack($"a take failed ({ex.Kind}: {ex.Detail ?? ex.Message})")) EnsureSpeech();
                });
                return true;
            },
            timedOut: () => Dispatcher.BeginInvoke(EnsureSpeech));
        pipeline.LogText = Environment.GetEnvironmentVariable("MURMUR_LOG_TEXT") == "1";
        if (pipeline.LogText) Log.Write("MURMUR_LOG_TEXT=1: the log will include what you dictate");
        _dictation = new DictationCoordinator(pipeline, _overlay, _engine.NotifyRecordingEnded, CannotDictate);
        var warmSettings = _settings.Clone();
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try { GenieXDictationPipeline.WarmUpText(warmSettings); }
            catch (Exception ex) { Log.Write("Text warm-up failed: " + ex.Message); }
        });

        _hook = new KeyboardHook(_engine);
        _hook.ActionRaised += a => Dispatcher.BeginInvoke(() => Run(a));
        try
        {
            _hook.Install();
        }
        catch (Exception ex)
        {
            Log.Write("Hook install failed: " + ex);
            MessageBox.Show("Murmur could not watch the keyboard for its hotkey, so it will close.\n\n" + ex.Message,
                "Murmur", MessageBoxButton.OK, MessageBoxImage.Error);
            Quit();
            return;
        }

        _tray = new TrayIcon();
        _tray.PauseChanged += SetPaused;
        _tray.PowerChanged += SetPower;
        _tray.SettingsRequested += ShowSettings;
        _tray.RestartGenieXRequested += RestartGenieX;
        _tray.OpenLogsRequested += OpenLogs;
        _tray.QuitRequested += Quit;
        UpdateTray();

        _instance.ListenForShowRequests(() => Dispatcher.BeginInvoke(ShowSettings));

        if (!_settings.StartAtLoginAsked) AskStartAtLogin();
        else ApplyStartAtLogin();

        if (_settings.DictationOn) EnsureSpeech();
        else _supervisor.TurnOff();
        // Notices when GenieX closes, or when GenieX that wasn't running or wasn't found is there now.
        _watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _watch.Tick += (_, _) => { if (_supervisor.NeedsCheck()) EnsureSpeech(); };
        _watch.Start();

        if (!background)
            _tray.ShowNotice("Murmur is running", $"Hold {_engine.Hotkey.ToDisplayString()} to dictate. Murmur lives in the notification area.");
        if (loaded.Repairs.Count > 0)
            _tray.ShowNotice("Murmur fixed its settings", loaded.Repairs[0]);
    }

    private void Run(HotkeyAction action)
    {
        _ = RunAsync(action);

        async System.Threading.Tasks.Task RunAsync(HotkeyAction a)
        {
            try { await _dictation.HandleAsync(a); }
            catch (Exception ex) { Log.Write($"Dictation {a} failed: {ex}"); _overlay.ShowError("Something went wrong; see the log"); }
        }
    }

    // Paused from the tray, or while a new hotkey is being typed in Settings.
    private bool _trayPaused, _capturingHotkey;

    private void SetPaused(bool paused)
    {
        _trayPaused = paused;
        ApplyPause();
        Log.Write(paused ? "Paused" : "Resumed");
    }

    private void ApplyPause()
    {
        foreach (var a in _engine.SetPaused(_trayPaused || _capturingHotkey)) Run(a);
        UpdateTray();
    }

    private void UpdateTray() => _tray?.Update(_engine.Hotkey.ToDisplayString(), _trayPaused, _supervisor.State, _settings.DictationOn);

    private GenieXClient NewClient() => new(_settings.ServerUrl, _settings.Model);

    private DispatcherTimer? _watch;

    /// <summary>
    /// Asked when the hotkey is pressed: when GenieX has a problem, say so before the
    /// user speaks, and check GenieX again in case it has been started since.
    /// </summary>
    private string? CannotDictate()
    {
        var state = _supervisor.State;
        if (state.Status == SpeechStatus.Off) return state.Message;
        if (!state.IsProblem) return null;
        EnsureSpeech();
        return state.Message;
    }

    /// <summary>The tray's on/off switch. Off stops the GenieX Murmur started, so the NPU and memory are free.</summary>
    private void SetPower(bool on)
    {
        if (on == _settings.DictationOn && on != _supervisor.IsOff) return;
        _settings.DictationOn = on;
        TrySave();
        Log.Write(on ? "Dictation turned on from the tray" : "Dictation turned off from the tray");
        if (on) _ = _supervisor.TurnOnAsync(_client, _settings.Clone(), _quit.Token);
        else
        {
            foreach (var a in _engine.SetPaused(true)) Run(a); // ends a take in progress
            ApplyPause();
            _supervisor.TurnOff();
        }
        UpdateTray();
    }

    private void RestartGenieX()
    {
        Log.Write("Restart GenieX chosen from the tray");
        _ = _supervisor.RestartAsync(_client, _settings.Clone(), _quit.Token);
    }

    private void OpenLogs()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Log.Folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { ArgumentList = { Log.Folder } })?.Dispose();
        }
        catch (Exception ex) { Log.Write("Opening the logs folder failed: " + ex.Message); }
    }

    /// <summary>Starts GenieX if needed and loads the model, in the background.</summary>
    private void EnsureSpeech() => _ = _supervisor.EnsureReadyAsync(_client, _settings.Clone(), _quit.Token);

    private SpeechState? _lastLogged;
    private string? _lastProblem;
    private ComputeKind _lastCompute = ComputeKind.Unknown;

    private void OnSpeechState(SpeechState state)
    {
        // The 30-second recheck of a GenieX that isn't running goes Checking > NotRunning each time;
        // log and notify only when something changed.
        bool recheck = state.Status == SpeechStatus.Checking && _lastProblem is not null;
        if (!recheck && state != _lastLogged)
            Log.Write($"Speech engine: {state.Status}: {state.Message}" + (state.NpuText is null ? "" : $" (compute: {state.NpuText})"));
        if (!recheck) _lastLogged = state;
        UpdateTray();
        _settingsWindow?.ShowSpeech(state);
        if (state.IsProblem && state.Message != _lastProblem) _tray?.ShowNotice("Murmur can't dictate yet", state.Message);
        if (state.IsReady && state.Compute == ComputeKind.Cpu && _lastCompute != ComputeKind.Cpu)
            _tray?.ShowNotice("Murmur is on the CPU", state.Message);
        if (state.IsProblem) _lastProblem = state.Message;
        else if (!recheck) _lastProblem = null;
        if (state.IsReady) _lastCompute = state.Compute;
    }

    private void ShowSettings()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }
        // Typing a new hotkey must not start a dictation.
        _settingsWindow = new SettingsWindow(_settings, _store.Path, capturing => { _capturingHotkey = capturing; ApplyPause(); },
            MicrophoneRecorder.ListMicrophones(), _supervisor.State);
        _settingsWindow.Saved += OnSettingsSaved;
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            _capturingHotkey = false;
            ApplyPause();
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void OnSettingsSaved(MurmurSettings updated)
    {
        bool speechChanged = updated.ServerUrl != _settings.ServerUrl || updated.Model != _settings.Model
            || updated.LaunchGenieX != _settings.LaunchGenieX || updated.GeniexPath != _settings.GeniexPath;
        // The tray switch may have changed while Settings was open; the switch wins.
        updated.DictationOn = _settings.DictationOn;
        _settings = updated;
        TrySave();
        foreach (var a in _engine.Configure(_settings.GetHotkey(), _settings.HotkeyMode)) Run(a);
        ApplyStartAtLogin();
        UpdateTray();
        Log.Write($"Settings saved: hotkey {_engine.Hotkey.ToStorageString()}, mode {_engine.Mode}, start at login {_settings.StartAtLogin}, " +
            $"microphone {(_settings.MicrophoneId is null ? "default" : "chosen")}, model {_settings.Model}, style {_settings.Style}, " +
            $"cleanup {_settings.CleanupEnabled}, formatting {_settings.FormattingEnabled}, {_settings.Vocabulary.Count} vocabulary words, {_settings.Corrections.Count} correction rules");
        if (speechChanged || !_supervisor.State.IsReady)
        {
            // A take in flight keeps the old client; it is small and is collected later.
            _client = NewClient();
            EnsureSpeech();
        }
    }

    private void AskStartAtLogin()
    {
        var answer = MessageBox.Show(
            "Start Murmur when you sign in to Windows?\n\nThis keeps the speech model ready, so your first dictation is fast. You can change this in Settings.",
            "Murmur", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
        _settings.StartAtLogin = answer == MessageBoxResult.Yes;
        _settings.StartAtLoginAsked = true;
        TrySave();
        ApplyStartAtLogin();
    }

    private async void ApplyStartAtLogin()
    {
        try
        {
            if (await StartupRegistration.SetAsync(_settings.StartAtLogin) is { } problem)
            {
                Log.Write("Start at login: " + problem);
                _tray?.ShowNotice("Murmur can't start at sign-in", problem);
            }
        }
        catch (Exception ex) { Log.Write("Start-at-login update failed: " + ex.Message); }
    }

    private void TrySave()
    {
        try { _store.Save(_settings); }
        catch (Exception ex)
        {
            Log.Write("Saving settings failed: " + ex.Message);
            _overlay?.ShowError("Couldn't save settings; see the log");
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Write("Unhandled: " + e.Exception);
        _overlay?.ShowError("Murmur hit a problem; details are in the log");
        e.Handled = true;
    }

    private void Quit()
    {
        Log.Write("Quitting");
        _quit.Cancel();
        _watch?.Stop();
        // Free the NPU: GenieX would otherwise keep the model loaded for up to a day.
        _supervisor?.StopOwnServer("Murmur is quitting");
        _hook?.Dispose();
        _tray?.Dispose();
        _instance?.Dispose();
        _instance = null;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _hook?.Dispose();
        _tray?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
