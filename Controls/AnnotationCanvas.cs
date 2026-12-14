using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Screenwriter.Models;
using Screenwriter.Services;

namespace Screenwriter.Controls;

public sealed class AnnotationCanvas : Canvas
{
    private readonly List<AnnotationItem> _items = [];
    private readonly List<LaserStroke> _laserStrokes = [];
    private readonly HistoryManager _history = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly StrokeStabilizer _stabilizer = new();
    private readonly HandwritingRecognitionService _recognitionService = new();
    private readonly DispatcherTimer _holdSnapTimer;
    private readonly DispatcherTimer _recognitionTimer;

    private AnnotationItem? _activeItem;
    private LaserStroke? _activeLaser;
    private Point _dragStart;
    private bool _isDrawing;
    private bool _isErasing;
    private readonly List<(int Index, AnnotationItem Item)> _erasedInCurrentGesture = [];

    // Handwriting stabilization, hold-to-snap & ink-to-text state
    private readonly List<Point> _rawPenPoints = [];
    private readonly List<FreehandAnnotation> _pendingRecognitionStrokes = [];
    private bool _isRecognizing;
    private Point _holdAnchorPoint;
    private FreehandAnnotation? _preSnapRawStroke;
    private ShapeRecognitionResult? _snappedResult;
    private Point _snappedCenter;
    private double _snappedBaseRadius;
    private Rect _snappedBaseRect;

    private Point? _hoverPoint;
    private bool _laserLoopRunning;

    private TextBox? _activeTextBox;
    private Point _activeTextPosition;

