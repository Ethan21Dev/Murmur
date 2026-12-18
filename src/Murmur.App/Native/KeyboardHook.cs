using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Murmur.Core.Hotkeys;
using static Murmur.App.Native.NativeMethods;

namespace Murmur.App.Native;

/// <summary>
/// Global low-level keyboard hook (WH_KEYBOARD_LL). Every key event goes
/// through <see cref="HotkeyEngine"/>; the engine decides whether to swallow
/// it, and its actions are handed to <see cref="ActionRaised"/>.
/// The callback runs on the thread that installed the hook (the UI thread)
/// and must return quickly, so actions are queued, not run inline.
/// Windows does not deliver keys typed into elevated (admin) windows to a
/// normal app's hook, so the hotkey does not work there.
/// </summary>
internal sealed class KeyboardHook : IDisposable
{
    private readonly HotkeyEngine _engine;
    private readonly LowLevelKeyboardProc _proc; // kept alive for as long as the hook exists
    private IntPtr _hook;

    public KeyboardHook(HotkeyEngine engine)
    {
        _engine = engine;
        _proc = Callback;
    }

    /// <summary>Raised from the hook callback; handlers must not block.</summary>
    public event Action<HotkeyAction>? ActionRaised;

    public void Install()
    {
        if (_hook != IntPtr.Zero) return;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not install the keyboard hook");
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0) return CallNextHookEx(_hook, nCode, wParam, lParam);
        try
        {
            var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int msg = (int)wParam;
            bool isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            bool injected = (data.flags & LLKHF_INJECTED) != 0;
            int vk = (int)data.vkCode;

            // The hook can miss a release (lock screen, another hook timing
            // out); re-read the real modifier state when the chord's key goes down.
            if (isDown && !injected && vk == _engine.Hotkey.Key)
                _engine.SyncModifiers(ReadModifiers());

            var decision = _engine.Process(new KeyEvent(vk, isDown, injected, Environment.TickCount64));
            foreach (var action in decision.Actions)
            {
                if (action == HotkeyAction.MaskModifiers) TapMaskKey();
                else ActionRaised?.Invoke(action);
            }
            if (decision.Swallow) return (IntPtr)1;
        }
        catch (Exception ex)
        {
            // Never let an exception escape into the OS hook chain.
            Log.Write("Keyboard hook error: " + ex);
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    /// <summary>
    /// Taps an unassigned key while Alt/Win is held, so their later release is
    /// not a "lone" press: no menu bar in the active app, no Start menu. The
    /// injected keys reach the app right after the swallowed chord key, which
    /// is before the user can let go of Alt/Win.
    /// </summary>
    private static void TapMaskKey()
    {
        var inputs = new INPUT[2];
        inputs[0].type = INPUT_KEYBOARD;
        inputs[0].U.ki.wVk = VirtualKeys.MaskKey;
        inputs[1].type = INPUT_KEYBOARD;
        inputs[1].U.ki.wVk = VirtualKeys.MaskKey;
        inputs[1].U.ki.dwFlags = KEYEVENTF_KEYUP;
        SendInput(2, inputs, Marshal.SizeOf<INPUT>());
    }

    private static Modifiers ReadModifiers()
    {
        static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
        var m = Modifiers.None;
        if (Down(VirtualKeys.LControl) || Down(VirtualKeys.RControl)) m |= Modifiers.Ctrl;
        if (Down(VirtualKeys.LMenu) || Down(VirtualKeys.RMenu)) m |= Modifiers.Alt;
        if (Down(VirtualKeys.LShift) || Down(VirtualKeys.RShift)) m |= Modifiers.Shift;
        if (Down(VirtualKeys.LWin) || Down(VirtualKeys.RWin)) m |= Modifiers.Win;
        return m;
    }
}
