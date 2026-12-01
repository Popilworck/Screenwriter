using System.Windows.Interop;
using Screenwriter.Interop;

namespace Screenwriter.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int ToggleHotkeyId = 0x5357; // 'SW'
    private HwndSource? _source;
    private bool _disposed;

    public bool IsRegistered { get; private set; }
    public event Action? HotkeyPressed;

    public bool RegisterToggleHotkey()
    {
        if (_source != null) return IsRegistered;

        var parameters = new HwndSourceParameters("ScreenwriterHotkeySink")
        {
            ParentWindow = NativeMethods.HWND_MESSAGE,
            Width = 0,
            Height = 0
        };

        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);

        IsRegistered = NativeMethods.RegisterHotKey(
            _source.Handle,
            ToggleHotkeyId,
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT,
            NativeMethods.VK_D);

        return IsRegistered;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == ToggleHotkeyId)
        {
            HotkeyPressed?.Invoke();
            handled = true;
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_source != null)
        {
            if (IsRegistered)
            {
                NativeMethods.UnregisterHotKey(_source.Handle, ToggleHotkeyId);
                IsRegistered = false;
            }

            _source.RemoveHook(WndProc);
            _source.Dispose();
            _source = null;
        }
    }
}