    private static readonly SolidColorBrush HitTestTransparentBrush = Freeze(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)));
    private static readonly SolidColorBrush WhiteboardBrush = Freeze(new SolidColorBrush(Color.FromRgb(248, 250, 252)));
    private static readonly SolidColorBrush BlackboardBrush = Freeze(new SolidColorBrush(Color.FromRgb(20, 24, 31)));

    public DrawingTool CurrentTool { get; set; } = DrawingTool.Pen;
    public Color CurrentColor { get; set; } = Color.FromRgb(239, 68, 68);
    public double CurrentThickness { get; set; } = 4.5;
    public StabilizationMode StabilizationMode { get; set; } = StabilizationMode.Smooth;
    public bool AutoShapeEnabled { get; set; } = true;
    public bool ScribbleToEraseEnabled { get; set; } = true;
    public bool HandwritingToTextEnabled { get; set; }
    public bool IsHandwritingRecognitionAvailable => _recognitionService.IsAvailable;
    public bool HasPendingRecognition => _pendingRecognitionStrokes.Count > 0;

    public BoardMode BoardMode
    {
        get => _boardMode;
        set
        {
            if (_boardMode == value) return;
            _boardMode = value;
            InvalidateVisual();
            StateChanged?.Invoke();
        }
    }
    private BoardMode _boardMode = BoardMode.Transparent;

    public bool CanUndo => _history.CanUndo;
    public bool CanRedo => _history.CanRedo;
    public bool HasAnnotations => _items.Count > 0;
    public bool HasActiveTextEditor => _activeTextBox != null;

    public event Action? StateChanged;
    public event Action<double>? BrushSizeChanged;
    public event Action<string>? ShapeSnapped;
    public event Action<string>? HandwritingRecognized;
    public event Action<int>? ScribbleErased;

    public AnnotationCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        _history.StateChanged += () => StateChanged?.Invoke();

        _holdSnapTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(360)
        };
        _holdSnapTimer.Tick += OnHoldSnapTimerTick;

        _recognitionTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1050)
        };
        _recognitionTimer.Tick += (_, _) => _ = FlushPendingRecognitionAsync();
    }

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    public void Undo()
    {
        CommitActiveText();
        CancelPendingRecognition();
        if (_history.Undo(_items))
        {
            InvalidateVisual();
            StateChanged?.Invoke();
        }
    }

    public void Redo()
    {
        CommitActiveText();
        CancelPendingRecognition();
        if (_history.Redo(_items))
        {
            InvalidateVisual();
            StateChanged?.Invoke();
        }
    }

    public void Clear()
    {
        CancelActiveText();
        CancelPendingRecognition();
        _holdSnapTimer.Stop();
        _laserStrokes.Clear();
        _activeLaser = null;
        if (_items.Count == 0)
        {
            InvalidateVisual();
            return;
        }

        var snapshot = new List<AnnotationItem>(_items);
        _history.PushAndExecute(new ClearCanvasAction(snapshot), _items);
        InvalidateVisual();
        StateChanged?.Invoke();
    }

    public void CancelPendingRecognition()
    {
        _recognitionTimer.Stop();
        if (_pendingRecognitionStrokes.Count > 0)
        {
            _pendingRecognitionStrokes.Clear();
            InvalidateVisual();
        }
    }

    public async Task<int> FlushPendingRecognitionAsync()
    {
        _recognitionTimer.Stop();
        if (_isRecognizing || _pendingRecognitionStrokes.Count == 0) return 0;

        var batch = _pendingRecognitionStrokes.Where(s => _items.Contains(s)).ToList();
        _pendingRecognitionStrokes.Clear();
        InvalidateVisual();

        if (batch.Count == 0) return 0;
        return await RecognizeAndReplaceStrokesAsync(batch);
    }

    public async Task<int> ConvertAllInkToTextAsync()
    {
        CommitActiveText();
        CancelPendingRecognition();
        if (_isRecognizing) return 0;

        var allPenStrokes = _items
            .OfType<FreehandAnnotation>()
            .Where(s => !s.IsHighlighter && s.Points.Count > 0)
            .ToList();

        if (allPenStrokes.Count == 0) return 0;
        return await RecognizeAndReplaceStrokesAsync(allPenStrokes);
    }

    private async Task<int> RecognizeAndReplaceStrokesAsync(List<FreehandAnnotation> strokes)
    {
        _isRecognizing = true;
        try
        {
            var clusters = await _recognitionService.RecognizeGroupsAsync(strokes);
            if (clusters.Count == 0) return 0;

            var removed = new List<(int Index, AnnotationItem Item)>();
            var added = new List<AnnotationItem>();
            var labels = new List<string>();

            foreach (var cluster in clusters)
            {
                foreach (var src in cluster.SourceStrokes)
                {
                    int idx = _items.IndexOf(src);
                    if (idx >= 0)
                    {
                        removed.Add((idx, src));
                    }
                }

                added.Add(cluster.TextItem);
                labels.Add(cluster.TextItem.Text);
            }

            if (removed.Count == 0 || added.Count == 0) return 0;

            _history.PushAndExecute(new ReplaceItemsAction(removed, added), _items);
            InvalidateVisual();
            StateChanged?.Invoke();

            string summary = labels.Count == 1
                ? $"\"{labels[0]}\""
                : $"{labels.Count} text blocks";
            HandwritingRecognized?.Invoke(summary);
            return added.Count;
        }
        finally
        {
            _isRecognizing = false;
        }
    }

    public void UpdateCursorForTool()
    {
        Cursor = CurrentTool switch
        {
            DrawingTool.Text => Cursors.IBeam,
            DrawingTool.Eraser => Cursors.None,
            DrawingTool.Laser => Cursors.None,
            DrawingTool.Cursor => Cursors.Arrow,
            _ => Cursors.Cross
        };
        InvalidateVisual();
    }

    public void CommitActiveText()
    {
        if (_activeTextBox == null) return;

        var box = _activeTextBox;
        var pos = _activeTextPosition;
        string text = box.Text.TrimEnd();
        double fontSize = box.FontSize;
        Color color = CurrentColor;
        if (box.Foreground is SolidColorBrush sb)
        {
            color = sb.Color;
        }

        Children.Remove(box);
        _activeTextBox = null;

        if (!string.IsNullOrWhiteSpace(text))
        {
            var annotation = new TextAnnotation
            {
                Position = new Point(pos.X + 4, pos.Y + 2),
                Text = text,
                FontSize = fontSize,
                Color = color,
                Thickness = CurrentThickness
            };
            _history.PushAndExecute(new AddAnnotationAction(annotation), _items);
            InvalidateVisual();
            StateChanged?.Invoke();
        }
    }

    public void CancelActiveText()
    {
        if (_activeTextBox == null) return;
        Children.Remove(_activeTextBox);
        _activeTextBox = null;
    }

    public void RefreshActiveTextStyle()
    {
        if (_activeTextBox == null) return;
        _activeTextBox.Foreground = new SolidColorBrush(CurrentColor);
        _activeTextBox.FontSize = GetTextFontSize();
    }

    private double GetTextFontSize() => Math.Clamp(16.0 + CurrentThickness * 2.2, 18.0, 52.0);

    private void BeginTextEditor(Point position)
    {
        CommitActiveText();

        double fontSize = GetTextFontSize();
        var tb = new TextBox
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontWeight = FontWeights.SemiBold,
            FontSize = fontSize,
            Foreground = new SolidColorBrush(CurrentColor),
            CaretBrush = new SolidColorBrush(CurrentColor),
            Background = new SolidColorBrush(Color.FromArgb(48, 0, 0, 0)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 2, 6, 2),
            MinWidth = 120,
            AcceptsReturn = false,
            TextWrapping = TextWrapping.NoWrap
        };

        tb.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                {
                    int idx = tb.CaretIndex;
                    tb.Text = tb.Text.Insert(idx, Environment.NewLine);
                    tb.CaretIndex = idx + Environment.NewLine.Length;
                    e.Handled = true;
                }
                else
                {
                    CommitActiveText();
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Escape)
            {
                CancelActiveText();
                e.Handled = true;
            }
        };

        SetLeft(tb, position.X);
        SetTop(tb, position.Y);
        Children.Add(tb);
        _activeTextBox = tb;
        _activeTextPosition = position;

        Dispatcher.BeginInvoke(() =>
        {
            tb.Focus();
            Keyboard.Focus(tb);
        });
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        if (CurrentTool == DrawingTool.Cursor) return;

        Point pos = e.GetPosition(this);
        _hoverPoint = pos;

        if (_activeTextBox != null)
        {
            if (e.OriginalSource is DependencyObject dep && IsDescendantOf(dep, _activeTextBox))
            {
                return;
            }

            CommitActiveText();
            if (CurrentTool == DrawingTool.Text)
            {
                BeginTextEditor(pos);
                e.Handled = true;
                return;
            }
        }

        if (CurrentTool == DrawingTool.Text)
        {
            BeginTextEditor(pos);
            e.Handled = true;
            return;
        }

        Focus();
        CaptureMouse();
        _dragStart = pos;
        _holdSnapTimer.Stop();
        _snappedResult = null;
        _preSnapRawStroke = null;
        _rawPenPoints.Clear();
        _stabilizer.Reset();

        if (CurrentTool == DrawingTool.Eraser)
        {
            _isErasing = true;
            _erasedInCurrentGesture.Clear();
            EraseAt(pos);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (CurrentTool == DrawingTool.Laser)
        {
            _isDrawing = true;
            var laser = new LaserStroke
            {
                Color = CurrentColor,
                Thickness = Math.Max(CurrentThickness, 4.0)
            };
            laser.AddPoint(pos, _clock.ElapsedMilliseconds);
            _activeLaser = laser;
            _laserStrokes.Add(laser);
            EnsureLaserLoopRunning();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        _isDrawing = true;
        if (CurrentTool == DrawingTool.Pen)
        {
            _recognitionTimer.Stop();
            var (startPt, wf) = _stabilizer.Begin(pos, _clock.ElapsedMilliseconds);
            var fh = new FreehandAnnotation
            {
                Color = CurrentColor,
                Thickness = CurrentThickness,
                IsHighlighter = false,
                UseVariableWidth = StabilizationMode != StabilizationMode.Off
            };
            fh.AddPoint(startPt, wf);
            _activeItem = fh;
            _rawPenPoints.Add(pos);
            _holdAnchorPoint = pos;
            if (AutoShapeEnabled && !HandwritingToTextEnabled)
            {
                _holdSnapTimer.Start();
            }
        }
        else if (CurrentTool == DrawingTool.Highlighter)
        {
            var (startPt, _) = _stabilizer.Begin(pos, _clock.ElapsedMilliseconds);
            var fh = new FreehandAnnotation
            {
                Color = CurrentColor,
                Thickness = CurrentThickness,
                IsHighlighter = true,
                UseVariableWidth = false
            };
            fh.AddPoint(startPt, 1.0);
            _activeItem = fh;
        }
        else
        {
            _activeItem = CurrentTool switch
            {
                DrawingTool.Line => new LineAnnotation
                {
                    Color = CurrentColor,
                    Thickness = CurrentThickness,
                    Start = pos,
                    End = pos,
                    HasArrowhead = false
                },
                DrawingTool.Arrow => new LineAnnotation
                {
                    Color = CurrentColor,
                    Thickness = CurrentThickness,
                    Start = pos,
                    End = pos,
                    HasArrowhead = true
                },
                DrawingTool.Rectangle => new RectangleAnnotation
                {
                    Color = CurrentColor,
                    Thickness = CurrentThickness,
                    Start = pos,
                    End = pos
                },
                DrawingTool.Ellipse => new EllipseAnnotation
                {
                    Color = CurrentColor,
                    Thickness = CurrentThickness,
                    Start = pos,
                    End = pos
                },
                _ => null
            };
        }

        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point pos = e.GetPosition(this);
        _hoverPoint = pos;

        if (_isErasing)
        {
            EraseAt(pos);
            InvalidateVisual();
            return;
        }

        if (_isDrawing && _activeLaser != null)
        {
            _activeLaser.AddPoint(pos, _clock.ElapsedMilliseconds);
            InvalidateVisual();
            return;
        }

        if (_isDrawing && _activeItem != null)
        {
            bool constrain = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

            // If a Pen stroke already snapped via Hold-to-Snap, dragging live-adjusts the snapped shape
            if (_snappedResult != null)
            {
                AdjustSnappedShapeLive(pos, constrain);
                InvalidateVisual();
                return;
            }

            switch (_activeItem)
            {
                case FreehandAnnotation freehand:
                    if (!freehand.IsHighlighter)
                    {
                        if (_rawPenPoints.Count == 0 || (_rawPenPoints[^1] - pos).LengthSquared >= 2.25)
                        {
                            _rawPenPoints.Add(pos);
                        }

                        if (AutoShapeEnabled && !HandwritingToTextEnabled && (pos - _holdAnchorPoint).Length > 6.5)
                        {
                            _holdAnchorPoint = pos;
                            _holdSnapTimer.Stop();
                            _holdSnapTimer.Start();
                        }
                    }

                    var (pt, wf, emit) = _stabilizer.Update(pos, _clock.ElapsedMilliseconds, StabilizationMode);
                    if (emit)
                    {
                        freehand.AddPoint(pt, wf);
                    }
                    break;
                case LineAnnotation line:
                    line.End = constrain ? SnapAngle(_dragStart, pos) : pos;
                    break;
                case RectangleAnnotation rect:
                    rect.End = constrain ? SnapSquare(_dragStart, pos) : pos;
                    break;
                case EllipseAnnotation ellipse:
                    ellipse.End = constrain ? SnapSquare(_dragStart, pos) : pos;
                    break;
            }

            InvalidateVisual();
            return;
        }

        if (CurrentTool is DrawingTool.Eraser or DrawingTool.Laser)
        {
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _holdSnapTimer.Stop();

        if (_isErasing)
        {
            _isErasing = false;
            ReleaseMouseCapture();
            if (_erasedInCurrentGesture.Count > 0)
            {
                var copy = new List<(int Index, AnnotationItem Item)>(_erasedInCurrentGesture);
                _erasedInCurrentGesture.Clear();
                _history.RecordAlreadyExecuted(new EraseAnnotationsAction(copy));
                StateChanged?.Invoke();
            }

            InvalidateVisual();
            return;
        }

        if (!_isDrawing) return;

        _isDrawing = false;
        ReleaseMouseCapture();

        if (_activeLaser != null)
        {
            _activeLaser = null;
            return;
        }

        Point releasePos = e.GetPosition(this);

        if (_snappedResult != null && _activeItem != null)
        {
            var result = _snappedResult;
            var rawStroke = _preSnapRawStroke;
            var snappedShape = _activeItem;

            _snappedResult = null;
            _preSnapRawStroke = null;
            _activeItem = null;
            _stabilizer.Reset();

            if (result.ReplacedPreviousItem != null)
            {
                _history.PushAndExecute(new ReplaceAnnotationAction(result.ReplacedPreviousItem, snappedShape), _items);
            }
            else if (rawStroke != null)
            {
                // Two-stage history: 1st Ctrl+Z restores the original freehand stroke; 2nd Ctrl+Z removes it
                _history.PushAndExecute(new AddAnnotationAction(rawStroke), _items);
                _history.PushAndExecute(new ReplaceAnnotationAction(rawStroke, snappedShape), _items);
            }
            else
            {
                _history.PushAndExecute(new AddAnnotationAction(snappedShape), _items);
            }

            StateChanged?.Invoke();
            InvalidateVisual();
            return;
        }

        if (_activeItem != null)
        {
            var finished = _activeItem;
            _activeItem = null;

            if (finished is FreehandAnnotation freehand)
            {
                var tail = _stabilizer.FinishTail(releasePos, StabilizationMode);
                foreach (var pt in tail)
                {
                    freehand.AddPoint(pt, 0.78);
                }

                // GoodNotes-style Scribble-to-Erase: scratching back-and-forth over existing ink erases it
                if (!freehand.IsHighlighter && ScribbleToEraseEnabled && _items.Count > 0)
                {
                    var erased = ScribbleEraseDetector.DetectErasedItems(_rawPenPoints, _items, CurrentThickness);
                    if (erased.Count > 0)
                    {
                        foreach (var (_, erasedItem) in erased)
                        {
                            if (erasedItem is FreehandAnnotation fh)
                            {
                                _pendingRecognitionStrokes.Remove(fh);
                            }
                        }

                        if (_pendingRecognitionStrokes.Count == 0)
                        {
                            _recognitionTimer.Stop();
                        }

                        _history.PushAndExecute(new EraseAnnotationsAction(erased), _items);
                        StateChanged?.Invoke();
                        ScribbleErased?.Invoke(erased.Count);
                        InvalidateVisual();
                        return;
                    }
                }

                if (freehand.Points.Count >= 3 && StabilizationMode != StabilizationMode.Off)
                {
                    var smoothed = StrokeStabilizer.SmoothCompletedStroke(
                        freehand.Points,
                        freehand.WidthFactors,
                        StabilizationMode);
                    freehand.ReplaceWithSmoothed(smoothed);
                }

                freehand.FinalizeStroke();
            }
            else
            {
                _stabilizer.Reset();
            }

            bool shouldCommit = finished switch
            {
                FreehandAnnotation fh => fh.Points.Count > 0,
                LineAnnotation line => (line.End - line.Start).Length >= 2.0,
                RectangleAnnotation rect => Math.Abs(rect.End.X - rect.Start.X) >= 2.0 || Math.Abs(rect.End.Y - rect.Start.Y) >= 2.0,
                EllipseAnnotation ell => Math.Abs(ell.End.X - ell.Start.X) >= 2.0 || Math.Abs(ell.End.Y - ell.Start.Y) >= 2.0,
                _ => true
            };

            if (shouldCommit)
            {
                _history.PushAndExecute(new AddAnnotationAction(finished), _items);
                if (HandwritingToTextEnabled && finished is FreehandAnnotation penStroke && !penStroke.IsHighlighter)
                {
                    _pendingRecognitionStrokes.Add(penStroke);
                    _recognitionTimer.Stop();
                    _recognitionTimer.Start();
                }

                StateChanged?.Invoke();
            }

            InvalidateVisual();
        }
    }

    private void OnHoldSnapTimerTick(object? sender, EventArgs e)
    {
        _holdSnapTimer.Stop();

        if (!_isDrawing || !AutoShapeEnabled || _snappedResult != null) return;
        if (_activeItem is not FreehandAnnotation activeFreehand || activeFreehand.IsHighlighter) return;
        if (_rawPenPoints.Count < 4) return;

        var prevItem = _items.Count > 0 ? _items[^1] : null;
        var recognition = ShapeRecognizer.TryRecognize(_rawPenPoints, CurrentColor, CurrentThickness, prevItem);
        if (recognition == null) return;

        // Preserve finalized smoothed raw stroke in case user hits Ctrl+Z after snap
        if (activeFreehand.Points.Count >= 3 && StabilizationMode != StabilizationMode.Off)
        {
            var smoothed = StrokeStabilizer.SmoothCompletedStroke(
                activeFreehand.Points,
                activeFreehand.WidthFactors,
                StabilizationMode);
            activeFreehand.ReplaceWithSmoothed(smoothed);
        }
        activeFreehand.FinalizeStroke();

        _preSnapRawStroke = activeFreehand;
        _snappedResult = recognition;
        _activeItem = recognition.Shape;

        // Capture anchor metrics for live resize/re-aim while mouse button stays held
        if (recognition.Shape is RectangleAnnotation rect)
        {
            _snappedBaseRect = new Rect(rect.Start, rect.End);
            _snappedCenter = new Point(_snappedBaseRect.Left + _snappedBaseRect.Width * 0.5, _snappedBaseRect.Top + _snappedBaseRect.Height * 0.5);
            _snappedBaseRadius = Math.Max((_hoverPoint.GetValueOrDefault(_snappedCenter) - _snappedCenter).Length, 15.0);
        }
        else if (recognition.Shape is EllipseAnnotation ell)
        {
            _snappedBaseRect = new Rect(ell.Start, ell.End);
            _snappedCenter = new Point(_snappedBaseRect.Left + _snappedBaseRect.Width * 0.5, _snappedBaseRect.Top + _snappedBaseRect.Height * 0.5);
            _snappedBaseRadius = Math.Max((_hoverPoint.GetValueOrDefault(_snappedCenter) - _snappedCenter).Length, 15.0);
        }

        ShapeSnapped?.Invoke(recognition.Label);
        InvalidateVisual();
    }

    private void AdjustSnappedShapeLive(Point pos, bool constrain)
    {
        if (_activeItem is LineAnnotation line)
        {
            line.End = constrain ? SnapAngle(line.Start, pos) : pos;
        }
        else if (_activeItem is RectangleAnnotation rect)
        {
            double dist = Math.Max((pos - _snappedCenter).Length, 10.0);
            double scale = Math.Clamp(dist / _snappedBaseRadius, 0.25, 4.0);
            double hw = _snappedBaseRect.Width * 0.5 * scale;
            double hh = _snappedBaseRect.Height * 0.5 * scale;
            rect.Start = new Point(_snappedCenter.X - hw, _snappedCenter.Y - hh);
            rect.End = new Point(_snappedCenter.X + hw, _snappedCenter.Y + hh);
        }
        else if (_activeItem is EllipseAnnotation ell)
        {
            double dist = Math.Max((pos - _snappedCenter).Length, 10.0);
            double scale = Math.Clamp(dist / _snappedBaseRadius, 0.25, 4.0);
            double hw = _snappedBaseRect.Width * 0.5 * scale;
            double hh = _snappedBaseRect.Height * 0.5 * scale;
            ell.Start = new Point(_snappedCenter.X - hw, _snappedCenter.Y - hh);
            ell.End = new Point(_snappedCenter.X + hw, _snappedCenter.Y + hh);
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverPoint = null;
        if (CurrentTool is DrawingTool.Eraser or DrawingTool.Laser)
        {
            InvalidateVisual();
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        double delta = e.Delta > 0 ? 1.5 : -1.5;
        double next = Math.Clamp(Math.Round((CurrentThickness + delta) * 2.0) / 2.0, 2.0, 24.0);
        if (Math.Abs(next - CurrentThickness) > 0.01)
        {
            CurrentThickness = next;
            RefreshActiveTextStyle();
            BrushSizeChanged?.Invoke(CurrentThickness);
            InvalidateVisual();
        }
    }

    private void EraseAt(Point pos)
    {
        double eraserRadius = Math.Max(CurrentThickness * 2.2, 12.0);
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            if (_items[i].HitTest(pos, eraserRadius))
            {
                _erasedInCurrentGesture.Add((i, _items[i]));
                _items.RemoveAt(i);
            }
        }
    }

    private void EnsureLaserLoopRunning()
    {
        if (_laserLoopRunning) return;
        _laserLoopRunning = true;
        CompositionTarget.Rendering += OnLaserFrame;
    }

    private void StopLaserLoop()
    {
        if (!_laserLoopRunning) return;
        _laserLoopRunning = false;
        CompositionTarget.Rendering -= OnLaserFrame;
    }

    private void OnLaserFrame(object? sender, EventArgs e)
    {
        long nowMs = _clock.ElapsedMilliseconds;
        for (int i = _laserStrokes.Count - 1; i >= 0; i--)
        {
            if (_laserStrokes[i].PruneExpired(nowMs) && _laserStrokes[i] != _activeLaser)
            {
                _laserStrokes.RemoveAt(i);
            }
        }

        InvalidateVisual();

        if (_laserStrokes.Count == 0 && _activeLaser == null)
        {
            StopLaserLoop();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        Brush bg = BoardMode switch
        {
            BoardMode.Whiteboard => WhiteboardBrush,
            BoardMode.Blackboard => BlackboardBrush,
            _ => HitTestTransparentBrush
        };
        dc.DrawRectangle(bg, null, new Rect(0, 0, ActualWidth, ActualHeight));

        double dpiScale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var hiddenBySnap = _snappedResult?.ReplacedPreviousItem;

        foreach (var item in _items)
        {
            if (ReferenceEquals(item, hiddenBySnap)) continue;
            item.Render(dc, dpiScale);
        }

        _activeItem?.Render(dc, dpiScale);

        // Subtle dashed bounding box around strokes queued for live Handwriting-to-Text conversion
        if (_pendingRecognitionStrokes.Count > 0)
        {
            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            bool any = false;
            foreach (var s in _pendingRecognitionStrokes)
            {
                foreach (var pt in s.Points)
                {
                    any = true;
                    if (pt.X < minX) minX = pt.X;
                    if (pt.Y < minY) minY = pt.Y;
                    if (pt.X > maxX) maxX = pt.X;
                    if (pt.Y > maxY) maxY = pt.Y;
                }
            }

            if (any)
            {
                var box = new Rect(new Point(minX - 8, minY - 8), new Point(maxX + 8, maxY + 8));
                var queuePen = new Pen(new SolidColorBrush(Color.FromArgb(140, 59, 130, 246)), 1.4)
                {
                    DashStyle = DashStyles.Dash
                };
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(18, 59, 130, 246)), queuePen, box, 6, 6);
            }
        }

        // Subtle lazy-brush tether guide while writing in Strong stabilization mode
        if (_isDrawing
            && _snappedResult == null
            && StabilizationMode == StabilizationMode.Strong
            && CurrentTool is DrawingTool.Pen or DrawingTool.Highlighter
            && _stabilizer.IsActive
            && _hoverPoint.HasValue)
        {
            Point nib = _stabilizer.CurrentPenPosition;
            Point cursor = _hoverPoint.Value;
            if ((cursor - nib).Length > 3.0)
            {
                var tetherPen = new Pen(new SolidColorBrush(Color.FromArgb(140, 168, 85, 247)), 1.3)
                {
                    DashStyle = DashStyles.Dash
                };
                dc.DrawLine(tetherPen, nib, cursor);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)), null, nib, 2.5, 2.5);
            }
        }

        if (_laserStrokes.Count > 0)
        {
            long nowMs = _clock.ElapsedMilliseconds;
            foreach (var laser in _laserStrokes)
            {
                laser.Render(dc, nowMs);
            }
        }

        if (_hoverPoint.HasValue && _activeTextBox == null)
        {
            if (CurrentTool == DrawingTool.Eraser)
            {
                double r = Math.Max(CurrentThickness * 2.2, 12.0);
                var fill = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
                var outerPen = new Pen(new SolidColorBrush(Color.FromArgb(200, 20, 20, 20)), 2.0);
                var innerPen = new Pen(new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)), 1.2);
                dc.DrawEllipse(fill, outerPen, _hoverPoint.Value, r, r);
                dc.DrawEllipse(null, innerPen, _hoverPoint.Value, r - 1.0, r - 1.0);
            }
            else if (CurrentTool == DrawingTool.Laser)
            {
                var glow = new SolidColorBrush(Color.FromArgb(95, CurrentColor.R, CurrentColor.G, CurrentColor.B));
                var mid = new SolidColorBrush(Color.FromArgb(220, CurrentColor.R, CurrentColor.G, CurrentColor.B));
                var core = new SolidColorBrush(Colors.White);
                dc.DrawEllipse(glow, null, _hoverPoint.Value, 11, 11);
                dc.DrawEllipse(mid, null, _hoverPoint.Value, 5.5, 5.5);
                dc.DrawEllipse(core, null, _hoverPoint.Value, 2.5, 2.5);
            }
        }
    }

    private static Point SnapAngle(Point start, Point end)
    {
        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 1e-4) return end;

        double angle = Math.Atan2(dy, dx);
        double snapped = Math.Round(angle / (Math.PI / 4.0)) * (Math.PI / 4.0);
        return new Point(start.X + Math.Cos(snapped) * dist, start.Y + Math.Sin(snapped) * dist);
    }

    private static Point SnapSquare(Point start, Point end)
    {
        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double size = Math.Max(Math.Abs(dx), Math.Abs(dy));
        return new Point(
            start.X + Math.Sign(dx == 0 ? 1 : dx) * size,
            start.Y + Math.Sign(dy == 0 ? 1 : dy) * size);
    }

    private static bool IsDescendantOf(DependencyObject child, DependencyObject ancestor)
    {
        DependencyObject? current = child;
        while (current != null)
        {
            if (ReferenceEquals(current, ancestor)) return true;
            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }
}
