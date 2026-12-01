using System.Windows;
using Screenwriter.Models;

namespace Screenwriter.Services;

/// <summary>
/// Real-time handwriting stabilizer combining an adaptive exponential moving average
/// (StreamLine) with a gentle pulled-string tether in Strong mode, plus post-stroke
/// corner-preserving simplification and smoothing.
/// </summary>
public sealed class StrokeStabilizer
{
    private Point _filteredPoint;
    private long _lastTimestampMs;
    private double _smoothedSpeed;
    private bool _hasStarted;

    public Point CurrentPenPosition => _filteredPoint;
    public bool IsActive => _hasStarted;

    public void Reset()
    {
        _hasStarted = false;
        _smoothedSpeed = 0;
        _lastTimestampMs = 0;
    }

    public (Point Position, double WidthFactor) Begin(Point rawPoint, long timestampMs)
    {
        _filteredPoint = rawPoint;
        _lastTimestampMs = timestampMs;
        _smoothedSpeed = 0;
        _hasStarted = true;
        return (rawPoint, 0.82);
    }

    public (Point Position, double WidthFactor, bool ShouldEmit) Update(
        Point rawPoint,
        long timestampMs,
        StabilizationMode mode)
    {
        if (!_hasStarted)
        {
            var start = Begin(rawPoint, timestampMs);
            return (start.Position, start.WidthFactor, true);
        }

        double dtMs = Math.Max(1.0, timestampMs - _lastTimestampMs);
        _lastTimestampMs = timestampMs;

        Point nextPoint;
        if (mode == StabilizationMode.Off)
        {
            nextPoint = rawPoint;
        }
        else if (mode == StabilizationMode.Smooth)
        {
            // Responsive EMA — eliminates mouse jitter without lagging small letters
            double dist = (rawPoint - _filteredPoint).Length;
            double alpha = Math.Clamp(0.42 + dist * 0.008, 0.42, 0.72);
            nextPoint = new Point(
                _filteredPoint.X + (rawPoint.X - _filteredPoint.X) * alpha,
                _filteredPoint.Y + (rawPoint.Y - _filteredPoint.Y) * alpha);
        }
        else
        {
            // Strong mode: pulled-string deadzone + silky EMA for calligraphy / neat mouse writing
            const double tetherRadius = 7.0;
            Vector delta = rawPoint - _filteredPoint;
            double dist = delta.Length;
            if (dist <= tetherRadius)
            {
                return (_filteredPoint, ComputeWidthFactor(_smoothedSpeed), false);
            }

            Point pulledTarget = rawPoint - (delta / dist) * tetherRadius;
            double alpha = Math.Clamp(0.26 + (dist - tetherRadius) * 0.006, 0.26, 0.58);
            nextPoint = new Point(
                _filteredPoint.X + (pulledTarget.X - _filteredPoint.X) * alpha,
                _filteredPoint.Y + (pulledTarget.Y - _filteredPoint.Y) * alpha);
        }

        double stepDist = (nextPoint - _filteredPoint).Length;
        double minStep = mode switch
        {
            StabilizationMode.Strong => 1.8,
            StabilizationMode.Smooth => 1.6,
            _ => 1.4
        };

        if (stepDist < minStep)
        {
            return (_filteredPoint, ComputeWidthFactor(_smoothedSpeed), false);
        }

        double instantSpeed = stepDist / dtMs; // px per ms
        _smoothedSpeed = _smoothedSpeed * 0.75 + instantSpeed * 0.25;
        _filteredPoint = nextPoint;

        return (_filteredPoint, ComputeWidthFactor(_smoothedSpeed), true);
    }

    public List<Point> FinishTail(Point releasePoint, StabilizationMode mode)
    {
        var tail = new List<Point>();
        if (!_hasStarted || mode == StabilizationMode.Off)
        {
            _hasStarted = false;
            return tail;
        }

        // Gently bridge a short tail toward the pointer release point so letters close cleanly
        Vector gap = releasePoint - _filteredPoint;
        double dist = gap.Length;
        double maxCatchup = mode == StabilizationMode.Strong ? 10.0 : 5.0;
        if (dist > 2.0 && dist <= 40.0)
        {
            double pull = Math.Min(dist * 0.45, maxCatchup);
            Point endPt = _filteredPoint + (gap / dist) * pull;
            tail.Add(endPt);
            _filteredPoint = endPt;
        }

        _hasStarted = false;
        return tail;
    }

    private static double ComputeWidthFactor(double speedPxPerMs)
    {
        // Subtle natural pen feel: slower strokes slightly fuller (1.10x), faster flicks slightly finer (0.76x)
        double t = Math.Clamp((speedPxPerMs - 0.15) / 1.45, 0.0, 1.0);
        return 1.10 - t * 0.34;
    }

