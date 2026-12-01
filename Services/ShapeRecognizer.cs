using System.Windows;
using System.Windows.Media;
using Screenwriter.Models;

namespace Screenwriter.Services;

public sealed record ShapeRecognitionResult(
    AnnotationItem Shape,
    string Label,
    AnnotationItem? ReplacedPreviousItem = null);

/// <summary>
/// Recognizes rough freehand strokes as crisp geometric shapes:
/// straight lines, single-stroke or two-stroke arrows, circles/ellipses, and squares/rectangles.
/// </summary>
public static class ShapeRecognizer
{
    public static ShapeRecognitionResult? TryRecognize(
        IReadOnlyList<Point> rawPoints,
        Color color,
        double thickness,
        AnnotationItem? previousItem = null)
    {
        if (rawPoints.Count < 4) return null;

        double totalLength = ComputePathLength(rawPoints);
        if (totalLength < 24.0) return null;

        // 1. Check two-stroke arrow: a small V/chevron drawn at an endpoint of an immediately preceding Line
        if (previousItem is LineAnnotation prevLine && !prevLine.HasArrowhead)
        {
            var twoStroke = TryRecognizeArrowheadForPreviousLine(rawPoints, totalLength, prevLine);
            if (twoStroke != null) return twoStroke;
        }

        // Resample to 64 evenly spaced points for scale-invariant geometric scoring
        var pts = Resample(rawPoints, 64);

        // 2. Check straight Line first (open stroke with high straightness)
        var lineResult = TryRecognizeLine(pts, totalLength, color, thickness);
        if (lineResult != null) return lineResult;

        // 3. Check single-stroke Arrow (straight shaft + compact reversal/hook near tip)
        var arrowResult = TryRecognizeSingleStrokeArrow(pts, totalLength, color, thickness);
        if (arrowResult != null) return arrowResult;

        // 4. Check closed shapes: Rectangle / Square vs Ellipse / Circle
        return TryRecognizeClosedShape(pts, totalLength, color, thickness);
    }

    private static ShapeRecognitionResult? TryRecognizeArrowheadForPreviousLine(
        IReadOnlyList<Point> rawPoints,
        double totalLength,
        LineAnnotation prevLine)
    {
        double shaftLen = (prevLine.End - prevLine.Start).Length;
        if (shaftLen < 25.0 || totalLength > shaftLen * 0.95) return null;

        double maxAllowedRadius = Math.Clamp(shaftLen * 0.32, 24.0, 90.0);

        // Check if all points of this stroke cluster near prevLine.End or prevLine.Start
        double maxDistToEnd = rawPoints.Max(p => (p - prevLine.End).Length);
        double maxDistToStart = rawPoints.Max(p => (p - prevLine.Start).Length);

        bool nearEnd = maxDistToEnd <= maxAllowedRadius && rawPoints.Any(p => (p - prevLine.End).Length <= 28.0);
        bool nearStart = maxDistToStart <= maxAllowedRadius && rawPoints.Any(p => (p - prevLine.Start).Length <= 28.0);

        if (!nearEnd && !nearStart) return null;

        // Must have a sharp turn (V shape) rather than just a straight extension
        double chord = (rawPoints[^1] - rawPoints[0]).Length;
        if (chord / totalLength > 0.85) return null;

        Point start = nearEnd ? prevLine.Start : prevLine.End;
        Point end = nearEnd ? prevLine.End : prevLine.Start;

        var arrow = new LineAnnotation
        {
            Color = prevLine.Color,
            Thickness = prevLine.Thickness,
            Start = start,
            End = end,
            HasArrowhead = true
        };

        return new ShapeRecognitionResult(arrow, "Arrow", prevLine);
    }

