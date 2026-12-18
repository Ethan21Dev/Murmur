using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Murmur.App.Native;
using Murmur.Core.Transcription;

namespace Murmur.App;

/// <summary>
/// The notification-area icon and its menu: Dictation on (the on/off switch that frees
/// the NPU), Pause dictation, Settings, Restart GenieX, Open logs folder, Quit.
/// The icon is drawn in code (a rounded tile with three sound bars), so the
/// app ships no image files.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _status;
    private readonly ToolStripMenuItem _pause;
    private readonly ToolStripMenuItem _power;
    private readonly ToolStripMenuItem _restart;
    private Icon? _readyIcon, _pausedIcon;

    public TrayIcon()
    {
        _status = new ToolStripMenuItem("Murmur") { Enabled = false };
        _pause = new ToolStripMenuItem("Pause dictation") { CheckOnClick = true };
        _power = new ToolStripMenuItem("Dictation on") { CheckOnClick = true, Checked = true, ToolTipText = "Off stops GenieX so the NPU and memory are free" };
        _power.Click += (_, _) => PowerChanged?.Invoke(_power.Checked);
        _pause.CheckedChanged += (_, _) => PauseChanged?.Invoke(_pause.Checked);
        var settings = new ToolStripMenuItem("Settings...");
        settings.Click += (_, _) => SettingsRequested?.Invoke();
        var restart = new ToolStripMenuItem("Restart GenieX");
        restart.Click += (_, _) => RestartGenieXRequested?.Invoke();
        var logs = new ToolStripMenuItem("Open logs folder");
        logs.Click += (_, _) => OpenLogsRequested?.Invoke();
        var quit = new ToolStripMenuItem("Quit Murmur");
        quit.Click += (_, _) => QuitRequested?.Invoke();

        var menu = new ContextMenuStrip();
        _restart = restart;
        menu.Items.AddRange([_status, new ToolStripSeparator(), _power, _pause, settings, new ToolStripSeparator(), restart, logs, new ToolStripSeparator(), quit]);

        _readyIcon = DrawIcon(Color.FromArgb(0x1F, 0x6F, 0x8B), Color.White);
        _pausedIcon = DrawIcon(Color.FromArgb(0x70, 0x70, 0x78), Color.FromArgb(0xDD, 0xDD, 0xDD));
        _icon = new NotifyIcon { Icon = _readyIcon, ContextMenuStrip = menu, Text = "Murmur", Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) SettingsRequested?.Invoke(); };
    }

    public event Action<bool>? PauseChanged;
    public event Action? SettingsRequested;
    public event Action? QuitRequested;
    public event Action? RestartGenieXRequested;
    public event Action? OpenLogsRequested;
    /// <summary>The on/off switch was clicked; true means on.</summary>
    public event Action<bool>? PowerChanged;

    /// <summary>Updates the tooltip, menu header and icon. The icon is teal only when dictation is ready.</summary>
    public void Update(string hotkeyText, bool paused, SpeechState speech, bool on)
    {
        if (_pause.Checked != paused) _pause.Checked = paused;
        if (_power.Checked != on) _power.Checked = on;
        _pause.Enabled = on;
        _restart.Enabled = on;
        _icon.Icon = !paused && speech.IsReady ? _readyIcon : _pausedIcon;
        var line = !on ? "Murmur: off, the NPU is free"
            : paused ? "Murmur: paused"
            : speech.IsReady && speech.Compute == ComputeKind.Cpu ? "Murmur: on the CPU, not the NPU (slow). Try Restart GenieX"
            : speech.IsReady ? $"Murmur: hold {hotkeyText} to dictate" + (speech.Compute == ComputeKind.Npu ? " (NPU)" : "")
            : speech.IsBusy ? $"Murmur: {speech.Message}..."
            : $"Murmur: {speech.Message}";
        _status.Text = line;
        // NotifyIcon.Text is limited to 127 characters.
        _icon.Text = line.Length > 127 ? line[..127] : line;
    }

    public void ShowNotice(string title, string text) =>
        _icon.ShowBalloonTip(4000, title, text, ToolTipIcon.None);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        FreeIcon(ref _readyIcon);
        FreeIcon(ref _pausedIcon);
    }

    private static void FreeIcon(ref Icon? icon)
    {
        if (icon is null) return;
        var handle = icon.Handle;
        icon.Dispose();
        NativeMethods.DestroyIcon(handle);
        icon = null;
    }

    private static Icon DrawIcon(Color tile, Color bars)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using (var path = RoundedRect(new RectangleF(1, 1, size - 2, size - 2), 8))
            using (var fill = new SolidBrush(tile))
                g.FillPath(fill, path);
            using var bar = new SolidBrush(bars);
            float[] heights = [10, 18, 12];
            for (int i = 0; i < heights.Length; i++)
            {
                float x = 8 + i * 6.5f, h = heights[i];
                using var p = RoundedRect(new RectangleF(x, (size - h) / 2, 3.5f, h), 1.75f);
                g.FillPath(bar, p);
            }
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
