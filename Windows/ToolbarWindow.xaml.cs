using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Screenwriter.Interop;
using Screenwriter.Models;

namespace Screenwriter.Windows;

public partial class ToolbarWindow : Window
{
    private static readonly (string Name, Color Color)[] Palette =
    [
        ("Red", Color.FromRgb(239, 68, 68)),
        ("Orange", Color.FromRgb(249, 115, 22)),
        ("Yellow", Color.FromRgb(250, 204, 21)),
        ("Green", Color.FromRgb(34, 197, 94)),
        ("Cyan", Color.FromRgb(6, 182, 212)),
        ("Blue", Color.FromRgb(59, 130, 246)),
        ("Purple", Color.FromRgb(168, 85, 247)),
        ("White", Color.FromRgb(255, 255, 255)),
        ("Black", Color.FromRgb(24, 24, 27))
    ];

    private static readonly double[] PresetSizes = [2.5, 4.5, 8.0, 14.0];

    private readonly Dictionary<DrawingTool, Button> _toolButtons;
    private readonly List<(Color Color, Button Button)> _colorButtons = [];
    private readonly (double Size, Button Button)[] _sizeButtons;
    private bool _hasPositioned;

    public event Action<DrawingTool>? ToolSelected;
    public event Action<Color>? ColorSelected;
    public event Action<double>? SizeSelected;
    public event Action? StabilizerCycled;
    public event Action? AutoShapeToggled;
    public event Action? HandwritingToTextToggled;
    public event Action? WhiteboardToggled;
    public event Action? BlackboardToggled;
    public event Action? UndoRequested;
    public event Action? RedoRequested;
    public event Action? ClearRequested;
    public event Action? CopyScreenshotRequested;
    public event Action? SaveScreenshotRequested;
    public event Action? HideRequested;

    public ToolbarWindow()
    {
        InitializeComponent();

        _toolButtons = new Dictionary<DrawingTool, Button>
        {
            [DrawingTool.Pen] = BtnPen,
            [DrawingTool.Highlighter] = BtnHighlighter,
            [DrawingTool.Laser] = BtnLaser,
            [DrawingTool.Arrow] = BtnArrow,
            [DrawingTool.Line] = BtnLine,
            [DrawingTool.Rectangle] = BtnRectangle,
            [DrawingTool.Ellipse] = BtnEllipse,
            [DrawingTool.Text] = BtnText,
            [DrawingTool.Eraser] = BtnEraser,
            [DrawingTool.Cursor] = BtnCursor
        };

        _sizeButtons =
        [
            (PresetSizes[0], BtnSizeS),
            (PresetSizes[1], BtnSizeM),
            (PresetSizes[2], BtnSizeL),
            (PresetSizes[3], BtnSizeXL)
        ];

        BuildColorSwatches();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.HideFromAltTab(hwnd);
        };

