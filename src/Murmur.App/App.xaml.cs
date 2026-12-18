using System;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Murmur.App.Native;
using Murmur.Core.Dictation;
using Murmur.Core.Hotkeys;
using Murmur.Core.Overlay;
using Murmur.Core.Settings;

namespace Murmur.App;

/// <summary>
/// Wires the shell together: one instance, settings, hotkey hook, overlay,
/// tray. In M2 a dictation only drives the overlay (<see cref="ShellCheckPipeline"/>);
/// M3 swaps in recording, GenieX and text insertion.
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

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool background = e.Args.Any(a => string.Equals(a, "--background", StringComparison.OrdinalIgnoreCase));

        _instance = SingleInstance.TryClaim();
        if (_instance is null)
        {
            // Another Murmur is running; it has been asked to open its settings.
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUnhandledException;
        Log.Write($"Murmur {typeof(App).Assembly.GetName().Version} starting{(background ? " (background)" : "")}");

        _store = new SettingsStore(SettingsStore.DefaultPath());
        var loaded = _store.Load();
        _settings = loaded.Settings;
        foreach (var r in loaded.Repairs) Log.Write("Settings: " + r);
        if (loaded.Repairs.Count > 0) TrySave();

        _engine = new HotkeyEngine(_settings.GetHotkey(), _settings.HotkeyMode);
        _overlay = new OverlayController();
        _ = new OverlayWindow(_overlay); // shows itself when the overlay has something to say
        _dictation = new DictationCoordinator(new ShellCheckPipeline(), _overlay, _engine.NotifyRecordingEnded);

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
        _tray.SettingsRequested += ShowSettings;
        _tray.QuitRequested += Quit;
        UpdateTray();

        _instance.ListenForShowRequests(() => Dispatcher.BeginInvoke(ShowSettings));

        if (!_settings.StartAtLoginAsked) AskStartAtLogin();
        else ApplyStartAtLogin();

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

    private void UpdateTray() => _tray?.Update(_engine.Hotkey.ToDisplayString(), _trayPaused);

    private void ShowSettings()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }
        // Typing a new hotkey must not start a dictation.
        _settingsWindow = new SettingsWindow(_settings, _store.Path, capturing => { _capturingHotkey = capturing; ApplyPause(); });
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
        _settings = updated;
        TrySave();
        foreach (var a in _engine.Configure(_settings.GetHotkey(), _settings.HotkeyMode)) Run(a);
        ApplyStartAtLogin();
        UpdateTray();
        Log.Write($"Settings saved: hotkey {_engine.Hotkey.ToStorageString()}, mode {_engine.Mode}, start at login {_settings.StartAtLogin}");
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

    private void ApplyStartAtLogin()
    {
        try { StartupRegistration.Set(_settings.StartAtLogin); }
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
