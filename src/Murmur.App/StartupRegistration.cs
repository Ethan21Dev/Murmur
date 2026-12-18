using System;
using Microsoft.Win32;

namespace Murmur.App;

/// <summary>
/// "Start Murmur when I sign in": a value under
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Run, for this user only.
/// The MSIX installer (M5) will switch this to a packaged startup task.
/// </summary>
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Murmur";

    public static string Command =>
        "\"" + (Environment.ProcessPath ?? "Murmur.exe") + "\" --background";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string s && s.Length > 0;
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
        else if (key.GetValue(ValueName) is not null) key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