    private static ShapeRecognitionResult? TryRecognizeLine(
        List<Point> pts,
        double totalLength,
        Color color,
        double thickness)
    {
        Point start = pts[0];
        Point end = pts[^1];
        double chord = (end - start).Length;

        if (chord < 28.0) return null;
        double straightness = chord / totalLength;
        if (straightness < 0.89) return null;

        double maxDev = 0;
        for (int i = 1; i < pts.Count - 1; i++)
        {
            double dev = PerpendicularDistance(pts[i], start, end);
            if (dev > maxDev) maxDev = dev;
        }

        double allowedDev = Math.Max(chord * 0.085, 11.0);
        if (maxDev > allowedDev) return null;

        Point snappedEnd = SnapNearOrthogonal(start, end, toleranceDegrees: 7.0);

        var line = new LineAnnotation
        {
            Color = color,
            Thickness = thickness,
            Start = start,
            End = snappedEnd,
            HasArrowhead = false
        };

        return new ShapeRecognitionResult(line, "Line");
    }

    private static ShapeRecognitionResult? TryRecognizeSingleStrokeArrow(
        List<Point> pts,
        double totalLength,
        Color color,
        double thickness)
    {
        Point start = pts[0];

        // Find the farthest point from start (candidate arrow tip)
        int tipIdx = 0;
        double maxDist = 0;
        for (int i = 1; i < pts.Count; i++)
        {
            double d = (pts[i] - start).Length;
            if (d > maxDist)
            {
                maxDist = d;
                tipIdx = i;
            }
        }

        // Tip should occur in the back half of the stroke (leaving room for the arrowhead barb)
        double tipRatio = tipIdx / (double)(pts.Count - 1);
        if (tipRatio < 0.48 || tipRatio > 0.94 || maxDist < 38.0) return null;

        Point tip = pts[tipIdx];
        double shaftPathLen = 0;
        double maxShaftDev = 0;
        for (int i = 1; i <= tipIdx; i++)
        {
            shaftPathLen += (pts[i] - pts[i - 1]).Length;
            double dev = PerpendicularDistance(pts[i], start, tip);
            if (dev > maxShaftDev) maxShaftDev = dev;
        }

        if (shaftPathLen < 1e-3 || maxDist / shaftPathLen < 0.87) return null;
        if (maxShaftDev > Math.Max(maxDist * 0.09, 12.0)) return null;

        // Suffix after tip should form a compact arrowhead barb reversing back along shaft
        double barbLen = 0;
        double maxBarbRadius = 0;
        for (int i = tipIdx + 1; i < pts.Count; i++)
        {
            barbLen += (pts[i] - pts[i - 1]).Length;
            double r = (pts[i] - tip).Length;
            if (r > maxBarbRadius) maxBarbRadius = r;
        }

        if (barbLen < 12.0) return null;
        if (maxBarbRadius > Math.Max(maxDist * 0.48, 55.0)) return null;

        Vector shaftDir = tip - start;
        shaftDir.Normalize();

        // At least one point in the barb must pull noticeably backward relative to shaftDir
        double minForwardProj = double.MaxValue;
        double maxLateral = 0;
        for (int i = tipIdx + 1; i < pts.Count; i++)
        {
            Vector v = pts[i] - tip;
            double forward = v.X * shaftDir.X + v.Y * shaftDir.Y;
            double lateral = Math.Abs(-v.X * shaftDir.Y + v.Y * shaftDir.X);
            if (forward < minForwardProj) minForwardProj = forward;
            if (lateral > maxLateral) maxLateral = lateral;
        }

        if (minForwardProj > -7.0 || maxLateral < 4.0) return null;

        Point snappedTip = SnapNearOrthogonal(start, tip, toleranceDegrees: 7.0);
        var arrow = new LineAnnotation
        {
            Color = color,
            Thickness = thickness,
            Start = start,
            End = snappedTip,
            HasArrowhead = true
        };

        return new ShapeRecognitionResult(arrow, "Arrow");
    }

    private static ShapeRecognitionResult? TryRecognizeClosedShape(
        List<Point> pts,
        double totalLength,
        Color color,
        double thickness)
    {
        if (totalLength < 70.0) return null;

        double minX = double.MaxValue, maxX = double.MinValue;
        double minY = double.MaxValue, maxY = double.MinValue;
        foreach (var p in pts)
        {
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Y > maxY) maxY = p.Y;
        }

