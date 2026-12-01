using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Screenwriter.Models;

public abstract class AnnotationItem
{
    public Color Color { get; init; }
    public double Thickness { get; init; }

    public abstract void Render(DrawingContext dc, double dpiScale);
    public abstract bool HitTest(Point point, double tolerance);

    protected static double DistancePointToSegment(Point p, Point a, Point b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-6)
        {
            return (p - a).Length;
        }

        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0.0, 1.0);
        var proj = new Point(a.X + t * dx, a.Y + t * dy);
        return (p - proj).Length;
    }
}

public sealed class FreehandAnnotation : AnnotationItem
{
    public List<Point> Points { get; } = [];
    public List<double> WidthFactors { get; } = [];
    public bool IsHighlighter { get; init; }
    public bool UseVariableWidth { get; set; }

    private StreamGeometry? _cachedStrokeGeometry;
    private StreamGeometry? _cachedRibbonGeometry;
    private Pen? _cachedPen;
    private SolidColorBrush? _cachedFillBrush;

    public double EffectiveThickness => IsHighlighter ? Math.Max(Thickness * 3.8, 16.0) : Thickness;

    public void AddPoint(Point pt, double widthFactor = 1.0)
    {
        if (Points.Count > 0 && (Points[^1] - pt).LengthSquared < 1.8)
        {
            return;
        }

        Points.Add(pt);
        WidthFactors.Add(widthFactor);
        _cachedStrokeGeometry = null;
        _cachedRibbonGeometry = null;
    }

    public void ReplaceWithSmoothed(IReadOnlyList<(Point Point, double WidthFactor)> smoothed)
    {
        Points.Clear();
        WidthFactors.Clear();
        foreach (var (pt, wf) in smoothed)
        {
            Points.Add(pt);
            WidthFactors.Add(wf);
        }

        _cachedStrokeGeometry = null;
        _cachedRibbonGeometry = null;
    }

    public void FinalizeStroke()
    {
        if (UseVariableWidth && !IsHighlighter && Points.Count >= 2)
        {
            _cachedRibbonGeometry = BuildRibbonGeometry();
            _cachedRibbonGeometry?.Freeze();
        }
        else
        {
            _cachedStrokeGeometry = BuildStrokeGeometry();
            _cachedStrokeGeometry?.Freeze();
        }
    }

    private Pen GetPen()
    {
        if (_cachedPen != null) return _cachedPen;

        Color drawColor = IsHighlighter
            ? Color.FromArgb(95, Color.R, Color.G, Color.B)
            : Color;

        var brush = new SolidColorBrush(drawColor);
        brush.Freeze();

        var pen = new Pen(brush, EffectiveThickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        _cachedPen = pen;
        return pen;
    }

    private SolidColorBrush GetFillBrush()
    {
        if (_cachedFillBrush != null) return _cachedFillBrush;

        Color drawColor = IsHighlighter
            ? Color.FromArgb(95, Color.R, Color.G, Color.B)
            : Color;

        var brush = new SolidColorBrush(drawColor);
        brush.Freeze();
        _cachedFillBrush = brush;
        return brush;
    }

    private StreamGeometry? BuildStrokeGeometry()
    {
        if (Points.Count < 2) return null;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(Points[0], isFilled: false, isClosed: false);
            if (Points.Count == 2)
            {
                ctx.LineTo(Points[1], isStroked: true, isSmoothJoin: true);
            }
            else
            {
                for (int i = 1; i < Points.Count - 1; i++)
                {
                    var mid = new Point(
                        (Points[i].X + Points[i + 1].X) * 0.5,
                        (Points[i].Y + Points[i + 1].Y) * 0.5);
                    ctx.QuadraticBezierTo(Points[i], mid, isStroked: true, isSmoothJoin: true);
                }

                ctx.LineTo(Points[^1], isStroked: true, isSmoothJoin: true);
            }
        }

        return geometry;
    }

