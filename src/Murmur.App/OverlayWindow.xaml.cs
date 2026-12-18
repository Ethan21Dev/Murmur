using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Murmur.App.Native;
using Murmur.Core.Overlay;

namespace Murmur.App;

/// <summary>
/// Draws <see cref="OverlayController.Current"/> as a pill at the bottom
/// centre of the primary screen's work area (above the taskbar). The window
/// never activates and lets clicks through to whatever is underneath.
/// </summary>
public partial class OverlayWindow : Window
{
    private static readonly double[] BarWeights = [0.55, 0.8, 1.0, 0.8, 0.55];

    private readonly OverlayController _controller;
    private readonly DispatcherTimer _timer;
    private readonly Rectangle[] _bars;
    private readonly System.Windows.Shapes.Ellipse[] _dots;
    private double _shownLevel;
    private int _frame;

    public OverlayWindow(OverlayController controller)
    {
        InitializeComponent();
        _controller = controller;
        _bars = [Bar0, Bar1, Bar2, Bar3, Bar4];
        _dots = [Dot0, Dot1, Dot2];
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) => OnFrame();
        _controller.Changed += view => Dispatcher.BeginInvoke(() => Render(view));
        SourceInitialized += (_, _) => MakeClickThrough();
        SizeChanged += (_, _) => PlaceAtBottomCentre();
    }

    private void MakeClickThrough()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = (long)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        ex |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TRANSPARENT;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, (IntPtr)ex);
    }

    private void PlaceAtBottomCentre()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Bottom - ActualHeight - 16;
    }

    private void Render(OverlayView view)
    {
        if (!view.Visible)
        {
            FadeTo(0, () => { if (!_controller.Current.Visible) { Hide(); _timer.Stop(); } });
            return;
        }

        Label.Text = view.Text;
        LevelBars.Visibility = view.State == OverlayState.Recording ? Visibility.Visible : Visibility.Collapsed;
        Dots.Visibility = view.State == OverlayState.Processing ? Visibility.Visible : Visibility.Collapsed;
        Tick.Visibility = view.State == OverlayState.Success ? Visibility.Visible : Visibility.Collapsed;
        Bang.Visibility = view.State == OverlayState.Error ? Visibility.Visible : Visibility.Collapsed;

        if (!IsVisible)
        {
            Show();
            PlaceAtBottomCentre();
        }
        Topmost = true; // re-assert over windows that went topmost since
        _timer.Start();
        FadeTo(1, null);
    }

    private void OnFrame()
    {
        _controller.Tick();
        var view = _controller.Current;
        _frame++;

        if (view.State == OverlayState.Recording)
        {
            // Ease towards the reported level so the bars don't jitter.
            _shownLevel += (view.Level - _shownLevel) * 0.45;
            for (int i = 0; i < _bars.Length; i++)
                _bars[i].Height = 4 + 14 * _shownLevel * BarWeights[i];
        }
        else if (view.State == OverlayState.Processing)
        {
            int lit = (_frame / 5) % _dots.Length;
            for (int i = 0; i < _dots.Length; i++)
                _dots[i].Opacity = i == lit ? 1.0 : 0.35;
        }
    }

    private void FadeTo(double target, Action? done)
    {
        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(target > 0 ? 120 : 220))
        {
            EasingFunction = new QuadraticEase(),
        };
        if (done is not null) anim.Completed += (_, _) => done();
        BeginAnimation(OpacityProperty, anim);
    }
}
