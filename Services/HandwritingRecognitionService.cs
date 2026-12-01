using System.Globalization;
using System.Numerics;
using System.Windows;
using Screenwriter.Models;
using WinInk = Windows.UI.Input.Inking;
using WinPoint = Windows.Foundation.Point;

namespace Screenwriter.Services;

public sealed record RecognizedCluster(
    List<FreehandAnnotation> SourceStrokes,
    TextAnnotation TextItem);

/// <summary>
/// Offline handwriting-to-text recognition powered by Windows' built-in InkRecognizerContainer,
/// with spatial clustering so separate words/notes on screen stay at their own positions.
/// </summary>
public sealed class HandwritingRecognitionService
{
    private WinInk.InkRecognizerContainer? _recognizer;
    private bool _initialized;
    private bool _isAvailable;

    public bool IsAvailable
    {
        get
        {
            EnsureInitialized();
            return _isAvailable;
        }
    }

    private void EnsureInitialized()
    {
        if (_initialized) return;
        _initialized = true;

        try
        {
            var container = new WinInk.InkRecognizerContainer();
            var recognizers = container.GetRecognizers();
            if (recognizers.Count == 0)
            {
                _isAvailable = false;
                return;
            }

            // Prefer recognizer matching current UI culture (e.g., English (US)), falling back to first English or default
            string uiName = CultureInfo.CurrentUICulture.EnglishName;
            var preferred = recognizers.FirstOrDefault(r =>
                    r.Name.Contains(uiName, StringComparison.OrdinalIgnoreCase))
                ?? recognizers.FirstOrDefault(r =>
                    r.Name.Contains("English (US)", StringComparison.OrdinalIgnoreCase))
                ?? recognizers.FirstOrDefault(r =>
                    r.Name.Contains("English", StringComparison.OrdinalIgnoreCase))
                ?? recognizers[0];

            container.SetDefaultRecognizer(preferred);
            _recognizer = container;
            _isAvailable = true;
        }
        catch
        {
            _isAvailable = false;
        }
    }

    public async Task<List<RecognizedCluster>> RecognizeGroupsAsync(IReadOnlyList<FreehandAnnotation> strokes)
    {
        EnsureInitialized();
        var results = new List<RecognizedCluster>();
        if (!_isAvailable || _recognizer == null || strokes.Count == 0)
        {
            return results;
        }

        var penStrokes = strokes.Where(s => !s.IsHighlighter && s.Points.Count > 0).ToList();
        if (penStrokes.Count == 0) return results;

        var clusters = ClusterStrokesSpatially(penStrokes);
        foreach (var cluster in clusters)
        {
            var recognized = await RecognizeSingleClusterAsync(cluster);
            if (recognized != null)
            {
                results.Add(recognized);
            }
        }

        return results;
    }

    public async Task<RecognizedCluster?> RecognizeSingleClusterAsync(IReadOnlyList<FreehandAnnotation> cluster)
    {
        EnsureInitialized();
        if (!_isAvailable || _recognizer == null || cluster.Count == 0) return null;

        var strokeContainer = new WinInk.InkStrokeContainer();
        var builder = new WinInk.InkStrokeBuilder();

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        var strokeHeights = new List<double>(cluster.Count);

        foreach (var stroke in cluster)
        {
            if (stroke.Points.Count == 0) continue;

            double sMinY = double.MaxValue, sMaxY = double.MinValue;
            var inkPoints = new List<WinInk.InkPoint>(stroke.Points.Count + 1);
            foreach (var pt in stroke.Points)
            {
                if (pt.X < minX) minX = pt.X;
                if (pt.Y < minY) minY = pt.Y;
                if (pt.X > maxX) maxX = pt.X;
                if (pt.Y > maxY) maxY = pt.Y;
                if (pt.Y < sMinY) sMinY = pt.Y;
                if (pt.Y > sMaxY) sMaxY = pt.Y;

                inkPoints.Add(new WinInk.InkPoint(new WinPoint(pt.X, pt.Y), 0.5f));
            }

            // Ensure single-point dots (e.g. dot on 'i' or period) form a valid stroke
            if (inkPoints.Count == 1)
            {
                var p0 = stroke.Points[0];
                inkPoints.Add(new WinInk.InkPoint(new WinPoint(p0.X + 0.5, p0.Y + 0.5), 0.5f));
            }

            double sh = sMaxY - sMinY;
            if (sh >= 8.0) strokeHeights.Add(sh);

            var inkStroke = builder.CreateStrokeFromInkPoints(inkPoints, Matrix3x2.Identity);
            strokeContainer.AddStroke(inkStroke);
        }

        if (strokeContainer.GetStrokes().Count == 0) return null;

        IReadOnlyList<WinInk.InkRecognitionResult> recognitionResults;
        try
        {
            recognitionResults = await _recognizer.RecognizeAsync(strokeContainer, WinInk.InkRecognitionTarget.All);
        }
        catch
        {
            return null;
        }

        var words = new List<string>();
        foreach (var r in recognitionResults)
        {
            string? best = r.GetTextCandidates().FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(best))
            {
                words.Add(best.Trim());
            }
        }

