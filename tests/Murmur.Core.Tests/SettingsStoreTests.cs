using Murmur.Core.Hotkeys;
using Murmur.Core.Settings;

namespace Murmur.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "murmur-settings-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Missing_file_is_first_run_with_defaults()
    {
        var r = new SettingsStore(FilePath).Load();
        Assert.True(r.IsFirstRun);
        Assert.Empty(r.Repairs);
        Assert.Equal("Alt+Oem3", r.Settings.Hotkey);
        Assert.Equal(HotkeyMode.Hold, r.Settings.HotkeyMode);
        Assert.True(r.Settings.StartAtLogin);
        Assert.False(r.Settings.StartAtLoginAsked);
        Assert.True(r.Settings.CleanupEnabled);
        Assert.True(r.Settings.FormattingEnabled);
        Assert.Equal(ListStyle.Numbered, r.Settings.ListStyle);
        Assert.Equal(MurmurSettings.DefaultModel, r.Settings.Model);
        Assert.Equal("http://127.0.0.1:18181", r.Settings.ServerUrl);
    }

    [Fact]
    public void Save_then_load_round_trips()
    {
        var store = new SettingsStore(FilePath);
        var s = new MurmurSettings
        {
            Hotkey = "Ctrl+Shift+F9",
            HotkeyMode = HotkeyMode.Toggle,
            Style = DictationStyle.Message,
            CleanupEnabled = false,
            StartAtLogin = false,
            StartAtLoginAsked = true,
            Vocabulary = ["GenieX", "Murmur"],
            Corrections = [new CorrectionRule("jenny x", "GenieX")],
        };
        store.Save(s);
        var r = store.Load();
        Assert.False(r.IsFirstRun);
        Assert.Empty(r.Repairs);
        Assert.Equal("Ctrl+Shift+F9", r.Settings.Hotkey);
        Assert.Equal(HotkeyMode.Toggle, r.Settings.HotkeyMode);
        Assert.Equal(DictationStyle.Message, r.Settings.Style);
        Assert.False(r.Settings.CleanupEnabled);
        Assert.True(r.Settings.StartAtLoginAsked);
        Assert.Equal(["GenieX", "Murmur"], r.Settings.Vocabulary);
        Assert.Equal(new CorrectionRule("jenny x", "GenieX"), Assert.Single(r.Settings.Corrections));
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void Enums_are_saved_as_words()
    {
        new SettingsStore(FilePath).Save(new MurmurSettings { HotkeyMode = HotkeyMode.Toggle });
        Assert.Contains("\"Toggle\"", File.ReadAllText(FilePath));
    }

    [Fact]
    public void Broken_file_is_kept_aside_and_defaults_used()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{ this is not json");
        var r = new SettingsStore(FilePath, new ManualTime()).Load();
        Assert.Equal("Alt+Oem3", r.Settings.Hotkey);
        Assert.Contains("defaults used", Assert.Single(r.Repairs));
        Assert.True(File.Exists(Path.Combine(_dir, "settings.broken-20261218-090000.json")));
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Older_file_missing_fields_gets_defaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, """{ "hotkey": "Alt+Oem3", "hotkeyMode": "Toggle" }""");
        var r = new SettingsStore(FilePath).Load();
        Assert.Empty(r.Repairs);
        Assert.Equal(HotkeyMode.Toggle, r.Settings.HotkeyMode);
        Assert.True(r.Settings.LaunchGenieX);
        Assert.Empty(r.Settings.Vocabulary);
    }

    [Fact]
    public void Bad_hotkey_is_reset_with_a_reason()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, """{ "hotkey": "A" }""");
        var r = new SettingsStore(FilePath).Load();
        Assert.Equal("Alt+Oem3", r.Settings.Hotkey);
        Assert.Contains("can't be used", Assert.Single(r.Repairs));
    }

    [Theory]
    [InlineData("http://192.168.1.20:18181")]
    [InlineData("https://example.com")]
    [InlineData("http://user:pw@127.0.0.1:18181")]
    [InlineData("ftp://127.0.0.1")]
    [InlineData("not a url")]
    public void Non_loopback_server_is_refused(string url)
    {
        var s = new MurmurSettings { ServerUrl = url };
        var repairs = SettingsStore.Repair(s);
        Assert.Equal(MurmurSettings.DefaultServerUrl, s.ServerUrl);
        Assert.Contains(repairs, r => r.Contains("not on this computer"));
    }

    [Theory]
    [InlineData("http://127.0.0.1:18181/")]
    [InlineData("http://localhost:18181")]
    [InlineData("http://[::1]:18181")]
    public void Loopback_server_is_kept(string url)
    {
        Assert.True(SettingsStore.IsLoopbackUrl(url));
        var s = new MurmurSettings { ServerUrl = url };
        Assert.Empty(SettingsStore.Repair(s));
        Assert.False(s.ServerUrl.EndsWith('/'));
    }

    [Fact]
    public void Vocabulary_is_trimmed_and_deduplicated()
    {
        var s = new MurmurSettings { Vocabulary = [" GenieX ", "geniex", "", "Murmur"] };
        SettingsStore.Repair(s);
        Assert.Equal(["GenieX", "Murmur"], s.Vocabulary);
    }

    [Fact]
    public void Clone_is_independent()
    {
        var a = new MurmurSettings { Vocabulary = ["x"] };
        var b = a.Clone();
        b.Vocabulary.Add("y");
        b.Hotkey = "F9";
        Assert.Equal(["x"], a.Vocabulary);
        Assert.Equal("Alt+Oem3", a.Hotkey);
    }

    [Fact]
    public void GetHotkey_falls_back_to_default()
    {
        Assert.Equal(Hotkey.Default, new MurmurSettings { Hotkey = "garbage" }.GetHotkey());
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData("  ", null, false)]
    [InlineData("\"C:\\GenieX\\geniex.exe\"", "C:\\GenieX\\geniex.exe", false)]
    [InlineData("C:\\GenieX", null, true)]
    public void Geniex_path_is_tidied_or_dropped(string? given, string? expected, bool repaired)
    {
        var s = new MurmurSettings { GeniexPath = given };
        var repairs = SettingsStore.Repair(s);
        Assert.Equal(expected, s.GeniexPath);
        Assert.Equal(repaired, repairs.Count > 0);
    }

    [Fact]
    public void Older_file_without_formatting_gets_it_on_and_rules_are_trimmed()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, """{ "CleanupEnabled": false, "Corrections": [ { "From": " murmer ", "To": " Murmur " }, { "From": "um", "To": null } ] }""");
        var r = new SettingsStore(FilePath).Load();
        Assert.True(r.Settings.FormattingEnabled);
        Assert.False(r.Settings.CleanupEnabled);
        Assert.Equal([new CorrectionRule("murmer", "Murmur"), new CorrectionRule("um", "")], r.Settings.Corrections);
    }

    [Fact]
    public void Clone_copies_the_text_settings()
    {
        var s = new MurmurSettings { FormattingEnabled = false, ListStyle = ListStyle.Bulleted, Vocabulary = ["GenieX"], Corrections = [new("a", "b")] };
        var c = s.Clone();
        Assert.False(c.FormattingEnabled);
        Assert.Equal(ListStyle.Bulleted, c.ListStyle);
        c.Vocabulary.Add("x");
        Assert.Single(s.Vocabulary);
        Assert.Equal(s.Corrections, c.Corrections);
    }
}