    /// <summary>
    /// Post-stroke smoothing that simplifies micro-kinks via Ramer-Douglas-Peucker
    /// and applies corner-preserving Chaikin smoothing so sharp letter vertices (v, w, A) stay crisp.
    /// </summary>
    public static List<(Point Point, double WidthFactor)> SmoothCompletedStroke(
        IReadOnlyList<Point> points,
        IReadOnlyList<double> widthFactors,
        StabilizationMode mode)
    {
        int count = points.Count;
        var result = new List<(Point Point, double WidthFactor)>(count);
        for (int i = 0; i < count; i++)
        {
            double wf = i < widthFactors.Count ? widthFactors[i] : 1.0;
            result.Add((points[i], wf));
        }

        if (mode == StabilizationMode.Off || count < 4)
        {
            return ApplyEndTapers(result, mode != StabilizationMode.Off);
        }

        double epsilon = mode == StabilizationMode.Strong ? 1.35 : 0.75;
        var simplified = SimplifyRdp(result, epsilon);

        int passes = mode == StabilizationMode.Strong ? 2 : 1;
        var smoothed = simplified;
        for (int p = 0; p < passes; p++)
        {
            smoothed = ChaikinCornerPreserving(smoothed);
        }

        return ApplyEndTapers(smoothed, applyTaper: true);
    }

    private static List<(Point Point, double WidthFactor)> SimplifyRdp(
        List<(Point Point, double WidthFactor)> pts,
        double epsilon)
    {
        if (pts.Count <= 2) return pts;

        var keep = new bool[pts.Count];
        keep[0] = true;
        keep[^1] = true;

        var stack = new Stack<(int Start, int End)>();
        stack.Push((0, pts.Count - 1));

        while (stack.Count > 0)
        {
            var (start, end) = stack.Pop();
            double maxDist = 0;
            int maxIdx = -1;

            Point a = pts[start].Point;
            Point b = pts[end].Point;

            for (int i = start + 1; i < end; i++)
            {
                double d = PerpendicularDistance(pts[i].Point, a, b);
                if (d > maxDist)
                {
                    maxDist = d;
                    maxIdx = i;
                }
            }

            if (maxDist > epsilon && maxIdx != -1)
            {
                keep[maxIdx] = true;
                stack.Push((start, maxIdx));
                stack.Push((maxIdx, end));
            }
        }

        var output = new List<(Point Point, double WidthFactor)>(pts.Count);
        for (int i = 0; i < pts.Count; i++)
        {
            if (keep[i]) output.Add(pts[i]);
        }

        return output;
    }

    private static List<(Point Point, double WidthFactor)> ChaikinCornerPreserving(
        List<(Point Point, double WidthFactor)> pts)
    {
        if (pts.Count < 3) return pts;

        var output = new List<(Point Point, double WidthFactor)>(pts.Count * 2)
        {
            pts[0]
        };

        for (int i = 1; i < pts.Count - 1; i++)
        {
            Point prev = pts[i - 1].Point;
            Point curr = pts[i].Point;
            Point next = pts[i + 1].Point;

            Vector v1 = curr - prev;
            Vector v2 = next - curr;
            double len1 = v1.Length;
            double len2 = v2.Length;

            // Preserve sharp corners (turn angle > 65 degrees) so letters like M, W, V, Z stay sharp
            if (len1 > 1e-3 && len2 > 1e-3)
            {
                double cos = Math.Clamp((v1.X * v2.X + v1.Y * v2.Y) / (len1 * len2), -1.0, 1.0);
                if (cos < 0.42) // > ~65 deg turn
                {
                    output.Add(pts[i]);
                    continue;
                }
            }

            var q = new Point(prev.X * 0.25 + curr.X * 0.75, prev.Y * 0.25 + curr.Y * 0.75);
            double qw = pts[i - 1].WidthFactor * 0.25 + pts[i].WidthFactor * 0.75;

            var r = new Point(curr.X * 0.75 + next.X * 0.25, curr.Y * 0.75 + next.Y * 0.25);
            double rw = pts[i].WidthFactor * 0.75 + pts[i + 1].WidthFactor * 0.25;

            output.Add((q, qw));
            output.Add((r, rw));
        }

        output.Add(pts[^1]);
        return output;
    }

    private static List<(Point Point, double WidthFactor)> ApplyEndTapers(
        List<(Point Point, double WidthFactor)> pts,
        bool applyTaper)
    {
        if (!applyTaper || pts.Count < 4) return pts;

        int taperCount = Math.Min(3, pts.Count / 3);
        for (int i = 0; i < taperCount; i++)
        {
            double factor = 0.68 + 0.32 * ((i + 1.0) / (taperCount + 1.0));
            pts[i] = (pts[i].Point, pts[i].WidthFactor * factor);

            int tailIdx = pts.Count - 1 - i;
            pts[tailIdx] = (pts[tailIdx].Point, pts[tailIdx].WidthFactor * factor);
        }

        return pts;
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