        double w = maxX - minX;
        double h = maxY - minY;
        if (w < 20.0 || h < 20.0) return null;

        double diag = Math.Sqrt(w * w + h * h);
        double closeDist = (pts[^1] - pts[0]).Length;

        // Also allow slight overshoot where the end passes near the start
        double minStartEndDist = closeDist;
        for (int i = pts.Count - 10; i < pts.Count; i++)
        {
            double d = (pts[i] - pts[0]).Length;
            if (d < minStartEndDist) minStartEndDist = d;
        }

        if (minStartEndDist > Math.Max(diag * 0.34, 42.0)) return null;

        // Ensure stroke actually loops around the center (>= 270 deg angular span)
        double cx = (minX + maxX) * 0.5;
        double cy = (minY + maxY) * 0.5;
        double rx = w * 0.5;
        double ry = h * 0.5;

        double angularCoverage = ComputeAngularCoverage(pts, cx, cy);
        if (angularCoverage < 4.5) return null; // ~258 degrees minimum

        // Score Ellipse fit: RMS normalized radial error
        double ellipseErrSqSum = 0;
        double maxEllipseErr = 0;
        foreach (var p in pts)
        {
            double nx = (p.X - cx) / rx;
            double ny = (p.Y - cy) / ry;
            double err = Math.Abs(Math.Sqrt(nx * nx + ny * ny) - 1.0);
            ellipseErrSqSum += err * err;
            if (err > maxEllipseErr) maxEllipseErr = err;
        }
        double ellipseRms = Math.Sqrt(ellipseErrSqSum / pts.Count);

        // Score Rectangle fit: RMS normalized distance to nearest of the 4 bounding box edges
        double avgHalfSide = (rx + ry) * 0.5;
        double rectErrSqSum = 0;
        double maxRectErr = 0;
        int[] edgeHits = new int[4];
        double edgeBand = Math.Max(avgHalfSide * 0.20, 8.0);

        foreach (var p in pts)
        {
            double dTop = Math.Abs(p.Y - minY);
            double dBot = Math.Abs(p.Y - maxY);
            double dLeft = Math.Abs(p.X - minX);
            double dRight = Math.Abs(p.X - maxX);

            double dMin = Math.Min(Math.Min(dTop, dBot), Math.Min(dLeft, dRight));
            double normErr = dMin / avgHalfSide;
            rectErrSqSum += normErr * normErr;
            if (normErr > maxRectErr) maxRectErr = normErr;

            if (dTop <= edgeBand) edgeHits[0]++;
            if (dBot <= edgeBand) edgeHits[1]++;
            if (dLeft <= edgeBand) edgeHits[2]++;
            if (dRight <= edgeBand) edgeHits[3]++;
        }
        double rectRms = Math.Sqrt(rectErrSqSum / pts.Count);

        // Count how many corners have stroke points nearby (distinguishes Rectangles from Ellipses cleanly)
        Point[] corners =
        [
            new(minX, minY),
            new(maxX, minY),
            new(maxX, maxY),
            new(minX, maxY)
        ];
        double cornerThreshold = Math.Max(Math.Min(w, h) * 0.24, 14.0);
        int cornersVisited = 0;
        foreach (var corner in corners)
        {
            if (pts.Any(p => (p - corner).Length <= cornerThreshold))
            {
                cornersVisited++;
            }
        }

        bool validRect = rectRms <= 0.145
            && maxRectErr <= 0.36
            && edgeHits.All(c => c >= 3)
            && cornersVisited >= 3;

        bool validEllipse = ellipseRms <= 0.175
            && maxEllipseErr <= 0.42;

        if (!validRect && !validEllipse) return null;

        // Decide winner when both thresholds pass
        bool chooseRect = validRect && (!validEllipse || (rectRms < ellipseRms * 0.92 && cornersVisited >= 3));

