using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Murmur.App.Native;
using Murmur.Core.Dictation;
using Murmur.Core.Hotkeys;
using static Murmur.App.Native.NativeMethods;

namespace Murmur.App.Insert;

/// <summary>
/// Types text at the cursor by pasting: saves the clipboard, puts the text
/// on it, sends Ctrl+V to the app in front, then puts the old clipboard back.
/// Murmur's text is marked so Windows clipboard history and cloud sync skip
/// it. If you copy something yourself in the meantime, that is kept instead.
/// Runs on the UI thread, which WPF's clipboard needs.
/// </summary>
internal sealed class ClipboardInserter : ITextInserter
{
    /// <summary>How long the target app gets to read the clipboard before it is restored.</summary>
    public TimeSpan RestoreDelay { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>How long to wait for the hotkey's modifier keys to be let go before pasting.</summary>
    public TimeSpan ModifierWait { get; set; } = TimeSpan.FromMilliseconds(1500);

    public async Task<InsertOutcome> InsertAsync(string text, CancellationToken ct)
    {
        var dispatcher = Application.Current.Dispatcher;
        if (!dispatcher.CheckAccess())
            return await dispatcher.InvokeAsync(() => InsertAsync(text, ct)).Task.Unwrap().ConfigureAwait(true);

        // Ctrl+V with Alt or Win still down would be another shortcut.
        bool free = await WaitForModifiersReleasedAsync(ct).ConfigureAwait(true);

        var saved = Snapshot();
        if (!TrySetClipboard(MarkPrivate(NewText(text))))
            throw new DictationException("Couldn't use the clipboard; another app is holding it");

        if (!free)
        {
            Log.Write("Modifier keys still held; left the text on the clipboard instead of pasting");
            return InsertOutcome.CopiedOnly;
        }

        uint ours = GetClipboardSequenceNumber();
        SendCtrlV();
        _ = RestoreLaterAsync(saved, ours);
        return InsertOutcome.Pasted;
    }

    private async Task<bool> WaitForModifiersReleasedAsync(CancellationToken ct)
    {
        var deadline = Environment.TickCount64 + (long)ModifierWait.TotalMilliseconds;
        while (AnyModifierDown())
        {
            if (Environment.TickCount64 > deadline) return false;
            await Task.Delay(15, ct).ConfigureAwait(true);
        }
        return true;
    }

    private static bool AnyModifierDown()
    {
        static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
        return Down(VirtualKeys.LControl) || Down(VirtualKeys.RControl) || Down(VirtualKeys.LMenu) || Down(VirtualKeys.RMenu)
            || Down(VirtualKeys.LShift) || Down(VirtualKeys.RShift) || Down(VirtualKeys.LWin) || Down(VirtualKeys.RWin);
    }

    private async Task RestoreLaterAsync(DataObject? saved, uint ours)
    {
        try
        {
            await Task.Delay(RestoreDelay).ConfigureAwait(true);
            if (GetClipboardSequenceNumber() != ours)
            {
                Log.Write("Clipboard changed after the paste; left it as it is");
                return;
            }
            if (saved is null || saved.GetFormats(false).Length == 0)
            {
                Clipboard.Clear();
                return;
            }
            if (!TrySetClipboard(MarkPrivate(saved))) Log.Write("Couldn't put the previous clipboard back");
        }
        catch (Exception ex)
        {
            Log.Write("Restoring the clipboard failed: " + ex.Message);
        }
    }

    /// <summary>Copies every format the clipboard holds now. Formats that can't be read are skipped.</summary>
    private static DataObject? Snapshot()
    {
        try
        {
            var current = Clipboard.GetDataObject();
            var copy = new DataObject();
            if (current is null) return copy;
            foreach (var format in current.GetFormats(false))
            {
                try
                {
                    var data = current.GetData(format, false);
                    if (data is not null) copy.SetData(format, data, false);
                }
                catch (Exception ex) when (ex is COMException or OutOfMemoryException or ExternalException or InvalidOperationException)
                {
                    Log.Write($"Clipboard format {format} couldn't be saved: {ex.GetType().Name}");
                }
            }
            return copy;
        }
        catch (Exception ex) when (ex is COMException or ExternalException)
        {
            Log.Write("Reading the clipboard failed: " + ex.Message);
            return null;
        }
    }

    private static DataObject NewText(string text)
    {
        var d = new DataObject();
        // Windows apps expect CRLF line breaks in pasted lists and paragraphs.
        d.SetText(text.ReplaceLineEndings("\r\n"), TextDataFormat.UnicodeText);
        return d;
    }

    /// <summary>Keeps Murmur's clipboard use out of clipboard history, cloud sync and clipboard managers.</summary>
    private static DataObject MarkPrivate(DataObject d)
    {
        d.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]), false);
        d.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)), false);
        d.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)), false);
        return d;
    }

    /// <summary>The clipboard can be briefly locked by another app; try a few times.</summary>
    private static bool TrySetClipboard(DataObject data)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, true);
                return true;
            }
            catch (Exception ex) when (ex is COMException or ExternalException)
            {
                Thread.Sleep(25);
            }
        }
        return false;
    }

    private static void SendCtrlV()
    {
        var inputs = new INPUT[4];
        Key(ref inputs[0], VK_CONTROL, false);
        Key(ref inputs[1], VK_V, false);
        Key(ref inputs[2], VK_V, true);
        Key(ref inputs[3], VK_CONTROL, true);
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length) Log.Write($"SendInput sent {sent} of {inputs.Length} keys (error {Marshal.GetLastWin32Error()})");

        static void Key(ref INPUT input, ushort vk, bool up)
        {
            input.type = INPUT_KEYBOARD;
            input.U.ki.wVk = vk;
            input.U.ki.dwFlags = up ? KEYEVENTF_KEYUP : 0;
        }
    }
}
