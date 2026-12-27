using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RSTGameTranslation.Learning.Core.Models;

namespace RSTGameTranslation.Learning.Core.RegionTranslate;

public enum ReadingDirection
{
    Auto = 0,
    LeftToRight = 1,
    RightToLeft = 2
}

/// <summary>
/// A single OCR text line with its bounding box in region-relative pixel coordinates.
/// </summary>
public sealed record OcrLineBox(
    string Text,
    double X,
    double Y,
    double Width,
    double Height)
{
    public double Left => X;
    public double Top => Y;
    public double Right => X + Math.Max(0, Width);
    public double Bottom => Y + Math.Max(0, Height);
    public double CenterX => X + Math.Max(0, Width) * 0.5;
    public double CenterY => Y + Math.Max(0, Height) * 0.5;
}

/// <summary>
/// A grouped comic speech bubble / dialogue block with its constituent OCR lines,
/// hyphen-rejoined text, union bounding box, and 1-based reading order index.
/// </summary>
public sealed record SpeechBubble(
    int Index,
    IReadOnlyList<OcrLineBox> Lines,
    string Text,
    RectD Bounds);

/// <summary>
/// Groups OCR line boxes inside a dragged screen region into distinct speech bubbles
/// using spatial proximity and column alignment, rejoins end-of-line hyphenated words
/// (e.g. "DISTR-" + "ACTED" -> "DISTRACTED"), and sorts bubbles into comic reading order
/// (top-to-bottom, right-to-left for Japanese manga or left-to-right for English/webtoons).
/// </summary>
public static class SpeechBubbleGrouper
{
    private static readonly Regex TrailingHyphenRegex = new(@"[\p{L}][-\u2010\u2011\u2212]\s*$", RegexOptions.Compiled);
    private static readonly Regex LeadingLetterRegex = new(@"^[\p{L}]", RegexOptions.Compiled);

    public static ReadingDirection ResolveDirection(ReadingDirection configured, string? sourceLanguage)
    {
        if (configured != ReadingDirection.Auto)
            return configured;

        string lang = (sourceLanguage ?? string.Empty).Trim().ToLowerInvariant();
        if (lang == "ja" || lang == "jp" || lang == "jpn" || lang.StartsWith("ja-", StringComparison.Ordinal) || lang.Contains("japanese", StringComparison.Ordinal))
            return ReadingDirection.RightToLeft;

        return ReadingDirection.LeftToRight;
    }

    public static ReadingDirection ParseDirection(string? raw)
    {
        return (raw ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "ltr" or "lefttoright" or "left-to-right" => ReadingDirection.LeftToRight,
            "rtl" or "righttoleft" or "right-to-left" => ReadingDirection.RightToLeft,
            _ => ReadingDirection.Auto
        };
    }

    public static string ToConfigString(ReadingDirection direction) => direction switch
    {
        ReadingDirection.LeftToRight => "LeftToRight",
        ReadingDirection.RightToLeft => "RightToLeft",
        _ => "Auto"
    };

    public static IReadOnlyList<SpeechBubble> GroupAndSort(
        IReadOnlyList<OcrLineBox> rawLines,
        ReadingDirection configuredDirection,
        string? sourceLanguage)
    {
        if (rawLines == null || rawLines.Count == 0)
            return Array.Empty<SpeechBubble>();

        var validLines = rawLines
            .Where(l => !string.IsNullOrWhiteSpace(l.Text))
            .Select(l => l with { Text = l.Text.Trim(), Width = Math.Max(1, l.Width), Height = Math.Max(1, l.Height) })
            .ToList();

        if (validLines.Count == 0)
            return Array.Empty<SpeechBubble>();

        double medianH = ComputeMedianHeight(validLines);

        // Sort top-to-bottom first for deterministic cluster construction
        validLines.Sort((a, b) =>
        {
            int cmpY = a.Top.CompareTo(b.Top);
            return cmpY != 0 ? cmpY : a.Left.CompareTo(b.Left);
        });

        var clusters = new List<ClusterBuilder>();
        foreach (var line in validLines)
        {
            ClusterBuilder? best = null;
            double bestScore = double.MaxValue;

            foreach (var cluster in clusters)
            {
                if (!CanBelongToCluster(line, cluster, medianH, out double score))
                    continue;

                if (score < bestScore)
                {
                    bestScore = score;
                    best = cluster;
                }
            }

            if (best != null)
            {
                best.Add(line);
            }
            else
            {
                clusters.Add(new ClusterBuilder(line));
            }
        }

        // Convert clusters to bubbles (lines inside each bubble sorted top-to-bottom, left-to-right)
        var unsorted = new List<SpeechBubble>(clusters.Count);
        foreach (var cluster in clusters)
        {
            unsorted.Add(BuildBubble(0, cluster.Lines, sourceLanguage));
        }

        ReadingDirection effectiveDirection = ResolveDirection(configuredDirection, sourceLanguage);
        return SortBubblesInReadingOrder(unsorted, effectiveDirection);
    }

