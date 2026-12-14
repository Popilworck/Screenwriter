using System.Windows;
using Screenwriter.Models;

namespace Screenwriter.Services;

/// <summary>
/// Detects GoodNotes-style scribble-to-erase gestures (rapid back-and-forth or tight zig-zag
/// scratches drawn over existing annotations) using 2D principal-axis projection.
/// Never triggers in empty space so doodling remains untouched.
/// </summary>
public static class ScribbleEraseDetector
{
    public static List<(int Index, AnnotationItem Item)> DetectErasedItems(
        IReadOnlyList<Point> rawPoints,
        IReadOnlyList<AnnotationItem> existingItems,
        double penThickness)
    {
        var empty = new List<(int Index, AnnotationItem Item)>();
        if (rawPoints.Count < 6 || existingItems.Count == 0)
        {
            return empty;
        }

        if (!IsScribbleGesture(rawPoints))
        {
            return empty;
        }

        // Sample densely along the scribble path so fast strokes never skip thin lines
        var samples = SampleAlongPath(rawPoints, stepPx: 6.0);
        double tolerance = Math.Max(penThickness * 1.6, 10.0);

        var erased = new List<(int Index, AnnotationItem Item)>();
        for (int i = 0; i < existingItems.Count; i++)
        {
            var item = existingItems[i];
            bool hit = false;
            foreach (var pt in samples)
            {
                if (item.HitTest(pt, tolerance))
                {
                    hit = true;
                    break;
                }
            }

            if (hit)
            {
                erased.Add((i, item));
            }
        }

        return erased;
    }

