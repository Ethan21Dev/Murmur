using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Murmur.Core.Hotkeys;
using Murmur.Core.Settings;
using CoreModifiers = Murmur.Core.Hotkeys.Modifiers;

namespace Murmur.App;

/// <summary>
/// Settings: hotkey and mode, style, cleanup, start at login, GenieX.
/// Works on a copy; <see cref="Saved"/> hands back the new settings.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly MurmurSettings _draft;
    private readonly string _settingsPath;
    private readonly Action<bool> _suspendHotkey;
    private Hotkey _hotkey;
    private bool _capturing;

    /// <param name="suspendHotkey">Called with true while a new hotkey is being typed, so it does not start a dictation.</param>
    public SettingsWindow(MurmurSettings current, string settingsPath, Action<bool> suspendHotkey)
    {
        InitializeComponent();
        _draft = current.Clone();
        _settingsPath = settingsPath;
        _suspendHotkey = suspendHotkey;
        _hotkey = _draft.GetHotkey();

        HotkeyBox.Text = _hotkey.ToDisplayString();
        ShowHint(null);
        ModeHold.IsChecked = _draft.HotkeyMode == HotkeyMode.Hold;
        ModeToggle.IsChecked = _draft.HotkeyMode == HotkeyMode.Toggle;
        foreach (ComboBoxItem item in StyleBox.Items)
            if ((string)item.Tag == _draft.Style.ToString()) StyleBox.SelectedItem = item;
        CleanupBox.IsChecked = _draft.CleanupEnabled;
        StartAtLoginBox.IsChecked = _draft.StartAtLogin;
        LaunchGenieXBox.IsChecked = _draft.LaunchGenieX;
        ModelBox.Text = _draft.Model;
        ServerBox.Text = _draft.ServerUrl;
        Closed += (_, _) => StopCapture();
    }

    public event Action<MurmurSettings>? Saved;

    private void ChangeHotkey_Click(object sender, RoutedEventArgs e)
    {
        _capturing = true;
        _suspendHotkey(true);
        HotkeyBox.Text = "Press the new keys...";
        ShowHint("Hold the modifiers, then press the key. Esc keeps the current hotkey.");
        HotkeyBox.Focus();
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_capturing) return;
        e.Handled = true;
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key,
        };

        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            StopCapture();
            HotkeyBox.Text = _hotkey.ToDisplayString();
            ShowHint(null);
            return;
        }

        var mods = CurrentModifiers();
        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (VirtualKeys.IsModifier(vk))
        {
            HotkeyBox.Text = new Hotkey(mods, 0).ToDisplayString().Replace("VK00", "...", StringComparison.Ordinal);
            return;
        }

        var candidate = new Hotkey(mods, vk);
        HotkeyBox.Text = candidate.ToDisplayString();
        var problem = candidate.Validate();
        if (problem is not null)
        {
            ShowHint(problem + " Try another, or press Esc.");
            return;
        }
        _hotkey = candidate;
        StopCapture();
        ShowHint(null);
    }

    private void HotkeyBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_capturing) return;
        StopCapture();
        HotkeyBox.Text = _hotkey.ToDisplayString();
        ShowHint(null);
    }

    private void StopCapture()
    {
        if (!_capturing) return;
        _capturing = false;
        _suspendHotkey(false);
    }

    private static CoreModifiers CurrentModifiers()
    {
        var m = CoreModifiers.None;
        var k = Keyboard.Modifiers;
        if (k.HasFlag(ModifierKeys.Control)) m |= CoreModifiers.Ctrl;
        if (k.HasFlag(ModifierKeys.Alt)) m |= CoreModifiers.Alt;
        if (k.HasFlag(ModifierKeys.Shift)) m |= CoreModifiers.Shift;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) m |= CoreModifiers.Win;
        return m;
    }

    private void ShowHint(string? text)
    {
        HotkeyHint.Text = text ?? (_hotkey == Hotkey.Default
            ? "Default: hold Alt and the key left of 1."
            : "Default is Alt + `.");
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        StopCapture();
        if (!SettingsStore.IsLoopbackUrl(ServerBox.Text.Trim()))
        {
            ShowError("The GenieX address must be on this computer, for example http://127.0.0.1:18181.");
            return;
        }
        if (string.IsNullOrWhiteSpace(ModelBox.Text))
        {
            ShowError("Enter a model name.");
            return;
        }

        _draft.Hotkey = _hotkey.ToStorageString();
        _draft.HotkeyMode = ModeToggle.IsChecked == true ? HotkeyMode.Toggle : HotkeyMode.Hold;
        if (StyleBox.SelectedItem is ComboBoxItem { Tag: string tag } && Enum.TryParse<DictationStyle>(tag, out var style))
            _draft.Style = style;
        _draft.CleanupEnabled = CleanupBox.IsChecked == true;
        _draft.StartAtLogin = StartAtLoginBox.IsChecked == true;
        _draft.StartAtLoginAsked = true;
        _draft.LaunchGenieX = LaunchGenieXBox.IsChecked == true;
        _draft.Model = ModelBox.Text.Trim();
        _draft.ServerUrl = ServerBox.Text.Trim().TrimEnd('/');

        Saved?.Invoke(_draft);
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void ShowError(string text)
    {
        ErrorText.Text = text;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.GetDirectoryName(_settingsPath);
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
    }
}