    /// <summary>
    /// Manually merges two adjacent bubbles (at index and index + 1) and renumbers all bubbles.
    /// </summary>
    public static IReadOnlyList<SpeechBubble> MergeAdjacent(
        IReadOnlyList<SpeechBubble> bubbles,
        int firstIndexZeroBased,
        string? sourceLanguage)
    {
        if (bubbles == null || firstIndexZeroBased < 0 || firstIndexZeroBased >= bubbles.Count - 1)
            return bubbles ?? Array.Empty<SpeechBubble>();

        var result = new List<SpeechBubble>(bubbles.Count - 1);
        for (int i = 0; i < bubbles.Count; i++)
        {
            if (i == firstIndexZeroBased)
            {
                var combinedLines = new List<OcrLineBox>(bubbles[i].Lines.Count + bubbles[i + 1].Lines.Count);
                combinedLines.AddRange(bubbles[i].Lines);
                combinedLines.AddRange(bubbles[i + 1].Lines);
                result.Add(BuildBubble(result.Count + 1, combinedLines, sourceLanguage, preserveLineOrder: true));
                i++; // skip next
            }
            else
            {
                result.Add(bubbles[i] with { Index = result.Count + 1 });
            }
        }

        return result;
    }

    /// <summary>
    /// Manually splits a bubble at splitAtLineIndex (1 .. Lines.Count - 1) into two bubbles
    /// and renumbers all bubbles.
    /// </summary>
    public static IReadOnlyList<SpeechBubble> SplitBubbleAtLine(
        IReadOnlyList<SpeechBubble> bubbles,
        int bubbleIndexZeroBased,
        int splitAtLineIndex,
        string? sourceLanguage)
    {
        if (bubbles == null || bubbleIndexZeroBased < 0 || bubbleIndexZeroBased >= bubbles.Count)
            return bubbles ?? Array.Empty<SpeechBubble>();

        var target = bubbles[bubbleIndexZeroBased];
        if (splitAtLineIndex <= 0 || splitAtLineIndex >= target.Lines.Count)
            return bubbles;

        var firstPart = target.Lines.Take(splitAtLineIndex).ToList();
        var secondPart = target.Lines.Skip(splitAtLineIndex).ToList();

        var result = new List<SpeechBubble>(bubbles.Count + 1);
        for (int i = 0; i < bubbles.Count; i++)
        {
            if (i == bubbleIndexZeroBased)
            {
                result.Add(BuildBubble(result.Count + 1, firstPart, sourceLanguage, preserveLineOrder: true));
                result.Add(BuildBubble(result.Count + 1, secondPart, sourceLanguage, preserveLineOrder: true));
            }
            else
            {
                result.Add(bubbles[i] with { Index = result.Count + 1 });
            }
        }

        return result;
    }

