using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Murmur.Core.Hotkeys;
using Murmur.Core.Settings;
using Murmur.Core.Text;
using Murmur.Core.Transcription;
using CoreModifiers = Murmur.Core.Hotkeys.Modifiers;

namespace Murmur.App;

/// <summary>
/// Settings: hotkey and mode, microphone, start at login and GenieX on the General tab;
/// style, cleanup, formatting, vocabulary and correction rules on the Text tab.
/// Works on a copy; <see cref="Saved"/> hands back the new settings.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly MurmurSettings _draft;
    private readonly string _settingsPath;
    private readonly Action<bool> _suspendHotkey;
    private Hotkey _hotkey;
    private bool _capturing;

    /// <summary>One row of the microphone list. Id null is the Windows default.</summary>
    public sealed record MicChoice(string? Id, string Name);

    /// <param name="suspendHotkey">Called with true while a new hotkey is being typed, so it does not start a dictation.</param>
    /// <param name="microphones">Working microphones as (id, name).</param>
    public SettingsWindow(MurmurSettings current, string settingsPath, Action<bool> suspendHotkey,
        IReadOnlyList<(string Id, string Name)> microphones, SpeechState speech)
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
        FormattingBox.IsChecked = _draft.FormattingEnabled;
        foreach (ComboBoxItem item in ListStyleBox.Items)
            if ((string)item.Tag == _draft.ListStyle.ToString()) ListStyleBox.SelectedItem = item;
        VocabularyBox.Text = string.Join(Environment.NewLine, _draft.Vocabulary);
        CorrectionsBox.Text = CorrectionRules.Format(_draft.Corrections);
        StartAtLoginBox.IsChecked = _draft.StartAtLogin;
        LaunchGenieXBox.IsChecked = _draft.LaunchGenieX;
        ModelBox.Text = _draft.Model;
        ServerBox.Text = _draft.ServerUrl;
        GeniexBox.Text = _draft.GeniexPath ?? "";
        ShowSpeech(speech);

        var mics = new List<MicChoice> { new(null, "Windows default microphone") };
        foreach (var (id, name) in microphones) mics.Add(new MicChoice(id, name));
        if (_draft.MicrophoneId is not null && !mics.Exists(m => m.Id == _draft.MicrophoneId))
            mics.Add(new MicChoice(_draft.MicrophoneId, "Chosen microphone (not connected)"));
        MicBox.ItemsSource = mics;
        MicBox.SelectedItem = mics.Find(m => m.Id == _draft.MicrophoneId) ?? mics[0];
        Closed += (_, _) => StopCapture();
    }

    public event Action<MurmurSettings>? Saved;

    /// <summary>Shows where GenieX stands, under the GenieX fields.</summary>
    public void ShowSpeech(SpeechState speech) =>
        SpeechStatusText.Text = "GenieX: " + (speech.IsReady && speech.Compute != ComputeKind.Cpu ? "ready" : speech.Message)
            + (speech.NpuText is null ? "" : $"\nRuns on: {speech.NpuText}");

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
            Tabs.SelectedIndex = 0;
            ShowError("The GenieX address must be on this computer, for example http://127.0.0.1:18181.");
            return;
        }
        if (string.IsNullOrWhiteSpace(ModelBox.Text))
        {
            Tabs.SelectedIndex = 0;
            ShowError("Enter a model name.");
            return;
        }

        var ruleErrors = new List<string>();
        var corrections = CorrectionRules.Parse(CorrectionsBox.Text, ruleErrors);
        if (ruleErrors.Count > 0)
        {
            Tabs.SelectedIndex = 1;
            ShowError(string.Join("\n", ruleErrors));
            CorrectionsBox.Focus();
            return;
        }

        _draft.Hotkey = _hotkey.ToStorageString();
        _draft.HotkeyMode = ModeToggle.IsChecked == true ? HotkeyMode.Toggle : HotkeyMode.Hold;
        if (StyleBox.SelectedItem is ComboBoxItem { Tag: string tag } && Enum.TryParse<DictationStyle>(tag, out var style))
            _draft.Style = style;
        _draft.CleanupEnabled = CleanupBox.IsChecked == true;
        _draft.FormattingEnabled = FormattingBox.IsChecked == true;
        if (ListStyleBox.SelectedItem is ComboBoxItem { Tag: string listTag } && Enum.TryParse<ListStyle>(listTag, out var listStyle))
            _draft.ListStyle = listStyle;
        _draft.Vocabulary = CorrectionRules.ParseVocabulary(VocabularyBox.Text);
        _draft.Corrections = corrections;
        _draft.StartAtLogin = StartAtLoginBox.IsChecked == true;
        _draft.StartAtLoginAsked = true;
        _draft.LaunchGenieX = LaunchGenieXBox.IsChecked == true;
        _draft.Model = ModelBox.Text.Trim();
        _draft.ServerUrl = ServerBox.Text.Trim().TrimEnd('/');
        var geniex = GeniexBox.Text.Trim().Trim('"');
        if (geniex.Length > 0 && !geniex.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            Tabs.SelectedIndex = 0;
            ShowError("The geniex.exe location must be the full path to geniex.exe, or empty.");
            return;
        }
        _draft.GeniexPath = geniex.Length == 0 ? null : geniex;
        _draft.MicrophoneId = (MicBox.SelectedItem as MicChoice)?.Id;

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
