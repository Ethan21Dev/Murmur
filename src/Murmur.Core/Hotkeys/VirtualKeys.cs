namespace Murmur.Core.Hotkeys;

/// <summary>Windows virtual-key codes Murmur cares about.</summary>
public static class VirtualKeys
{
    public const int Back = 0x08;
    public const int Tab = 0x09;
    public const int Return = 0x0D;
    public const int Shift = 0x10;
    public const int Control = 0x11;
    public const int Menu = 0x12; // Alt
    public const int Pause = 0x13;
    public const int Capital = 0x14;
    public const int Escape = 0x1B;
    public const int Space = 0x20;
    public const int LWin = 0x5B;
    public const int RWin = 0x5C;
    public const int F1 = 0x70;
    public const int F24 = 0x87;
    public const int LShift = 0xA0;
    public const int RShift = 0xA1;
    public const int LControl = 0xA2;
    public const int RControl = 0xA3;
    public const int LMenu = 0xA4;
    public const int RMenu = 0xA5;
    public const int Oem1 = 0xBA;      // ; :
    public const int OemPlus = 0xBB;
    public const int OemComma = 0xBC;
    public const int OemMinus = 0xBD;
    public const int OemPeriod = 0xBE;
    public const int Oem2 = 0xBF;      // / ?
    public const int Oem3 = 0xC0;      // ` ~ (US layout, left of 1)
    public const int Oem4 = 0xDB;      // [ {
    public const int Oem5 = 0xDC;      // \ |
    public const int Oem6 = 0xDD;      // ] }
    public const int Oem7 = 0xDE;      // ' "

    /// <summary>
    /// An unassigned virtual key. Tapping it while Alt or Win is held stops
    /// Windows from treating the later Alt/Win release as a lone press
    /// (which would open the app's menu bar or the Start menu).
    /// </summary>
    public const int MaskKey = 0xE8;

    /// <summary>The modifier a key code belongs to, or None.</summary>
    public static Modifiers ModifierOf(int vk) => vk switch
    {
        Control or LControl or RControl => Modifiers.Ctrl,
        Menu or LMenu or RMenu => Modifiers.Alt,
        Shift or LShift or RShift => Modifiers.Shift,
        LWin or RWin => Modifiers.Win,
        _ => Modifiers.None,
    };

    public static bool IsModifier(int vk) => ModifierOf(vk) != Modifiers.None;

    public static bool IsFunctionKey(int vk) => vk is >= F1 and <= F24;
}

[Flags]
public enum Modifiers
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
    Win = 8,
}