    private StreamGeometry? BuildRibbonGeometry()
    {
        if (Points.Count < 2) return null;

        // Smooth width factors gently so transitions are silky
        int n = Points.Count;
        var radii = new double[n];
        for (int i = 0; i < n; i++)
        {
            double wf = i < WidthFactors.Count ? WidthFactors[i] : 1.0;
            if (i > 0 && i < n - 1)
            {
                double prev = i - 1 < WidthFactors.Count ? WidthFactors[i - 1] : wf;
                double next = i + 1 < WidthFactors.Count ? WidthFactors[i + 1] : wf;
                wf = prev * 0.25 + wf * 0.5 + next * 0.25;
            }

            radii[i] = Math.Max(0.75, EffectiveThickness * 0.5 * wf);
        }

        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = geometry.Open())
        {
            for (int i = 0; i < n; i++)
            {
                DrawFilledDisk(ctx, Points[i], radii[i]);

                if (i < n - 1)
                {
                    Point a = Points[i];
                    Point b = Points[i + 1];
                    Vector d = b - a;
                    double len = d.Length;
                    if (len < 0.25) continue;

                    var perp = new Vector(-d.Y / len, d.X / len);
                    double ra = radii[i];
                    double rb = radii[i + 1];

                    Point aL = a + perp * ra;
                    Point bL = b + perp * rb;
                    Point bR = b - perp * rb;
                    Point aR = a - perp * ra;

                    // Clockwise winding in Y-down screen coordinates matches DrawFilledDisk (SweepDirection.Clockwise)
                    // so FillRule.Nonzero always sums positively with zero self-cancellation holes.
                    ctx.BeginFigure(aR, isFilled: true, isClosed: true);
                    ctx.LineTo(bR, isStroked: false, isSmoothJoin: false);
                    ctx.LineTo(bL, isStroked: false, isSmoothJoin: false);
                    ctx.LineTo(aL, isStroked: false, isSmoothJoin: false);
                }
            }
        }

        return geometry;
    }

    private static void DrawFilledDisk(StreamGeometryContext ctx, Point center, double r)
    {
        var left = new Point(center.X - r, center.Y);
        var right = new Point(center.X + r, center.Y);
        var size = new Size(r, r);

        ctx.BeginFigure(left, isFilled: true, isClosed: true);
        ctx.ArcTo(right, size, 0, isLargeArc: false, SweepDirection.Clockwise, isStroked: false, isSmoothJoin: false);
        ctx.ArcTo(left, size, 0, isLargeArc: false, SweepDirection.Clockwise, isStroked: false, isSmoothJoin: false);
    }

    public override void Render(DrawingContext dc, double dpiScale)
    {
        if (Points.Count == 0) return;

        if (Points.Count == 1)
        {
            double r = EffectiveThickness * 0.5;
            dc.DrawEllipse(GetFillBrush(), null, Points[0], r, r);
            return;
        }

        if (UseVariableWidth && !IsHighlighter)
        {
            var ribbon = _cachedRibbonGeometry ?? BuildRibbonGeometry();
            if (ribbon != null)
            {
                dc.DrawGeometry(GetFillBrush(), null, ribbon);
                return;
            }
        }

        var geometry = _cachedStrokeGeometry ?? BuildStrokeGeometry();
        if (geometry != null)
        {
            dc.DrawGeometry(null, GetPen(), geometry);
        }
    }

    public override bool HitTest(Point point, double tolerance)
    {
        double hitDist = tolerance + EffectiveThickness * 0.5;
        if (Points.Count == 0) return false;
        if (Points.Count == 1) return (point - Points[0]).Length <= hitDist;

        for (int i = 0; i < Points.Count - 1; i++)
        {
            if (DistancePointToSegment(point, Points[i], Points[i + 1]) <= hitDist)
            {
                return true;
            }
        }

        return false;
    }
}

public sealed class LineAnnotation : AnnotationItem
{
    public Point Start { get; set; }
    public Point End { get; set; }
    public bool HasArrowhead { get; init; }

