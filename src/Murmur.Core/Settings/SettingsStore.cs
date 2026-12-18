using System.Text.Json;
using Murmur.Core.Hotkeys;

namespace Murmur.Core.Settings;

/// <summary>Result of loading settings, with anything that had to be repaired.</summary>
public sealed record SettingsLoadResult(MurmurSettings Settings, IReadOnlyList<string> Repairs, bool IsFirstRun);

/// <summary>
/// Loads and saves <see cref="MurmurSettings"/> as JSON. A missing file means
/// first run; a broken file is kept aside as settings.broken-*.json and
/// defaults are used; bad values are repaired one by one.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly TimeProvider _time;

    public SettingsStore(string path, TimeProvider? time = null)
    {
        Path = path;
        _time = time ?? TimeProvider.System;
    }

    public string Path { get; }

    /// <summary>%AppData%\Murmur\settings.json on Windows.</summary>
    public static string DefaultPath() => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Murmur", "settings.json");

    public SettingsLoadResult Load()
    {
        if (!File.Exists(Path)) return new(new MurmurSettings(), [], true);

        MurmurSettings? loaded;
        try
        {
            loaded = JsonSerializer.Deserialize<MurmurSettings>(File.ReadAllText(Path), Json);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException)
        {
            var aside = KeepAside();
            return new(new MurmurSettings(), [$"Settings file could not be read ({ex.Message}); defaults used, old file kept as {System.IO.Path.GetFileName(aside)}."], false);
        }

        if (loaded is null)
        {
            var aside = KeepAside();
            return new(new MurmurSettings(), [$"Settings file was empty; defaults used, old file kept as {System.IO.Path.GetFileName(aside)}."], false);
        }

        var repairs = Repair(loaded);
        return new(loaded, repairs, false);
    }

    /// <summary>Saves atomically: writes a temp file, then replaces the old one.</summary>
    public void Save(MurmurSettings settings)
    {
        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Json));
        File.Move(tmp, Path, overwrite: true);
    }

    /// <summary>Fixes values Murmur must not run with. Returns what it changed, in words.</summary>
    public static List<string> Repair(MurmurSettings s)
    {
        var repairs = new List<string>();

        if (!Hotkey.TryParse(s.Hotkey, out var hk) || hk.Validate() is { } why)
        {
            repairs.Add($"Hotkey \"{s.Hotkey}\" can't be used; reset to {Hotkey.Default.ToDisplayString()}.");
            s.Hotkey = Hotkey.Default.ToStorageString();
        }
        else
        {
            s.Hotkey = hk.ToStorageString();
        }

        if (!Enum.IsDefined(s.HotkeyMode)) { s.HotkeyMode = HotkeyMode.Hold; repairs.Add("Hotkey mode reset to hold."); }
        if (!Enum.IsDefined(s.Style)) { s.Style = DictationStyle.Plain; repairs.Add("Style reset to plain."); }
        if (!Enum.IsDefined(s.ListStyle)) { s.ListStyle = ListStyle.Numbered; repairs.Add("List style reset to numbered."); }

        if (string.IsNullOrWhiteSpace(s.Model))
        {
            s.Model = MurmurSettings.DefaultModel;
            repairs.Add("Model was empty; reset to the default.");
        }
        s.Model = s.Model.Trim();

        if (!IsLoopbackUrl(s.ServerUrl))
        {
            repairs.Add($"Server address \"{s.ServerUrl}\" is not on this computer; reset to {MurmurSettings.DefaultServerUrl}. Murmur only talks to GenieX on the laptop.");
            s.ServerUrl = MurmurSettings.DefaultServerUrl;
        }
        s.ServerUrl = s.ServerUrl.TrimEnd('/');

        if (string.IsNullOrWhiteSpace(s.GeniexPath)) s.GeniexPath = null;
        else
        {
            s.GeniexPath = s.GeniexPath.Trim().Trim('"');
            if (!s.GeniexPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                repairs.Add($"GenieX location \"{s.GeniexPath}\" is not an .exe file; Murmur will look for geniex.exe itself.");
                s.GeniexPath = null;
            }
        }

        s.Vocabulary ??= [];
        s.Corrections ??= [];
        s.Vocabulary = [.. s.Vocabulary.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];
        s.Corrections = [.. s.Corrections.Where(c => c is not null && !string.IsNullOrWhiteSpace(c.From))
            .Select(c => new CorrectionRule(c.From.Trim(), c.To?.Trim() ?? ""))];

        if (s.SchemaVersion > MurmurSettings.CurrentSchemaVersion)
            repairs.Add($"Settings were written by a newer Murmur (schema {s.SchemaVersion}); unknown fields are ignored.");
        s.SchemaVersion = MurmurSettings.CurrentSchemaVersion;
        return repairs;
    }

    /// <summary>True for http(s) URLs whose host is 127.0.0.1, ::1 or localhost.</summary>
    public static bool IsLoopbackUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
        if (!string.IsNullOrEmpty(u.UserInfo)) return false;
        if (u.IsLoopback && (u.Host == "localhost" || System.Net.IPAddress.TryParse(u.Host.Trim('[', ']'), out _)))
            return true;
        return false;
    }

    private string KeepAside()
    {
        var stamp = _time.GetLocalNow().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var aside = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path) ?? ".", $"settings.broken-{stamp}.json");
        try { File.Move(Path, aside, overwrite: true); } catch (IOException) { }
        return aside;
    }
}
