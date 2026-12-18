using System.Text.Json.Serialization;
using Murmur.Core.Hotkeys;

namespace Murmur.Core.Settings;

public enum DictationStyle
{
    /// <summary>Plain text, as spoken, cleaned up.</summary>
    Plain,
    /// <summary>Chat-message tone: casual punctuation, no sign-off.</summary>
    Message,
}

public enum ListStyle
{
    /// <summary>"1. eggs", "2. milk".</summary>
    Numbered,
    /// <summary>"- eggs", "- milk".</summary>
    Bulleted,
}

/// <summary>
/// Everything the user can change, saved as JSON in %AppData%\Murmur\settings.json.
/// New fields must get a safe default so older files still load.
/// </summary>
public sealed class MurmurSettings
{
    public const int CurrentSchemaVersion = 1;
    public const string DefaultModel = "google/gemma-4-E2B-it-qat-q4_0-gguf";
    public const string DefaultServerUrl = "http://127.0.0.1:18181";

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>Chord as settings text, for example "Alt+Oem3" (Alt + `).</summary>
    public string Hotkey { get; set; } = Hotkeys.Hotkey.Default.ToStorageString();

    [JsonConverter(typeof(JsonStringEnumConverter<HotkeyMode>))]
    public HotkeyMode HotkeyMode { get; set; } = HotkeyMode.Hold;

    /// <summary>WASAPI device id; null means the Windows default microphone.</summary>
    public string? MicrophoneId { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<DictationStyle>))]
    public DictationStyle Style { get; set; } = DictationStyle.Plain;

    /// <summary>Leave out filler words and keep only what was meant after a self-correction (in the model request).</summary>
    public bool CleanupEnabled { get; set; } = true;

    /// <summary>Spoken lists become bullet or numbered lists; long dictation gets paragraphs (in the model request).</summary>
    public bool FormattingEnabled { get; set; } = true;

    /// <summary>How lists come out when formatting is on.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ListStyle>))]
    public ListStyle ListStyle { get; set; } = ListStyle.Numbered;

    /// <summary>Start Murmur when you sign in to Windows, so the model stays warm.</summary>
    public bool StartAtLogin { get; set; } = true;

    /// <summary>Set once the first-run "start at login?" question has been answered.</summary>
    public bool StartAtLoginAsked { get; set; }

    /// <summary>
    /// Dictation on or off, from the tray. Off stops the GenieX Murmur started, so the NPU and
    /// memory are free for other models; Murmur remembers it across restarts.
    /// </summary>
    public bool DictationOn { get; set; } = true;

    /// <summary>Start the GenieX server if it is not running.</summary>
    public bool LaunchGenieX { get; set; } = true;

    /// <summary>Full path to geniex.exe; null means find it in the usual places.</summary>
    public string? GeniexPath { get; set; }

    public string Model { get; set; } = DefaultModel;

    /// <summary>GenieX server. Must be a loopback address: nothing leaves the laptop.</summary>
    public string ServerUrl { get; set; } = DefaultServerUrl;

    /// <summary>Custom words and names: sent to the model, and odd spellings fixed after it.</summary>
    public List<string> Vocabulary { get; set; } = [];

    /// <summary>Whole-word replacements, applied after the model in list order.</summary>
    public List<CorrectionRule> Corrections { get; set; } = [];

    public Hotkey GetHotkey() =>
        Hotkeys.Hotkey.TryParse(Hotkey, out var h) && h.IsValid ? h : Hotkeys.Hotkey.Default;

    public MurmurSettings Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        Hotkey = Hotkey,
        HotkeyMode = HotkeyMode,
        MicrophoneId = MicrophoneId,
        Style = Style,
        CleanupEnabled = CleanupEnabled,
        FormattingEnabled = FormattingEnabled,
        ListStyle = ListStyle,
        StartAtLogin = StartAtLogin,
        StartAtLoginAsked = StartAtLoginAsked,
        DictationOn = DictationOn,
        LaunchGenieX = LaunchGenieX,
        GeniexPath = GeniexPath,
        Model = Model,
        ServerUrl = ServerUrl,
        Vocabulary = [.. Vocabulary],
        Corrections = [.. Corrections.Select(c => c with { })],
    };
}

/// <summary>Replace the whole words <paramref name="From"/> with <paramref name="To"/>; an empty To removes them.</summary>
public sealed record CorrectionRule(string From, string To);