        Loaded += (_, _) =>
        {
            if (!_hasPositioned)
            {
                PositionAtBottomCenter();
                _hasPositioned = true;
            }
        };
    }

    private void BuildColorSwatches()
    {
        var style = (Style)Application.Current.FindResource("ColorSwatchStyle");
        foreach (var (name, color) in Palette)
        {
            var btn = new Button
            {
                Style = style,
                Background = new SolidColorBrush(color),
                ToolTip = name
            };
            Color captured = color;
            btn.Click += (_, _) => ColorSelected?.Invoke(captured);
            ColorPanel.Children.Add(btn);
            _colorButtons.Add((color, btn));
        }
    }

    public void PositionAtBottomCenter()
    {
        UpdateLayout();
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Left + (workArea.Width - ActualWidth) * 0.5;
        Top = workArea.Bottom - ActualHeight - 16;
    }

    public System.Drawing.Point GetPhysicalCenterPoint()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        int x = (int)Math.Round((Left + ActualWidth * 0.5) * dpi.DpiScaleX);
        int y = (int)Math.Round((Top + ActualHeight * 0.5) * dpi.DpiScaleY);
        return new System.Drawing.Point(x, y);
    }

    public void SyncState(
        DrawingTool activeTool,
        Color activeColor,
        double activeThickness,
        StabilizationMode stabilizationMode,
        bool autoShapeEnabled,
        bool handwritingToTextEnabled,
        BoardMode boardMode,
        bool canUndo,
        bool canRedo,
        bool hasAnnotations)
    {
        foreach (var (tool, btn) in _toolButtons)
        {
            btn.Tag = tool == activeTool ? "Active" : null;
        }

        BtnStabilizer.Tag = stabilizationMode switch
        {
            StabilizationMode.Smooth => "Active",
            StabilizationMode.Strong => "Strong",
            _ => null
        };
        BtnStabilizer.ToolTip = stabilizationMode switch
        {
            StabilizationMode.Smooth => "Stroke Stabilizer: Smooth (S to cycle)",
            StabilizationMode.Strong => "Stroke Stabilizer: Strong / Lazy Brush (S to cycle)",
            _ => "Stroke Stabilizer: Off (S to cycle)"
        };

        BtnAutoShape.Tag = autoShapeEnabled ? "Active" : null;
        BtnAutoShape.ToolTip = autoShapeEnabled
            ? "Auto-Shape Snap: ON — Hold still at end of pen stroke to snap (A)"
            : "Auto-Shape Snap: OFF (A to enable)";

        BtnHandwritingText.Tag = handwritingToTextEnabled ? "Active" : null;
        BtnHandwritingText.ToolTip = handwritingToTextEnabled
            ? "Handwriting-to-Text: ON — Write & pause ~1s (or Enter) to convert (H)"
            : "Handwriting-to-Text: OFF — Press H for live mode, or Ctrl+Shift+T to convert ink";

        foreach (var (color, btn) in _colorButtons)
        {
            btn.Tag = color == activeColor ? "Active" : null;
        }

        int closestIdx = 0;
        double closestDiff = double.MaxValue;
        for (int i = 0; i < _sizeButtons.Length; i++)
        {
            double diff = Math.Abs(_sizeButtons[i].Size - activeThickness);
            if (diff < closestDiff)
            {
                closestDiff = diff;
                closestIdx = i;
            }
        }

        for (int i = 0; i < _sizeButtons.Length; i++)
        {
            _sizeButtons[i].Button.Tag = i == closestIdx ? "Active" : null;
        }

        BtnWhiteboard.Tag = boardMode == BoardMode.Whiteboard ? "Active" : null;
        BtnBlackboard.Tag = boardMode == BoardMode.Blackboard ? "Active" : null;

        BtnUndo.IsEnabled = canUndo;
        BtnRedo.IsEnabled = canRedo;
        BtnClear.IsEnabled = hasAnnotations;
    }

    private void DragGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void ToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button clicked) return;
        foreach (var (tool, btn) in _toolButtons)
        {
            if (ReferenceEquals(btn, clicked))
            {
                ToolSelected?.Invoke(tool);
                return;
            }
        }
    }

    private void SizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button clicked) return;
        foreach (var (size, btn) in _sizeButtons)
        {
            if (ReferenceEquals(btn, clicked))
            {
                SizeSelected?.Invoke(size);
                return;
            }
        }
    }

    private void BtnStabilizer_Click(object sender, RoutedEventArgs e) => StabilizerCycled?.Invoke();
    private void BtnAutoShape_Click(object sender, RoutedEventArgs e) => AutoShapeToggled?.Invoke();
    private void BtnHandwritingText_Click(object sender, RoutedEventArgs e) => HandwritingToTextToggled?.Invoke();
    private void BtnWhiteboard_Click(object sender, RoutedEventArgs e) => WhiteboardToggled?.Invoke();
    private void BtnBlackboard_Click(object sender, RoutedEventArgs e) => BlackboardToggled?.Invoke();
    private void BtnUndo_Click(object sender, RoutedEventArgs e) => UndoRequested?.Invoke();
    private void BtnRedo_Click(object sender, RoutedEventArgs e) => RedoRequested?.Invoke();
    private void BtnClear_Click(object sender, RoutedEventArgs e) => ClearRequested?.Invoke();
    private void BtnCopyShot_Click(object sender, RoutedEventArgs e) => CopyScreenshotRequested?.Invoke();
    private void BtnSaveShot_Click(object sender, RoutedEventArgs e) => SaveScreenshotRequested?.Invoke();
    private void BtnHide_Click(object sender, RoutedEventArgs e) => HideRequested?.Invoke();
}
