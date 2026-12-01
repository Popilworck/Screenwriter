using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Screenwriter.Interop;
using Screenwriter.Models;

namespace Screenwriter.Windows;

public partial class OverlayWindow : Window
{
    private readonly DispatcherTimer _toastTimer;
    private IntPtr _hwnd;
    private bool _isClickThrough;

    public OverlayWindow()
    {
        InitializeComponent();

        _toastTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1700)
        };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            FadeToast(0.0, 240);
        };

        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.HideFromAltTab(_hwnd);
        FitToVirtualScreen();
        if (_isClickThrough)
        {
            NativeMethods.SetClickThrough(_hwnd, true);
        }
    }

    public void FitToVirtualScreen()
    {
        int x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);

        if (_hwnd != IntPtr.Zero && w > 0 && h > 0)
        {
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                x, y, w, h,
                NativeMethods.SWP_NOACTIVATE);
        }
        else
        {
            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;
        }
    }

    public void SetClickThrough(bool clickThrough)
    {
        _isClickThrough = clickThrough;
        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.SetClickThrough(_hwnd, clickThrough);
        }
    }

    public void ShowToast(string message)
    {
        ToastText.Text = message;
        _toastTimer.Stop();
        FadeToast(1.0, 120);
        _toastTimer.Start();
    }

    public void HideToastImmediately()
    {
        _toastTimer.Stop();
        ToastBorder.BeginAnimation(OpacityProperty, null);
        ToastBorder.Opacity = 0;
    }

    private void FadeToast(double targetOpacity, int durationMs)
    {
        var anim = new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        ToastBorder.BeginAnimation(OpacityProperty, anim);
    }

    public void SyncCanvasCursor()
    {
        Canvas.UpdateCursorForTool();
        SetClickThrough(Canvas.CurrentTool == DrawingTool.Cursor);
    }
}
