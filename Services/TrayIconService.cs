using System.Drawing;
using System.Drawing.Drawing2D;
using Screenwriter.Interop;
using WinForms = System.Windows.Forms;

namespace Screenwriter.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Icon _icon;
    private readonly IntPtr _hIcon;
    private bool _disposed;

    public event Action? ToggleOverlayRequested;
    public event Action? WhiteboardRequested;
    public event Action? BlackboardRequested;
    public event Action? ConvertInkToTextRequested;
    public event Action? ClearRequested;
    public event Action? ShortcutsRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        (_icon, _hIcon) = CreatePenTrayIcon();

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Toggle Drawing  (Alt+Shift+D)", null, (_, _) => ToggleOverlayRequested?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Whiteboard Mode", null, (_, _) => WhiteboardRequested?.Invoke());
        menu.Items.Add("Blackboard Mode", null, (_, _) => BlackboardRequested?.Invoke());
        menu.Items.Add("Convert Handwriting to Text  (Ctrl+Shift+T)", null, (_, _) => ConvertInkToTextRequested?.Invoke());
        menu.Items.Add("Clear Canvas", null, (_, _) => ClearRequested?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Keyboard Shortcuts...", null, (_, _) => ShortcutsRequested?.Invoke());
        menu.Items.Add("Exit Screenwriter", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _icon,
            Text = "Screenwriter — Click or press Alt+Shift+D to draw",
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                ToggleOverlayRequested?.Invoke();
            }
        };
    }

    public void ShowBalloon(string title, string message, int timeoutMs = 2500)
    {
        _notifyIcon.ShowBalloonTip(timeoutMs, title, message, WinForms.ToolTipIcon.Info);
    }

    private static (Icon icon, IntPtr hIcon) CreatePenTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(24, 24, 27));
            using var ringPen = new Pen(Color.FromArgb(59, 130, 246), 2.5f);
            g.FillEllipse(bgBrush, 2, 2, 28, 28);
            g.DrawEllipse(ringPen, 2, 2, 28, 28);

            // Stylized diagonal pen nib
            using var penBody = new Pen(Color.White, 3.2f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Flat
            };
            g.DrawLine(penBody, 22, 10, 12, 20);

            using var tipBrush = new SolidBrush(Color.FromArgb(239, 68, 68));
            PointF[] tip =
            [
                new(12, 20),
                new(8, 24),
                new(14, 22)
            ];
            g.FillPolygon(tipBrush, tip);
        }

        IntPtr hIcon = bmp.GetHicon();
        Icon icon = (Icon)Icon.FromHandle(hIcon).Clone();
        return (icon, hIcon);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
        if (_hIcon != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_hIcon);
        }
    }
}
