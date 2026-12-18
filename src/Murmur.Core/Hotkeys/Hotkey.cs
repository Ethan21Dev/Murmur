using System.Globalization;

namespace Murmur.Core.Hotkeys;

/// <summary>
/// A key chord such as Alt + `. Stored in settings as text like "Alt+Oem3".
/// </summary>
public sealed record Hotkey(Modifiers Modifiers, int Key)
{
    /// <summary>The default: hold Alt + the backtick/tilde key.</summary>
    public static Hotkey Default { get; } = new(Modifiers.Alt, VirtualKeys.Oem3);

    private static readonly (string Name, int Vk, string Display)[] Named =
    [
        ("Oem3", VirtualKeys.Oem3, "`"),
        ("Oem1", VirtualKeys.Oem1, ";"),
        ("Oem2", VirtualKeys.Oem2, "/"),
        ("Oem4", VirtualKeys.Oem4, "["),
        ("Oem5", VirtualKeys.Oem5, "\\"),
        ("Oem6", VirtualKeys.Oem6, "]"),
        ("Oem7", VirtualKeys.Oem7, "'"),
        ("OemPlus", VirtualKeys.OemPlus, "="),
        ("OemMinus", VirtualKeys.OemMinus, "-"),
        ("OemComma", VirtualKeys.OemComma, ","),
        ("OemPeriod", VirtualKeys.OemPeriod, "."),
        ("Space", VirtualKeys.Space, "Space"),
        ("Pause", VirtualKeys.Pause, "Pause"),
        ("CapsLock", VirtualKeys.Capital, "Caps Lock"),
    ];

    /// <summary>
    /// Whether Murmur accepts this chord. It needs a main key that is not a
    /// modifier, and a modifier unless the key is F1-F24 or Pause, so that
    /// a plain letter or symbol is never taken away from typing.
    /// Returns a reason when it is not valid.
    /// </summary>
    public string? Validate()
    {
        if (Key <= 0 || Key > 0xFE) return "Pick a key to go with the modifiers.";
        if (VirtualKeys.IsModifier(Key)) return "Ctrl, Alt, Shift and Win can only be modifiers. Add another key.";
        if (Key is VirtualKeys.Escape or VirtualKeys.Return or VirtualKeys.Tab or VirtualKeys.Back)
            return "Esc, Enter, Tab and Backspace can't be the hotkey.";
        bool standalone = VirtualKeys.IsFunctionKey(Key) || Key == VirtualKeys.Pause;
        if (Modifiers == Modifiers.None && !standalone)
            return "Add Ctrl, Alt or Win, so the key still types normally.";
        if (Modifiers == Modifiers.Shift && !standalone)
            return "Shift alone would take a character away from typing. Add Ctrl, Alt or Win.";
        return null;
    }

    public bool IsValid => Validate() is null;

    /// <summary>Settings text, for example "Alt+Oem3" or "Ctrl+Shift+F9".</summary>
    public string ToStorageString() => string.Join('+', ModifierNames().Append(KeyName(Key)));

    /// <summary>Text for people, for example "Alt + `".</summary>
    public string ToDisplayString() => string.Join(" + ", ModifierNames().Append(KeyDisplay(Key)));

    public override string ToString() => ToDisplayString();

    private IEnumerable<string> ModifierNames()
    {
        if (Modifiers.HasFlag(Modifiers.Ctrl)) yield return "Ctrl";
        if (Modifiers.HasFlag(Modifiers.Alt)) yield return "Alt";
        if (Modifiers.HasFlag(Modifiers.Shift)) yield return "Shift";
        if (Modifiers.HasFlag(Modifiers.Win)) yield return "Win";
    }

    private static string KeyName(int vk)
    {
        foreach (var n in Named) if (n.Vk == vk) return n.Name;
        if (vk is >= 'A' and <= 'Z' or >= '0' and <= '9') return ((char)vk).ToString();
        if (VirtualKeys.IsFunctionKey(vk)) return "F" + (vk - VirtualKeys.F1 + 1).ToString(CultureInfo.InvariantCulture);
        return "VK" + vk.ToString("X2", CultureInfo.InvariantCulture);
    }

    private static string KeyDisplay(int vk)
    {
        foreach (var n in Named) if (n.Vk == vk) return n.Display;
        return KeyName(vk);
    }

    /// <summary>Parses settings text. Accepts "Alt+Oem3", "alt + `", "Ctrl+Shift+F9", "Win+VKE2".</summary>
    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = Default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        // "Alt + +" would split into an empty last part; treat "+" keys as unsupported.
        if (parts.Any(p => p.Length == 0)) return false;

        var mods = Modifiers.None;
        int? key = null;
        foreach (var raw in parts)
        {
            var p = raw.ToLowerInvariant();
            Modifiers m = p switch
            {
                "ctrl" or "control" => Modifiers.Ctrl,
                "alt" => Modifiers.Alt,
                "shift" => Modifiers.Shift,
                "win" or "windows" => Modifiers.Win,
                _ => Modifiers.None,
            };
            if (m != Modifiers.None)
            {
                if (mods.HasFlag(m)) return false;
                mods |= m;
                continue;
            }
            if (key is not null) return false; // two main keys
            var vk = ParseKey(raw);
            if (vk is null) return false;
            key = vk;
        }
        if (key is null) return false;
        hotkey = new Hotkey(mods, key.Value);
        return true;
    }

    private static int? ParseKey(string raw)
    {
        foreach (var n in Named)
        {
            if (string.Equals(n.Name, raw, StringComparison.OrdinalIgnoreCase)) return n.Vk;
            if (n.Display.Length == 1 && raw == n.Display) return n.Vk;
        }
        if (raw == "~") return VirtualKeys.Oem3;
        if (raw.Length == 1)
        {
            char c = char.ToUpperInvariant(raw[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') return c;
        }
        if (raw.Length is 2 or 3 && (raw[0] == 'F' || raw[0] == 'f')
            && int.TryParse(raw.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var f) && f is >= 1 and <= 24)
            return VirtualKeys.F1 + f - 1;
        if (raw.Length == 4 && raw.StartsWith("VK", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(raw.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var vk) && vk is > 0 and < 0xFF)
            return vk;
        return null;
    }
}