        double aspect = Math.Min(w, h) / Math.Max(w, h);
        if (chooseRect)
        {
            Point startPt = new(minX, minY);
            Point endPt = new(maxX, maxY);
            string label = "Rectangle";

            if (aspect >= 0.85)
            {
                double half = (w + h) * 0.25;
                startPt = new Point(cx - half, cy - half);
                endPt = new Point(cx + half, cy + half);
                label = "Square";
            }

            return new ShapeRecognitionResult(
                new RectangleAnnotation
                {
                    Color = color,
                    Thickness = thickness,
                    Start = startPt,
                    End = endPt
                },
                label);
        }
        else
        {
            Point startPt = new(minX, minY);
            Point endPt = new(maxX, maxY);
            string label = "Ellipse";

            if (aspect >= 0.82)
            {
                double r = (rx + ry) * 0.5;
                startPt = new Point(cx - r, cy - r);
                endPt = new Point(cx + r, cy + r);
                label = "Circle";
            }

            return new ShapeRecognitionResult(
                new EllipseAnnotation
                {
                    Color = color,
                    Thickness = thickness,
                    Start = startPt,
                    End = endPt
                },
                label);
        }
    }

    private static double ComputeAngularCoverage(List<Point> pts, double cx, double cy)
    {
        const int bins = 24;
        var covered = new bool[bins];
        foreach (var p in pts)
        {
            double angle = Math.Atan2(p.Y - cy, p.X - cx);
            if (angle < 0) angle += Math.PI * 2.0;
            int bin = Math.Clamp((int)(angle / (Math.PI * 2.0) * bins), 0, bins - 1);
            covered[bin] = true;
        }

        int hitCount = covered.Count(b => b);
        return (hitCount / (double)bins) * Math.PI * 2.0;
    }

    private static Point SnapNearOrthogonal(Point start, Point end, double toleranceDegrees)
    {
        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double angleDeg = Math.Atan2(dy, dx) * (180.0 / Math.PI);
        double nearest90 = Math.Round(angleDeg / 90.0) * 90.0;

        if (Math.Abs(angleDeg - nearest90) <= toleranceDegrees)
        {
            double len = Math.Sqrt(dx * dx + dy * dy);
            double rad = nearest90 * (Math.PI / 180.0);
            return new Point(start.X + Math.Cos(rad) * len, start.Y + Math.Sin(rad) * len);
        }

        return end;
    }

    private static double ComputePathLength(IReadOnlyList<Point> pts)
    {
        double len = 0;
        for (int i = 1; i < pts.Count; i++)
        {
            len += (pts[i] - pts[i - 1]).Length;
        }

        return len;
    }

    private static List<Point> Resample(IReadOnlyList<Point> source, int targetCount)
    {
        double totalLen = ComputePathLength(source);
        if (totalLen < 1e-6) return [.. source];

        double interval = totalLen / (targetCount - 1);
        var result = new List<Point>(targetCount) { source[0] };

        double accum = 0;
        Point prev = source[0];

        for (int i = 1; i < source.Count; i++)
        {
            Point curr = source[i];
            double segLen = (curr - prev).Length;
            if (segLen < 1e-6) continue;

            while (accum + segLen >= interval && result.Count < targetCount)
            {
                double t = (interval - accum) / segLen;
                Point interp = new(prev.X + t * (curr.X - prev.X), prev.Y + t * (curr.Y - prev.Y));
                result.Add(interp);
                prev = interp;
                segLen = (curr - prev).Length;
                accum = 0;
            }

            accum += segLen;
            prev = curr;
        }

        while (result.Count < targetCount)
        {
            result.Add(source[^1]);
        }

        return result;
    }

    private static double PerpendicularDistance(Point p, Point a, Point b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-6) return (p - a).Length;

        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0.0, 1.0);
        var proj = new Point(a.X + t * dx, a.Y + t * dy);
        return (p - proj).Length;
    }
}
