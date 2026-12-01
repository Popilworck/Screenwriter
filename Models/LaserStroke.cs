using System.Windows;
using System.Windows.Media;

namespace Screenwriter.Models;

public readonly record struct LaserPoint(Point Position, long TimestampMs);

public sealed class LaserStroke
{
    public const long LifetimeMs = 1700;

    public Color Color { get; init; }
    public double Thickness { get; init; }
    public List<LaserPoint> Points { get; } = [];

    public void AddPoint(Point pt, long nowMs)
    {
        if (Points.Count > 0 && (Points[^1].Position - pt).LengthSquared < 2.0)
        {
            return;
        }

        Points.Add(new LaserPoint(pt, nowMs));
    }

    public bool PruneExpired(long nowMs)
    {
        int removeCount = 0;
        while (removeCount < Points.Count && nowMs - Points[removeCount].TimestampMs > LifetimeMs)
        {
            removeCount++;
        }

        if (removeCount > 0)
        {
            Points.RemoveRange(0, removeCount);
        }

        return Points.Count == 0;
    }

    public void Render(DrawingContext dc, long nowMs)
    {
        if (Points.Count == 0) return;

        if (Points.Count == 1)
        {
            double age = Math.Clamp((nowMs - Points[0].TimestampMs) / (double)LifetimeMs, 0.0, 1.0);
            double alpha = Math.Pow(1.0 - age, 1.6);
            if (alpha <= 0.01) return;

            var glow = new SolidColorBrush(Color.FromArgb((byte)(alpha * 110), Color.R, Color.G, Color.B));
            var core = new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), 255, 255, 255));
            dc.DrawEllipse(glow, null, Points[0].Position, Thickness * 1.9, Thickness * 1.9);
            dc.DrawEllipse(core, null, Points[0].Position, Thickness * 0.65, Thickness * 0.65);
            return;
        }

        for (int i = 0; i < Points.Count - 1; i++)
        {
            var a = Points[i];
            var b = Points[i + 1];
            double age = Math.Clamp((nowMs - b.TimestampMs) / (double)LifetimeMs, 0.0, 1.0);
            double alpha = Math.Pow(1.0 - age, 1.5);
            if (alpha <= 0.01) continue;

            double scale = 0.35 + 0.65 * (1.0 - age);

            var glowBrush = new SolidColorBrush(Color.FromArgb((byte)(alpha * 105), Color.R, Color.G, Color.B));
            var glowPen = new Pen(glowBrush, Math.Max(Thickness * 2.8 * scale, 3.0))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            dc.DrawLine(glowPen, a.Position, b.Position);

            var midBrush = new SolidColorBrush(Color.FromArgb((byte)(alpha * 220), Color.R, Color.G, Color.B));
            var midPen = new Pen(midBrush, Math.Max(Thickness * 1.25 * scale, 1.8))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            dc.DrawLine(midPen, a.Position, b.Position);

            var coreBrush = new SolidColorBrush(Color.FromArgb((byte)(alpha * 245), 255, 255, 255));
            var corePen = new Pen(coreBrush, Math.Max(Thickness * 0.52 * scale, 1.0))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            dc.DrawLine(corePen, a.Position, b.Position);
        }
    }
}
