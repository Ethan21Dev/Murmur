using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.ApplicationModel;

namespace Murmur.App;

/// <summary>
/// "Start Murmur when I sign in". Run from the source folder, it is a value under
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Run, for this user only.
/// Installed from the MSIX (M5), it is the package's startup task "MurmurStartup",
/// which shows in Task Manager's Startup apps, and any old Run value from a
/// source build is removed so Murmur doesn't start twice.
/// </summary>
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Murmur";
    public const string TaskId = "MurmurStartup";

    public static string Command =>
        "\"" + (Environment.ProcessPath ?? "Murmur.exe") + "\" --background";

    /// <summary>True when Murmur runs from its installed MSIX package.</summary>
    public static bool IsPackaged { get; } = DetectPackage();

    /// <summary>
    /// Turns starting at sign-in on or off. Returns a message for the user when Windows
    /// won't let Murmur turn it on (they turned it off in Task Manager), otherwise null.
    /// </summary>
    public static async Task<string?> SetAsync(bool enabled)
    {
        if (!IsPackaged)
        {
            SetRunValue(enabled);
            return null;
        }
        RemoveRunValue();
        var task = await StartupTask.GetAsync(TaskId);
        Log.Write($"Startup task is {task.State}; turning it {(enabled ? "on" : "off")}");
        if (!enabled)
        {
            if (task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy) task.Disable();
            return null;
        }
        var state = task.State is StartupTaskState.Disabled ? await task.RequestEnableAsync() : task.State;
        return state switch
        {
            StartupTaskState.DisabledByUser =>
                "Windows has Murmur's start at sign-in turned off. Turn it on in Task Manager, under Startup apps.",
            StartupTaskState.DisabledByPolicy =>
                "A Windows policy on this computer keeps Murmur from starting at sign-in.",
            _ => null,
        };
    }

    /// <summary>True when the installed Murmur was started by its startup task at sign-in.</summary>
    public static bool StartedAtSignIn()
    {
        if (!IsPackaged) return false;
        try
        {
            return AppInstance.GetActivatedEventArgs()?.Kind == Windows.ApplicationModel.Activation.ActivationKind.StartupTask;
        }
        catch (Exception ex)
        {
            Log.Write("Couldn't read how Murmur was started: " + ex.Message);
            return false;
        }
    }

    private static void SetRunValue(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
        else if (key.GetValue(ValueName) is not null) key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    private static void RemoveRunValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue(ValueName) is string old)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            Log.Write("Removed the start-at-login entry of a source build: " + old);
        }
    }

    private static bool DetectPackage()
    {
        try
        {
            uint length = 0;
            // ERROR_INSUFFICIENT_BUFFER (122) means there is a package name; APPMODEL_ERROR_NO_PACKAGE (15700) means none.
            return GetCurrentPackageFullName(ref length, IntPtr.Zero) == 122;
        }
        catch (EntryPointNotFoundException) { return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);
}
