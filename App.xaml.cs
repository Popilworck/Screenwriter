using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Screenwriter.Models;
using Screenwriter.Services;
using Screenwriter.Windows;

namespace Screenwriter;

public partial class App : Application
{
    private SingleInstanceService? _singleInstance;
    private GlobalHotkeyService? _hotkeyService;
    private TrayIconService? _trayService;
    private OverlayWindow? _overlayWindow;
    private ToolbarWindow? _toolbarWindow;
    private bool _isOverlayActive;
    private bool _isCapturing;
    private bool _isExiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new SingleInstanceService();
        if (!_singleInstance.TryAcquirePrimaryInstance())
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown();
            return;
        }

        _singleInstance.ActivateRequested += () => Dispatcher.Invoke(() =>
        {
            if (!_isOverlayActive)
            {
                ShowOverlay();
            }
            else if (_overlayWindow != null && _toolbarWindow != null)
            {
                _overlayWindow.FitToVirtualScreen();
                _overlayWindow.Topmost = true;
                _toolbarWindow.Topmost = true;
                if (_overlayWindow.Canvas.CurrentTool != DrawingTool.Cursor)
                {
                    _overlayWindow.Activate();
                    _overlayWindow.Canvas.Focus();
                }
            }
        });

        _overlayWindow = new OverlayWindow();
        _toolbarWindow = new ToolbarWindow();

        WireEvents();

        _hotkeyService = new GlobalHotkeyService();
        bool hotkeyOk = _hotkeyService.RegisterToggleHotkey();
        _hotkeyService.HotkeyPressed += () => Dispatcher.Invoke(ToggleOverlay);

        _trayService = new TrayIconService();
        _trayService.ToggleOverlayRequested += () => Dispatcher.Invoke(ToggleOverlay);
        _trayService.WhiteboardRequested += () => Dispatcher.Invoke(() =>
        {
            if (!_isOverlayActive) ShowOverlay();
            SetBoardMode(BoardMode.Whiteboard);
        });
        _trayService.BlackboardRequested += () => Dispatcher.Invoke(() =>
        {
            if (!_isOverlayActive) ShowOverlay();
            SetBoardMode(BoardMode.Blackboard);
        });
        _trayService.ConvertInkToTextRequested += () => Dispatcher.Invoke(() => _ = ConvertAllHandwritingAsync());
        _trayService.ClearRequested += () => Dispatcher.Invoke(ClearCanvas);
        _trayService.ShortcutsRequested += () => Dispatcher.Invoke(ShowShortcutsDialog);
        _trayService.ExitRequested += () => Dispatcher.Invoke(Shutdown);

        SyncToolbar();
        ShowOverlay();

        if (hotkeyOk)
        {
            _overlayWindow.ShowToast("Screenwriter active — Esc to hide, Alt+Shift+D to toggle");
        }
        else
        {
            _overlayWindow.ShowToast("Screenwriter active — Alt+Shift+D in use; click tray icon to toggle");
        }
    }

    private void WireEvents()
    {
        if (_overlayWindow == null || _toolbarWindow == null) return;

        var canvas = _overlayWindow.Canvas;
        canvas.CurrentTool = DrawingTool.Pen;
        canvas.CurrentColor = Color.FromRgb(239, 68, 68);
        canvas.CurrentThickness = 4.5;

        canvas.StateChanged += SyncToolbar;
        canvas.BrushSizeChanged += size =>
        {
            SyncToolbar();
            _overlayWindow.ShowToast($"Brush size: {size:0.#}px");
        };
        canvas.ShapeSnapped += label =>
        {
            _overlayWindow.ShowToast($"Snapped to {label} — drag to adjust, Ctrl+Z to keep raw stroke");
        };
        canvas.HandwritingRecognized += summary =>
        {
            _overlayWindow.ShowToast($"Converted {summary} — Ctrl+Z to keep handwriting");
        };
        canvas.ScribbleErased += count =>
        {
            string noun = count == 1 ? "item" : "items";
            _overlayWindow.ShowToast($"Scribble erased {count} {noun} — Ctrl+Z to undo");
        };

        _overlayWindow.PreviewKeyDown += HandleKeyDown;
        _toolbarWindow.PreviewKeyDown += HandleKeyDown;

        _overlayWindow.Closing += (_, args) =>
        {
            if (!_isExiting)
            {
                args.Cancel = true;
                HideOverlay();
            }
        };
        _toolbarWindow.Closing += (_, args) =>
        {
            if (!_isExiting)
            {
                args.Cancel = true;
                HideOverlay();
            }
        };

        _toolbarWindow.ToolSelected += SelectTool;
        _toolbarWindow.ColorSelected += SelectColor;
        _toolbarWindow.SizeSelected += SelectSize;
        _toolbarWindow.StabilizerCycled += CycleStabilizer;
        _toolbarWindow.AutoShapeToggled += ToggleAutoShape;
        _toolbarWindow.HandwritingToTextToggled += ToggleHandwritingToText;
        _toolbarWindow.WhiteboardToggled += () => ToggleBoardMode(BoardMode.Whiteboard);
        _toolbarWindow.BlackboardToggled += () => ToggleBoardMode(BoardMode.Blackboard);
        _toolbarWindow.UndoRequested += () => canvas.Undo();
        _toolbarWindow.RedoRequested += () => canvas.Redo();
        _toolbarWindow.ClearRequested += ClearCanvas;
        _toolbarWindow.CopyScreenshotRequested += () => _ = CaptureScreenshotAsync(copyToClipboard: true);
        _toolbarWindow.SaveScreenshotRequested += () => _ = CaptureScreenshotAsync(copyToClipboard: false);
        _toolbarWindow.HideRequested += HideOverlay;
    }

    private void ToggleOverlay()
    {
        if (_isOverlayActive)
        {
            HideOverlay();
        }
        else
        {
            ShowOverlay();
        }
    }

    private void ShowOverlay()
    {
        if (_overlayWindow == null || _toolbarWindow == null) return;

        _isOverlayActive = true;
        _overlayWindow.FitToVirtualScreen();
        _overlayWindow.Show();
        _overlayWindow.SyncCanvasCursor();

        if (_toolbarWindow.Owner == null)
        {
            _toolbarWindow.Owner = _overlayWindow;
        }

        _toolbarWindow.Show();

        if (_overlayWindow.Canvas.CurrentTool != DrawingTool.Cursor)
        {
            _overlayWindow.Activate();
            _overlayWindow.Canvas.Focus();
        }
    }

    private void HideOverlay()
    {
        if (_overlayWindow == null || _toolbarWindow == null) return;

        _overlayWindow.Canvas.CommitActiveText();
        _overlayWindow.HideToastImmediately();
        _toolbarWindow.Hide();
        _overlayWindow.Hide();
        _isOverlayActive = false;
    }

    private void SelectTool(DrawingTool tool)
    {
        if (_overlayWindow == null) return;

        var canvas = _overlayWindow.Canvas;
        if (tool != DrawingTool.Text)
        {
            canvas.CommitActiveText();
        }

        canvas.CurrentTool = tool;
        _overlayWindow.SyncCanvasCursor();
        SyncToolbar();

        if (tool == DrawingTool.Cursor)
        {
            _overlayWindow.ShowToast("Mouse pass-through ON — press M or pick a tool to draw");
        }
        else
        {
            _overlayWindow.Activate();
            canvas.Focus();
        }
    }

    private void SelectColor(Color color)
    {
        if (_overlayWindow == null) return;

        var canvas = _overlayWindow.Canvas;
        canvas.CurrentColor = color;
        canvas.RefreshActiveTextStyle();

        if (canvas.CurrentTool is DrawingTool.Eraser or DrawingTool.Cursor)
        {
            SelectTool(DrawingTool.Pen);
        }
        else
        {
            SyncToolbar();
        }
    }

    private void SelectSize(double size)
    {
        if (_overlayWindow == null) return;

        var canvas = _overlayWindow.Canvas;
        canvas.CurrentThickness = size;
        canvas.RefreshActiveTextStyle();
        SyncToolbar();
        _overlayWindow.ShowToast($"Brush size: {size:0.#}px");
    }

    private void CycleStabilizer()
    {
        if (_overlayWindow == null) return;

        var canvas = _overlayWindow.Canvas;
        canvas.StabilizationMode = canvas.StabilizationMode switch
        {
            StabilizationMode.Smooth => StabilizationMode.Strong,
            StabilizationMode.Strong => StabilizationMode.Off,
            _ => StabilizationMode.Smooth
        };

        SyncToolbar();
        string msg = canvas.StabilizationMode switch
        {
            StabilizationMode.Smooth => "Stabilizer: Smooth",
            StabilizationMode.Strong => "Stabilizer: Strong (Lazy Brush)",
            _ => "Stabilizer: Off"
        };
        _overlayWindow.ShowToast(msg);
    }

    private void ToggleAutoShape()
    {
        if (_overlayWindow == null) return;

        var canvas = _overlayWindow.Canvas;
        canvas.AutoShapeEnabled = !canvas.AutoShapeEnabled;
        SyncToolbar();
        _overlayWindow.ShowToast(canvas.AutoShapeEnabled
            ? "Auto-Shape Snap: ON (pause at end of stroke to snap)"
            : "Auto-Shape Snap: OFF");
    }

    private void ToggleScribbleErase()
    {
        if (_overlayWindow == null) return;

        var canvas = _overlayWindow.Canvas;
        canvas.ScribbleToEraseEnabled = !canvas.ScribbleToEraseEnabled;
        _overlayWindow.ShowToast(canvas.ScribbleToEraseEnabled
            ? "Scribble-to-Erase: ON (scratch over ink to erase)"
            : "Scribble-to-Erase: OFF");
    }

    private void ToggleHandwritingToText()
    {
        if (_overlayWindow == null) return;

        var canvas = _overlayWindow.Canvas;
        if (!canvas.HandwritingToTextEnabled && !canvas.IsHandwritingRecognitionAvailable)
        {
            _overlayWindow.ShowToast("Windows handwriting recognizer not installed");
            return;
        }

        canvas.HandwritingToTextEnabled = !canvas.HandwritingToTextEnabled;
        if (canvas.HandwritingToTextEnabled)
        {
            if (canvas.CurrentTool != DrawingTool.Pen)
            {
                SelectTool(DrawingTool.Pen);
            }

            SyncToolbar();
            _overlayWindow.ShowToast("Handwriting-to-Text ON — write & pause ~1s (or Enter) to convert");
        }
        else
        {
            _ = canvas.FlushPendingRecognitionAsync();
            SyncToolbar();
            _overlayWindow.ShowToast("Handwriting-to-Text OFF");
        }
    }

    private async Task ConvertAllHandwritingAsync()
    {
        if (_overlayWindow == null) return;

        var canvas = _overlayWindow.Canvas;
        if (!canvas.IsHandwritingRecognitionAvailable)
        {
            _overlayWindow.ShowToast("Windows handwriting recognizer not installed");
            return;
        }

        int converted = await canvas.ConvertAllInkToTextAsync();
        if (converted == 0)
        {
            _overlayWindow.ShowToast("No handwritten strokes to convert");
        }
    }

    private void ToggleBoardMode(BoardMode mode)
    {
        if (_overlayWindow == null) return;
        var next = _overlayWindow.Canvas.BoardMode == mode ? BoardMode.Transparent : mode;
        SetBoardMode(next);
    }

    private void SetBoardMode(BoardMode mode)
    {
        if (_overlayWindow == null) return;

        var canvas = _overlayWindow.Canvas;
        canvas.BoardMode = mode;

        // Auto-adjust pure white/black ink so drawing stays visible immediately
        if (mode == BoardMode.Whiteboard && canvas.CurrentColor == Color.FromRgb(255, 255, 255))
        {
            canvas.CurrentColor = Color.FromRgb(24, 24, 27);
        }
        else if (mode == BoardMode.Blackboard && canvas.CurrentColor == Color.FromRgb(24, 24, 27))
        {
            canvas.CurrentColor = Color.FromRgb(255, 255, 255);
        }

        SyncToolbar();
        string label = mode switch
        {
            BoardMode.Whiteboard => "Whiteboard mode",
            BoardMode.Blackboard => "Blackboard mode",
            _ => "Transparent screen mode"
        };
        _overlayWindow.ShowToast(label);
    }

    private void ClearCanvas()
    {
        if (_overlayWindow == null) return;
        _overlayWindow.Canvas.Clear();
        _overlayWindow.ShowToast("Canvas cleared");
    }

    private async Task CaptureScreenshotAsync(bool copyToClipboard)
    {
        if (_overlayWindow == null || _toolbarWindow == null || _isCapturing) return;
        _isCapturing = true;

        try
        {
            _overlayWindow.Canvas.CommitActiveText();
            _overlayWindow.HideToastImmediately();

            var anchor = _toolbarWindow.GetPhysicalCenterPoint();
            _toolbarWindow.Hide();

            // Wait briefly so DWM renders without the toolbar before capturing
            await Task.Delay(70);

            using var bitmap = ScreenshotService.CaptureActiveScreen(anchor);

            _toolbarWindow.Show();

            if (copyToClipboard)
            {
                ScreenshotService.CopyBitmapToClipboard(bitmap);
                _overlayWindow.ShowToast("Screenshot copied to clipboard");
            }
            else
            {
                string? savedPath = ScreenshotService.SaveBitmapWithDialog(bitmap, _toolbarWindow);
                if (!string.IsNullOrEmpty(savedPath))
                {
                    _overlayWindow.ShowToast($"Saved: {Path.GetFileName(savedPath)}");
                }
            }
        }
        catch (Exception ex)
        {
            if (_isOverlayActive)
            {
                _toolbarWindow?.Show();
                _overlayWindow?.ShowToast($"Screenshot failed: {ex.Message}");
            }
        }
        finally
        {
            _isCapturing = false;
        }
    }

    private void HandleKeyDown(object sender, KeyEventArgs e)
    {
        if (_overlayWindow == null) return;
        var canvas = _overlayWindow.Canvas;

        // Let the inline TextBox handle normal typing
        if (canvas.HasActiveTextEditor)
        {
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;

        if (mods == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.Z:
                    canvas.Undo();
                    e.Handled = true;
                    return;
                case Key.Y:
                    canvas.Redo();
                    e.Handled = true;
                    return;
                case Key.S:
                    _ = CaptureScreenshotAsync(copyToClipboard: false);
                    e.Handled = true;
                    return;
            }
        }
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            switch (e.Key)
            {
                case Key.Z:
                    canvas.Redo();
                    e.Handled = true;
                    return;
                case Key.C:
                    _ = CaptureScreenshotAsync(copyToClipboard: true);
                    e.Handled = true;
                    return;
                case Key.T:
                    _ = ConvertAllHandwritingAsync();
                    e.Handled = true;
                    return;
            }
        }

        if (mods != ModifierKeys.None) return;

        switch (e.Key)
        {
            case Key.Escape:
                HideOverlay();
                e.Handled = true;
                break;
            case Key.D1:
                SelectTool(DrawingTool.Pen);
                e.Handled = true;
                break;
            case Key.D2:
                SelectTool(DrawingTool.Highlighter);
                e.Handled = true;
                break;
            case Key.D3:
                SelectTool(DrawingTool.Laser);
                e.Handled = true;
                break;
            case Key.D4:
                SelectTool(DrawingTool.Arrow);
                e.Handled = true;
                break;
            case Key.D5:
                SelectTool(DrawingTool.Line);
                e.Handled = true;
                break;
            case Key.D6:
                SelectTool(DrawingTool.Rectangle);
                e.Handled = true;
                break;
            case Key.D7:
                SelectTool(DrawingTool.Ellipse);
                e.Handled = true;
                break;
            case Key.D8:
                SelectTool(DrawingTool.Text);
                e.Handled = true;
                break;
            case Key.E:
                SelectTool(DrawingTool.Eraser);
                e.Handled = true;
                break;
            case Key.M:
                SelectTool(canvas.CurrentTool == DrawingTool.Cursor ? DrawingTool.Pen : DrawingTool.Cursor);
                e.Handled = true;
                break;
            case Key.S:
                CycleStabilizer();
                e.Handled = true;
                break;
            case Key.A:
                ToggleAutoShape();
                e.Handled = true;
                break;
            case Key.X:
                ToggleScribbleErase();
                e.Handled = true;
                break;
            case Key.H:
                ToggleHandwritingToText();
                e.Handled = true;
                break;
            case Key.Enter:
                if (canvas.HasPendingRecognition)
                {
                    _ = canvas.FlushPendingRecognitionAsync();
                    e.Handled = true;
                }
                break;
            case Key.W:
                ToggleBoardMode(BoardMode.Whiteboard);
                e.Handled = true;
                break;
            case Key.B:
                ToggleBoardMode(BoardMode.Blackboard);
                e.Handled = true;
                break;
            case Key.C:
            case Key.Delete:
                ClearCanvas();
                e.Handled = true;
                break;
            case Key.OemOpenBrackets:
                SelectSize(Math.Clamp(canvas.CurrentThickness - 1.5, 2.0, 24.0));
                e.Handled = true;
                break;
            case Key.OemCloseBrackets:
                SelectSize(Math.Clamp(canvas.CurrentThickness + 1.5, 2.0, 24.0));
                e.Handled = true;
                break;
        }
    }

    private void SyncToolbar()
    {
        if (_overlayWindow == null || _toolbarWindow == null) return;
        var c = _overlayWindow.Canvas;
        _toolbarWindow.SyncState(
            c.CurrentTool,
            c.CurrentColor,
            c.CurrentThickness,
            c.StabilizationMode,
            c.AutoShapeEnabled,
            c.HandwritingToTextEnabled,
            c.BoardMode,
            c.CanUndo,
            c.CanRedo,
            c.HasAnnotations);
    }

    private static void ShowShortcutsDialog()
    {
        string text =
            "Global Hotkey:\n" +
            "  Alt + Shift + D      Toggle drawing overlay\n\n" +
            "Tools:\n" +
            "  1  Pen               5  Line (Shift: snap 45°)\n" +
            "  2  Highlighter       6  Rectangle (Shift: square)\n" +
            "  3  Laser Pointer     7  Ellipse (Shift: circle)\n" +
            "  4  Arrow (Shift)     8  Text (Enter: commit)\n" +
            "  E  Eraser            M  Mouse pass-through\n\n" +
            "Handwriting Assistance:\n" +
            "  S                    Cycle stabilizer (Smooth / Strong / Off)\n" +
            "  A                    Toggle Auto-Shape snap (hold at stroke end)\n" +
            "  X                    Toggle Scribble-to-Erase (scratch over ink)\n" +
            "  H                    Toggle live Handwriting-to-Text (Enter: now)\n" +
            "  Ctrl+Shift+T         Convert all handwritten ink on screen to text\n\n" +
            "Canvas & Export:\n" +
            "  Scroll / [ ]         Adjust brush size\n" +
            "  W / B                Whiteboard / Blackboard\n" +
            "  Ctrl+Z / Ctrl+Y      Undo / Redo\n" +
            "  C / Delete           Clear canvas\n" +
            "  Ctrl+Shift+C         Copy screenshot to clipboard\n" +
            "  Ctrl+S               Save screenshot as PNG\n" +
            "  Esc                  Hide overlay";

        MessageBox.Show(text, "Screenwriter Shortcuts", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;
        _singleInstance?.Dispose();
        _hotkeyService?.Dispose();
        _trayService?.Dispose();
        _toolbarWindow?.Close();
        _overlayWindow?.Close();
        base.OnExit(e);
    }
}