    /// <summary>
    /// Joins OCR lines within a single bubble, rejoining end-of-line hyphenated words
    /// (e.g., "DISTR-" + "ACTED" -> "DISTRACTED", "LASCI-" + "VIOUS" -> "LASCIVIOUS").
    /// </summary>
    public static string JoinLinesWithHyphenFix(IReadOnlyList<string> lines, string? sourceLanguage = null)
    {
        if (lines == null || lines.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        bool isCjk = IsCjkLanguage(sourceLanguage);

        foreach (string raw in lines)
        {
            string line = (raw ?? string.Empty).Trim();
            if (line.Length == 0)
                continue;

            if (sb.Length == 0)
            {
                sb.Append(line);
                continue;
            }

            string current = sb.ToString();
            if (TrailingHyphenRegex.IsMatch(current) && LeadingLetterRegex.IsMatch(line))
            {
                // Strip trailing whitespace and hyphen, then join directly
                int end = current.Length - 1;
                while (end >= 0 && char.IsWhiteSpace(current[end]))
                    end--;
                if (end >= 0 && IsHyphenChar(current[end]))
                {
                    sb.Length = end;
                    sb.Append(line);
                    continue;
                }
            }

            char lastChar = current[^1];
            char firstChar = line[0];
            if (isCjk && IsCjkChar(lastChar) && IsCjkChar(firstChar))
            {
                sb.Append(line);
            }
            else
            {
                sb.Append(' ').Append(line);
            }
        }

        return sb.ToString();
    }

    private static SpeechBubble BuildBubble(
        int index,
        IReadOnlyList<OcrLineBox> lines,
        string? sourceLanguage,
        bool preserveLineOrder = false)
    {
        var orderedLines = preserveLineOrder
            ? lines.ToList()
            : lines.OrderBy(l => l.Top).ThenBy(l => l.Left).ToList();

        double minX = orderedLines.Min(l => l.Left);
        double minY = orderedLines.Min(l => l.Top);
        double maxX = orderedLines.Max(l => l.Right);
        double maxY = orderedLines.Max(l => l.Bottom);

        string joined = JoinLinesWithHyphenFix(orderedLines.Select(l => l.Text).ToList(), sourceLanguage);
        return new SpeechBubble(index, orderedLines, joined, new RectD(minX, minY, maxX - minX, maxY - minY));
    }

    private static bool CanBelongToCluster(OcrLineBox line, ClusterBuilder cluster, double medianH, out double score)
    {
        score = double.MaxValue;
        double refH = Math.Max(medianH, Math.Max(line.Height, cluster.LastLine.Height));

        // Check vertical distance against the cluster's bounding box (specifically bottom-most line)
        double vGap = Math.Max(0, Math.Max(line.Top - cluster.Bottom, cluster.Top - line.Bottom));
        double maxVGap = refH * 1.15;
        if (vGap > maxVGap)
            return false;

        // Check if this line is side-by-side on the same row as any line in the cluster
        double vOverlapWithCluster = Math.Min(line.Bottom, cluster.Bottom) - Math.Max(line.Top, cluster.Top);
        double hOverlap = Math.Min(line.Right, cluster.Right) - Math.Max(line.Left, cluster.Left);
        double hGap = Math.Max(0, Math.Max(line.Left - cluster.Right, cluster.Left - line.Right));

        bool sameRowAsLast = (Math.Min(line.Bottom, cluster.LastLine.Bottom) - Math.Max(line.Top, cluster.LastLine.Top))
                             >= Math.Min(line.Height, cluster.LastLine.Height) * 0.55;

        if (sameRowAsLast)
        {
            // Two fragments on the same horizontal line: only merge if practically touching (same sentence split by OCR)
            if (hGap <= refH * 0.6)
            {
                score = hGap + vGap;
                return true;
            }
            return false;
        }

        // Vertically stacked lines inside a speech bubble:
        // Must NOT have a large horizontal gap or clear column shift.
        if (hGap > refH * 0.45)
            return false;

        double maxWidth = Math.Max(cluster.Width, line.Width);
        double centerDx = Math.Abs(line.CenterX - cluster.CenterX);

        // Allow centered comic bubble lines (short top/bottom lines under/over wider middle lines)
        // as long as their X-ranges overlap (or nearly touch) and centers stay within the same column.
        bool horizontallyAligned = hOverlap > 0 && centerDx <= maxWidth * 0.65 + refH * 0.35;
        if (!horizontallyAligned)
            return false;

        // Guard against merging two side-by-side columns that barely overlap vertically with another line in the cluster
        if (vOverlapWithCluster > line.Height * 0.65 && hOverlap < Math.Min(line.Width, cluster.Width) * 0.35)
            return false;

        score = vGap * 2.0 + centerDx * 0.5;
        return true;
    }

    private static IReadOnlyList<SpeechBubble> SortBubblesInReadingOrder(
        List<SpeechBubble> bubbles,
        ReadingDirection direction)
    {
        if (bubbles.Count <= 1)
        {
            return bubbles.Count == 1
                ? new[] { bubbles[0] with { Index = 1 } }
                : Array.Empty<SpeechBubble>();
        }

        // Group bubbles into horizontal row bands (top-to-bottom), then sort within each band by direction
        var remaining = bubbles.OrderBy(b => b.Bounds.Y).ToList();
        var bands = new List<List<SpeechBubble>>();

        foreach (var bubble in remaining)
        {
            List<SpeechBubble>? targetBand = null;
            foreach (var band in bands)
            {
                double bandTop = band.Min(b => b.Bounds.Y);
                double bandBottom = band.Max(b => b.Bounds.Y + b.Bounds.Height);
                double bandHeight = Math.Max(1, bandBottom - bandTop);

                double vOverlap = Math.Min(bubble.Bounds.Y + bubble.Bounds.Height, bandBottom) - Math.Max(bubble.Bounds.Y, bandTop);
                double minH = Math.Min(bubble.Bounds.Height, bandHeight);

                if (vOverlap >= minH * 0.35 || Math.Abs(bubble.Bounds.Y - bandTop) <= minH * 0.45)
                {
                    targetBand = band;
                    break;
                }
            }

            if (targetBand != null)
                targetBand.Add(bubble);
            else
                bands.Add(new List<SpeechBubble> { bubble });
        }

        // Sort bands top-to-bottom by top coordinate
        bands.Sort((a, b) => a.Min(x => x.Bounds.Y).CompareTo(b.Min(x => x.Bounds.Y)));

        var ordered = new List<SpeechBubble>(bubbles.Count);
        foreach (var band in bands)
        {
            if (direction == ReadingDirection.RightToLeft)
            {
                band.Sort((a, b) =>
                {
                    int cmpX = (b.Bounds.X + b.Bounds.Width).CompareTo(a.Bounds.X + a.Bounds.Width);
                    return cmpX != 0 ? cmpX : a.Bounds.Y.CompareTo(b.Bounds.Y);
                });
            }
            else
            {
                band.Sort((a, b) =>
                {
                    int cmpX = a.Bounds.X.CompareTo(b.Bounds.X);
                    return cmpX != 0 ? cmpX : a.Bounds.Y.CompareTo(b.Bounds.Y);
                });
            }

            foreach (var bubble in band)
            {
                ordered.Add(bubble with { Index = ordered.Count + 1 });
            }
        }

        return ordered;
    }

    private static double ComputeMedianHeight(List<OcrLineBox> lines)
    {
        var heights = lines.Select(l => l.Height).OrderBy(h => h).ToList();
        int mid = heights.Count / 2;
        return heights.Count % 2 == 1 ? heights[mid] : (heights[mid - 1] + heights[mid]) * 0.5;
    }

    private static bool IsHyphenChar(char c) => c is '-' or '\u2010' or '\u2011' or '\u2212';

    private static bool IsCjkLanguage(string? lang)
    {
        string code = (lang ?? string.Empty).Trim().ToLowerInvariant();
        return code.StartsWith("ja", StringComparison.Ordinal)
            || code.StartsWith("zh", StringComparison.Ordinal)
            || code.Contains("japanese", StringComparison.Ordinal)
            || code.Contains("chinese", StringComparison.Ordinal);
    }

    private static bool IsCjkChar(char c)
    {
        return (c >= '\u3040' && c <= '\u30FF') // Hiragana & Katakana
            || (c >= '\u4E00' && c <= '\u9FFF') // CJK Unified Ideographs
            || (c >= '\u3000' && c <= '\u303F'); // CJK Punctuation
    }

    private sealed class ClusterBuilder
    {
        public List<OcrLineBox> Lines { get; } = new();
        public double Left { get; private set; }
        public double Top { get; private set; }
        public double Right { get; private set; }
        public double Bottom { get; private set; }
        public OcrLineBox LastLine { get; private set; }

        public double Width => Math.Max(1, Right - Left);
        public double CenterX => (Left + Right) * 0.5;

        public ClusterBuilder(OcrLineBox first)
        {
            Lines.Add(first);
            Left = first.Left;
            Top = first.Top;
            Right = first.Right;
            Bottom = first.Bottom;
            LastLine = first;
        }

        public void Add(OcrLineBox line)
        {
            Lines.Add(line);
            if (line.Left < Left) Left = line.Left;
            if (line.Top < Top) Top = line.Top;
            if (line.Right > Right) Right = line.Right;
            if (line.Bottom > Bottom) Bottom = line.Bottom;
            if (line.Bottom >= LastLine.Bottom) LastLine = line;
        }
    }
}