    public override void Render(DrawingContext dc, double dpiScale)
    {
        var brush = new SolidColorBrush(Color);
        brush.Freeze();

        var pen = new Pen(brush, Thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();

        Vector dir = End - Start;
        double length = dir.Length;

        if (!HasArrowhead || length < 1.0)
        {
            dc.DrawLine(pen, Start, End);
            return;
        }

        dir /= length;
        double headLength = Math.Clamp(Thickness * 4.2, 14.0, 42.0);
        headLength = Math.Min(headLength, length * 0.65);
        double headWidth = headLength * 0.62;

        Point shaftEnd = End - dir * (headLength * 0.72);
        dc.DrawLine(pen, Start, shaftEnd);

        var perp = new Vector(-dir.Y, dir.X);
        Point baseCenter = End - dir * headLength;
        Point leftWing = baseCenter + perp * (headWidth * 0.5);
        Point rightWing = baseCenter - perp * (headWidth * 0.5);

        var headGeometry = new StreamGeometry();
        using (var ctx = headGeometry.Open())
        {
            ctx.BeginFigure(End, isFilled: true, isClosed: true);
            ctx.LineTo(leftWing, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(rightWing, isStroked: false, isSmoothJoin: false);
        }
        headGeometry.Freeze();
        dc.DrawGeometry(brush, null, headGeometry);
    }

    public override bool HitTest(Point point, double tolerance)
    {
        return DistancePointToSegment(point, Start, End) <= tolerance + Thickness * 0.5 + (HasArrowhead ? 4.0 : 0.0);
    }
}

public sealed class RectangleAnnotation : AnnotationItem
{
    public Point Start { get; set; }
    public Point End { get; set; }

    private Rect GetRect() => new(Start, End);

    public override void Render(DrawingContext dc, double dpiScale)
    {
        var rect = GetRect();
        if (rect.Width < 0.5 && rect.Height < 0.5) return;

        var brush = new SolidColorBrush(Color);
        brush.Freeze();

        var pen = new Pen(brush, Thickness)
        {
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();

        dc.DrawRoundedRectangle(null, pen, rect, 2.0, 2.0);
    }

    public override bool HitTest(Point point, double tolerance)
    {
        var r = GetRect();
        double hitDist = tolerance + Thickness * 0.5;
        var tl = r.TopLeft;
        var tr = r.TopRight;
        var br = r.BottomRight;
        var bl = r.BottomLeft;

        return DistancePointToSegment(point, tl, tr) <= hitDist
            || DistancePointToSegment(point, tr, br) <= hitDist
            || DistancePointToSegment(point, br, bl) <= hitDist
            || DistancePointToSegment(point, bl, tl) <= hitDist;
    }
}

public sealed class EllipseAnnotation : AnnotationItem
{
    public Point Start { get; set; }
    public Point End { get; set; }

    private Rect GetRect() => new(Start, End);

    public override void Render(DrawingContext dc, double dpiScale)
    {
        var rect = GetRect();
        if (rect.Width < 0.5 && rect.Height < 0.5) return;

        var brush = new SolidColorBrush(Color);
        brush.Freeze();

        var pen = new Pen(brush, Thickness);
        pen.Freeze();

        var center = new Point(rect.Left + rect.Width * 0.5, rect.Top + rect.Height * 0.5);
        dc.DrawEllipse(null, pen, center, rect.Width * 0.5, rect.Height * 0.5);
    }

    public override bool HitTest(Point point, double tolerance)
    {
        var rect = GetRect();
        double rx = rect.Width * 0.5;
        double ry = rect.Height * 0.5;
        if (rx < 1.0 || ry < 1.0)
        {
            return (point - rect.TopLeft).Length <= tolerance + Thickness * 0.5;
        }

        double cx = rect.Left + rx;
        double cy = rect.Top + ry;
        double dx = point.X - cx;
        double dy = point.Y - cy;

        double norm = Math.Sqrt((dx * dx) / (rx * rx) + (dy * dy) / (ry * ry));
        if (norm < 1e-6) return Math.Min(rx, ry) <= tolerance + Thickness * 0.5;

        double distToEdge = Math.Abs(norm - 1.0) * Math.Min(rx, ry);
        return distToEdge <= tolerance + Thickness * 0.5 + 3.0;
    }
}

public sealed class TextAnnotation : AnnotationItem
{
    public Point Position { get; init; }
    public string Text { get; init; } = string.Empty;
    public double FontSize { get; init; } = 24.0;

    private Rect _lastBounds;

    private static readonly Typeface DefaultTypeface = new(
        new FontFamily("Segoe UI"),
        FontStyles.Normal,
        FontWeights.SemiBold,
        FontStretches.Normal);

    public override void Render(DrawingContext dc, double dpiScale)
    {
        if (string.IsNullOrWhiteSpace(Text)) return;

        double ppd = dpiScale <= 0 ? 1.0 : dpiScale;
        double luminance = 0.299 * Color.R + 0.587 * Color.G + 0.114 * Color.B;
        Color shadowColor = luminance < 75
            ? Color.FromArgb(145, 255, 255, 255)
            : Color.FromArgb(160, 0, 0, 0);

        var shadowBrush = new SolidColorBrush(shadowColor);
        shadowBrush.Freeze();
        var shadowFormatted = new FormattedText(
            Text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            DefaultTypeface,
            FontSize,
            shadowBrush,
            ppd);

        var textBrush = new SolidColorBrush(Color);
        textBrush.Freeze();
        var formatted = new FormattedText(
            Text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            DefaultTypeface,
            FontSize,
            textBrush,
            ppd);

        dc.DrawText(shadowFormatted, new Point(Position.X + 1.5, Position.Y + 1.5));
        dc.DrawText(formatted, Position);

        _lastBounds = new Rect(Position.X, Position.Y, formatted.WidthIncludingTrailingWhitespace, formatted.Height);
    }

    public override bool HitTest(Point point, double tolerance)
    {
        if (_lastBounds.IsEmpty || (_lastBounds.Width <= 0 && _lastBounds.Height <= 0))
        {
            return (point - Position).Length <= tolerance + FontSize;
        }

        var hitRect = _lastBounds;
        hitRect.Inflate(tolerance, tolerance);
        return hitRect.Contains(point);
    }
}