    public static bool IsScribbleGesture(IReadOnlyList<Point> points)
    {
        if (points.Count < 6) return false;

        double totalLength = 0;
        double minX = double.MaxValue, maxX = double.MinValue;
        double minY = double.MaxValue, maxY = double.MinValue;
        double sumX = 0, sumY = 0;

        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            sumX += p.X;
            sumY += p.Y;
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Y > maxY) maxY = p.Y;
            if (i > 0)
            {
                totalLength += (p - points[i - 1]).Length;
            }
        }

        double w = maxX - minX;
        double h = maxY - minY;
        double diag = Math.Sqrt(w * w + h * h);

        // Must be a meaningful gesture, not a tiny jitter dot
        if (diag < 18.0 || totalLength < 75.0) return false;

        double density = totalLength / diag;
        if (density < 2.15) return false;

        // Reject round / smoothly looped shapes (like 'o', '0', double-looped 'o', '8', 'e'):
        // True scribbles have sharp hairpin direction reversals and alternating turns,
        // whereas round letters curve smoothly in a consistent loop direction.
        var (sharpHairpins, windingConsistency) = AnalyzeTurnSharpness(points);
        if (sharpHairpins < 3 || windingConsistency > 0.58)
        {
            return false;
        }

        // Compute 2D PCA principal axis so horizontal, vertical, and diagonal scribbles all work identically
        double meanX = sumX / points.Count;
        double meanY = sumY / points.Count;
        double sxx = 0, syy = 0, sxy = 0;
        foreach (var p in points)
        {
            double dx = p.X - meanX;
            double dy = p.Y - meanY;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }

        double theta = 0.5 * Math.Atan2(2.0 * sxy, sxx - syy);
        double ux = Math.Cos(theta);
        double uy = Math.Sin(theta);
        double vx = -uy;
        double vy = ux;

        // Project onto major axis u and minor axis v
        var uProj = new double[points.Count];
        var vProj = new double[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            double dx = points[i].X - meanX;
            double dy = points[i].Y - meanY;
            uProj[i] = dx * ux + dy * uy;
            vProj[i] = dx * vx + dy * vy;
        }

        // Pattern A: Rapid back-and-forth scratch along the principal axis (>= 3 reversals / 4 legs)
        int revU = CountReversals(uProj, minLegAmplitude: Math.Clamp(diag * 0.14, 10.0, 22.0));
        if (revU >= 3 && density >= 2.25)
        {
            return true;
        }

        // Pattern B: Tight sawtooth / zig-zag scratch across a word along the minor axis (>= 6 reversals / 7+ rapid legs)
        // Keeping threshold at >= 6 avoids false positives on handwritten 'm' (5 vertical reversals) or 'w' (3).
        int revV = CountReversals(vProj, minLegAmplitude: Math.Clamp(Math.Min(w, h) * 0.25, 8.0, 18.0));
        if (revV >= 6 && density >= 2.65)
        {
            return true;
        }

        return false;
    }

    private static int CountReversals(double[] values, double minLegAmplitude)
    {
        if (values.Length < 3) return 0;

        int reversals = 0;
        int direction = 0; // +1 increasing, -1 decreasing
        double extreme = values[0];

        for (int i = 1; i < values.Length; i++)
        {
            double v = values[i];
            if (direction == 0)
            {
                if (v - extreme >= minLegAmplitude)
                {
                    direction = 1;
                    extreme = v;
                }
                else if (extreme - v >= minLegAmplitude)
                {
                    direction = -1;
                    extreme = v;
                }
            }
            else if (direction == 1)
            {
                if (v > extreme)
                {
                    extreme = v;
                }
                else if (extreme - v >= minLegAmplitude)
                {
                    reversals++;
                    direction = -1;
                    extreme = v;
                }
            }
            else // direction == -1
            {
                if (v < extreme)
                {
                    extreme = v;
                }
                else if (v - extreme >= minLegAmplitude)
                {
                    reversals++;
                    direction = 1;
                    extreme = v;
                }
            }
        }

        return reversals;
    }

    /// <summary>
    /// Measures how many sharp hairpin turns (~120°+) occur along the stroke and how consistently
    /// the stroke curves in one rotational direction (1.0 = pure circle/loop, ~0.0 = alternating zig-zag).
    /// </summary>
    private static (int SharpHairpins, double WindingConsistency) AnalyzeTurnSharpness(IReadOnlyList<Point> points)
    {
        var sampled = SampleAlongPath(points, stepPx: 8.0);
        if (sampled.Count < 4) return (0, 1.0);

        // Build unit tangent vectors for each resampled segment
        var dirs = new List<Vector>(sampled.Count - 1);
        for (int i = 1; i < sampled.Count; i++)
        {
            Vector v = sampled[i] - sampled[i - 1];
            double len = v.Length;
            if (len > 1e-3)
            {
                dirs.Add(v / len);
            }
        }

        if (dirs.Count < 3) return (0, 1.0);

        double signedSum = 0;
        double absSum = 0;
        for (int i = 1; i < dirs.Count; i++)
        {
            double cross = dirs[i - 1].X * dirs[i].Y - dirs[i - 1].Y * dirs[i].X;
            double dot = Math.Clamp(dirs[i - 1].X * dirs[i].X + dirs[i - 1].Y * dirs[i].Y, -1.0, 1.0);
            double angle = Math.Atan2(cross, dot);
            signedSum += angle;
            absSum += Math.Abs(angle);
        }

        double windingConsistency = absSum > 1e-3 ? Math.Abs(signedSum) / absSum : 1.0;

        // Count distinct sharp hairpin reversals (dot product <= -0.45 => >= ~117 deg turn)
        // Check both 1-step (tight sharp tip) and 2-step (slightly rounded fast scribble tip)
        int hairpins = 0;
        int cooldown = 0;
        for (int i = 1; i < dirs.Count; i++)
        {
            if (cooldown > 0)
            {
                cooldown--;
                continue;
            }

            double dot1 = dirs[i - 1].X * dirs[i].X + dirs[i - 1].Y * dirs[i].Y;
            double dot2 = (i + 1 < dirs.Count)
                ? dirs[i - 1].X * dirs[i + 1].X + dirs[i - 1].Y * dirs[i + 1].Y
                : 1.0;

            if (dot1 <= -0.45 || dot2 <= -0.58)
            {
                hairpins++;
                cooldown = 2; // prevent double-counting the same corner
            }
        }

        return (hairpins, windingConsistency);
    }

    private static List<Point> SampleAlongPath(IReadOnlyList<Point> points, double stepPx)
    {
        var samples = new List<Point>(points.Count * 2) { points[0] };
        for (int i = 1; i < points.Count; i++)
        {
            Point a = points[i - 1];
            Point b = points[i];
            double dist = (b - a).Length;
            if (dist <= stepPx)
            {
                samples.Add(b);
                continue;
            }

            int steps = (int)Math.Ceiling(dist / stepPx);
            for (int s = 1; s <= steps; s++)
            {
                double t = s / (double)steps;
                samples.Add(new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t));
            }
        }

        return samples;
    }
}