        string text = string.Join(" ", words).Trim();
        if (string.IsNullOrWhiteSpace(text)) return null;

        double totalHeight = Math.Max(16.0, maxY - minY);
        double refHeight = totalHeight;
        if (strokeHeights.Count > 0)
        {
            strokeHeights.Sort();
            double p75 = strokeHeights[(int)((strokeHeights.Count - 1) * 0.75)];
            refHeight = Math.Max(p75, totalHeight * 0.65);
        }

        double fontSize = Math.Clamp(refHeight * 0.72, 18.0, 68.0);
        double yOffset = Math.Max(0, (totalHeight - fontSize * 1.15) * 0.35);

        var anchor = cluster[0];
        var textAnnotation = new TextAnnotation
        {
            Position = new Point(minX, minY + yOffset),
            Text = text,
            FontSize = fontSize,
            Color = anchor.Color,
            Thickness = anchor.Thickness
        };

        return new RecognizedCluster([.. cluster], textAnnotation);
    }

    private static List<List<FreehandAnnotation>> ClusterStrokesSpatially(List<FreehandAnnotation> strokes)
    {
        int n = strokes.Count;
        var bounds = new Rect[n];
        for (int i = 0; i < n; i++)
        {
            bounds[i] = ComputeBounds(strokes[i]);
        }

        // Estimate typical character height from non-dot strokes
        var heights = bounds.Select(b => b.Height).Where(h => h >= 10.0).OrderBy(h => h).ToList();
        double typicalHeight = heights.Count > 0 ? heights[heights.Count / 2] : 42.0;

        double horizGap = Math.Clamp(typicalHeight * 1.55, 48.0, 140.0);
        double vertGap = Math.Clamp(typicalHeight * 0.45, 16.0, 48.0);

        var visited = new bool[n];
        var clusters = new List<List<FreehandAnnotation>>();

        for (int i = 0; i < n; i++)
        {
            if (visited[i]) continue;

            var queue = new Queue<int>();
            var clusterIndices = new List<int>();
            visited[i] = true;
            queue.Enqueue(i);

            while (queue.Count > 0)
            {
                int curr = queue.Dequeue();
                clusterIndices.Add(curr);

                var expanded = bounds[curr];
                expanded.Inflate(horizGap * 0.5, vertGap * 0.5);

                for (int j = 0; j < n; j++)
                {
                    if (visited[j]) continue;

                    var otherExpanded = bounds[j];
                    otherExpanded.Inflate(horizGap * 0.5, vertGap * 0.5);

                    if (expanded.IntersectsWith(otherExpanded))
                    {
                        visited[j] = true;
                        queue.Enqueue(j);
                    }
                }
            }

            clusterIndices.Sort();
            clusters.Add(clusterIndices.Select(idx => strokes[idx]).ToList());
        }

        return clusters;
    }

    private static Rect ComputeBounds(FreehandAnnotation stroke)
    {
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in stroke.Points)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }

        return new Rect(new Point(minX, minY), new Point(maxX, maxY));
    }
}
