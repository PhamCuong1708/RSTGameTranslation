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

public enum BubbleKind
{
    Dialogue = 0,
    TitleOrSfx = 1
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
/// A grouped comic speech bubble / dialogue block (or separated Title/SFX block).
/// Dialogue bubbles are numbered 1..N in reading order; Title/SFX blocks use Index = 0
/// so they never pollute dialogue numbering.
/// </summary>
public sealed record SpeechBubble(
    int Index,
    IReadOnlyList<OcrLineBox> Lines,
    string Text,
    RectD Bounds,
    BubbleKind Kind = BubbleKind.Dialogue);

/// <summary>
/// Groups OCR line boxes inside a dragged comic region into cohesive speech bubbles:
/// 1. Separates ONLY genuinely oversized &amp; spatially isolated Title/SFX lines (&gt;= 1.65x baseline
///    height with no adjacent dialogue line) so emphasized words like "NOW" inside a bubble are
///    never ripped out as Title/SFX.
/// 2. Applies recursive projection-profile XY-Cut with conservative inter-bubble thresholds
///    (column gap &gt;= 1.15x H, row gap &gt;= 1.35x H) so distinct bubbles split cleanly without
///    shattering lines inside the same bubble.
/// 3. Absorbs single-word orphans (e.g. "NOW", "STAND", "ACTED") back into their parent bubble.
/// 4. Orders lines inside 2-column double-lobe bubbles column-by-column in reading direction
///    (Right sub-column first for RightToLeft), then rejoins hyphenated words (DISTR- + ACTED,
///    UNDER- + STAND, LASCI- + VIOUS) strictly within each bubble.
/// 5. Numbers ONLY dialogue bubbles 1..N in comic reading order (default Right-to-Left, top-to-bottom);
///    Title/SFX blocks remain unnumbered (Index = 0) at the end so [1] is always the first dialogue bubble.
/// </summary>
public static class SpeechBubbleGrouper
{
    private static readonly Regex TrailingHyphenRegex = new(@"[\p{L}]\s*(?:[/\\]?\s*[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]\s*)+$", RegexOptions.Compiled);
    private static readonly Regex LeadingLetterRegex = new(@"^[\p{L}]", RegexOptions.Compiled);
    private static readonly Regex IntraLineSpacedHyphenRegex = new(
        @"([\p{L}]{2,})(?:\s*[/\\]\s*[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]+\s*|\s*(?:[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]\s*){2,}|[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]+\s+|\s+[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]+\s*)([\p{L}]{2,})",
        RegexOptions.Compiled);

    public static ReadingDirection ResolveDirection(ReadingDirection configured, string? sourceLanguage)
    {
        if (configured != ReadingDirection.Auto)
            return configured;

        // Manga reading order (Right-to-Left) is the default for comic mode even when translated into English.
        return ReadingDirection.RightToLeft;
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

        double dialogueH = ComputeDialogueBaselineHeight(validLines);

        // Step 1: Separate ONLY genuinely oversized & spatially isolated Title/SFX lines.
        // A slightly bold word like "NOW" inside a speech bubble has normal dialogue lines immediately
        // below/above it in the same column, so it MUST stay in dialogueLines.
        var titleLines = new List<OcrLineBox>();
        var dialogueLines = new List<OcrLineBox>();
        if (validLines.Count >= 3)
        {
            var normalSized = validLines.Where(l => l.Height < dialogueH * 1.65).ToList();
            foreach (var line in validLines)
            {
                bool isOversized = line.Height >= dialogueH * 1.65;
                if (isOversized && normalSized.Count > 0 && !IsAttachedToDialogueColumn(line, normalSized, dialogueH))
                    titleLines.Add(line);
                else
                    dialogueLines.Add(line);
            }

            if (dialogueLines.Count == 0)
            {
                dialogueLines.AddRange(titleLines);
                titleLines.Clear();
            }
        }
        else
        {
            dialogueLines.AddRange(validLines);
        }

        ReadingDirection effectiveDirection = ResolveDirection(configuredDirection, sourceLanguage);
        var unsortedBubbles = new List<SpeechBubble>();

        if (titleLines.Count > 0)
        {
            double titleH = ComputeDialogueBaselineHeight(titleLines);
            var titleGroups = PartitionByProjectionAndCluster(titleLines, titleH);
            foreach (var grp in titleGroups)
            {
                unsortedBubbles.Add(BuildBubble(0, grp, sourceLanguage, effectiveDirection, preserveLineOrder: false, BubbleKind.TitleOrSfx));
            }
        }

        if (dialogueLines.Count > 0)
        {
            double refinedDialogueH = ComputeDialogueBaselineHeight(dialogueLines);
            var dialogueGroups = PartitionByProjectionAndCluster(dialogueLines, refinedDialogueH);
            dialogueGroups = AbsorbSingleLineOrphans(dialogueGroups, refinedDialogueH);
            foreach (var grp in dialogueGroups)
            {
                unsortedBubbles.Add(BuildBubble(0, grp, sourceLanguage, effectiveDirection, preserveLineOrder: false, BubbleKind.Dialogue));
            }
        }

        return SortBubblesInReadingOrder(unsortedBubbles, effectiveDirection);
    }

    private static bool IsAttachedToDialogueColumn(OcrLineBox candidate, List<OcrLineBox> normalLines, double dialogueH)
    {
        // If a normal dialogue line sits immediately above or below this candidate with horizontal overlap
        // and similar column width (not spanning across multiple columns), it is part of that bubble, not an outer title.
        foreach (var other in normalLines)
        {
            double vGap = Math.Max(0, Math.Max(candidate.Top - other.Bottom, other.Top - candidate.Bottom));
            if (vGap > dialogueH * 0.90)
                continue;

            double hOverlap = Math.Min(candidate.Right, other.Right) - Math.Max(candidate.Left, other.Left);
            if (hOverlap <= 0)
                continue;

            // A wide banner title spanning > 1.8x the dialogue line width is NOT a single-bubble line
            if (candidate.Width <= other.Width * 1.75)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Manually merges two adjacent bubbles (at index and index + 1) and renumbers dialogue bubbles.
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
                BubbleKind mergedKind = (bubbles[i].Kind == BubbleKind.TitleOrSfx && bubbles[i + 1].Kind == BubbleKind.TitleOrSfx)
                    ? BubbleKind.TitleOrSfx
                    : BubbleKind.Dialogue;
                result.Add(BuildBubble(0, combinedLines, sourceLanguage, ReadingDirection.RightToLeft, preserveLineOrder: true, mergedKind));
                i++;
            }
            else
            {
                result.Add(bubbles[i]);
            }
        }

        return RenumberDialogueBubbles(result);
    }

    /// <summary>
    /// Manually splits a bubble at splitAtLineIndex (1 .. Lines.Count - 1) into two bubbles
    /// and renumbers dialogue bubbles.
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
                result.Add(BuildBubble(0, firstPart, sourceLanguage, ReadingDirection.RightToLeft, preserveLineOrder: true, target.Kind));
                result.Add(BuildBubble(0, secondPart, sourceLanguage, ReadingDirection.RightToLeft, preserveLineOrder: true, target.Kind));
            }
            else
            {
                result.Add(bubbles[i]);
            }
        }

        return RenumberDialogueBubbles(result);
    }

    private static IReadOnlyList<SpeechBubble> RenumberDialogueBubbles(List<SpeechBubble> items)
    {
        int dialogueNum = 0;
        var numbered = new List<SpeechBubble>(items.Count);
        foreach (var b in items)
        {
            int idx = b.Kind == BubbleKind.TitleOrSfx ? 0 : ++dialogueNum;
            numbered.Add(b with { Index = idx });
        }
        return numbered;
    }

    /// <summary>
    /// Joins OCR lines within a single bubble, rejoining end-of-line and intra-line hyphenated words
    /// (e.g., "DISTR-" + "ACTED" -> "DISTRACTED", "UNDER-" + "STAND" -> "UNDERSTAND",
    /// "LASCI-" + "VIOUS" -> "LASCIVIOUS"). Never creates new bubbles.
    /// </summary>
    public static string JoinLinesWithHyphenFix(IReadOnlyList<string> lines, string? sourceLanguage = null)
    {
        if (lines == null || lines.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        bool isCjk = IsCjkLanguage(sourceLanguage);

        foreach (string raw in lines)
        {
            string line = NormalizeIntraLineHyphens((raw ?? string.Empty).Trim());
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
                int end = current.Length;
                while (end > 0 && (char.IsWhiteSpace(current[end - 1]) || IsHyphenOrSlashChar(current[end - 1])))
                    end--;
                if (end > 0 && end < current.Length)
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

        return NormalizeIntraLineHyphens(sb.ToString());
    }

    private static string NormalizeIntraLineHyphens(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        string prev;
        string curr = text;
        do
        {
            prev = curr;
            curr = IntraLineSpacedHyphenRegex.Replace(prev, "$1$2");
        }
        while (!string.Equals(curr, prev, StringComparison.Ordinal));
        return curr;
    }

    /// <summary>
    /// Recursive XY-Cut using conservative inter-bubble whitespace projection profiles
    /// (column gutters &gt;= 1.15x H first, row gutters &gt;= 1.35x H second), followed by
    /// cohesive leaf clustering that keeps lines inside a single bubble together.
    /// </summary>
    private static List<List<OcrLineBox>> PartitionByProjectionAndCluster(List<OcrLineBox> lines, double refH)
    {
        var partitions = new List<List<OcrLineBox>>();
        RecursiveXyCut(lines, refH, partitions);

        var finalGroups = new List<List<OcrLineBox>>();
        foreach (var part in partitions)
        {
            if (part.Count <= 1)
            {
                if (part.Count == 1)
                    finalGroups.Add(part);
                continue;
            }

            finalGroups.AddRange(ClusterLeafCohesive(part, refH));
        }

        return finalGroups;
    }

    private static void RecursiveXyCut(List<OcrLineBox> lines, double refH, List<List<OcrLineBox>> output)
    {
        if (lines.Count <= 1)
        {
            if (lines.Count == 1)
                output.Add(lines);
            return;
        }

        // 1) Column priority: cut ONLY on genuine inter-bubble vertical whitespace gutters
        double minColGap = Math.Max(14.0, refH * 1.15);
        if (TryFindWidestProjectionCut(
            lines,
            l => l.Left,
            l => l.Right,
            minColGap,
            out double cutX))
        {
            var left = lines.Where(l => l.CenterX < cutX).ToList();
            var right = lines.Where(l => l.CenterX >= cutX).ToList();
            if (left.Count > 0 && right.Count > 0)
            {
                RecursiveXyCut(left, refH, output);
                RecursiveXyCut(right, refH, output);
                return;
            }
        }

        // 2) Row gutter: cut ONLY on genuine inter-bubble horizontal whitespace gutters
        double minRowGap = Math.Max(14.0, refH * 1.35);
        if (TryFindWidestProjectionCut(
            lines,
            l => l.Top,
            l => l.Bottom,
            minRowGap,
            out double cutY))
        {
            var top = lines.Where(l => l.CenterY < cutY).ToList();
            var bottom = lines.Where(l => l.CenterY >= cutY).ToList();
            if (top.Count > 0 && bottom.Count > 0)
            {
                RecursiveXyCut(top, refH, output);
                RecursiveXyCut(bottom, refH, output);
                return;
            }
        }

        output.Add(lines);
    }

    private static bool TryFindWidestProjectionCut(
        List<OcrLineBox> lines,
        Func<OcrLineBox, double> getStart,
        Func<OcrLineBox, double> getEnd,
        double minGap,
        out double cutPosition)
    {
        cutPosition = 0;
        if (lines.Count < 2)
            return false;

        var intervals = lines
            .Select(l => (Start: getStart(l), End: getEnd(l)))
            .OrderBy(iv => iv.Start)
            .ThenBy(iv => iv.End)
            .ToList();

        double mergedEnd = intervals[0].End;
        double widestGap = 0;
        double bestCut = 0;

        for (int i = 1; i < intervals.Count; i++)
        {
            double gap = intervals[i].Start - mergedEnd;
            if (gap >= minGap && gap > widestGap)
            {
                widestGap = gap;
                bestCut = mergedEnd + gap * 0.5;
            }

            if (intervals[i].End > mergedEnd)
                mergedEnd = intervals[i].End;
        }

        if (widestGap >= minGap)
        {
            cutPosition = bestCut;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Cohesive leaf clustering: keeps all lines of a single speech bubble (including centered
    /// short top/bottom lines and close double-lobe sub-columns) together while refusing to merge
    /// across genuine inter-bubble horizontal or vertical gaps.
    /// </summary>
    private static List<List<OcrLineBox>> ClusterLeafCohesive(List<OcrLineBox> lines, double refH)
    {
        // Connected components by pairwise proximity inside a bubble:
        // Two lines belong to the same bubble if they are close vertically AND horizontally close/overlapping.
        int n = lines.Count;
        int[] parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        void Union(int a, int b)
        {
            int ra = Find(a), rb = Find(b);
            if (ra != rb) parent[ra] = rb;
        }

        double maxVGap = Math.Max(12.0, refH * 1.30);
        double maxSameBubbleHGap = Math.Max(12.0, refH * 1.05);

        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                var a = lines[i];
                var b = lines[j];

                double vGap = Math.Max(0, Math.Max(a.Top - b.Bottom, b.Top - a.Bottom));
                if (vGap > maxVGap)
                    continue;

                double hOverlap = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
                double hGap = Math.Max(0, Math.Max(a.Left - b.Right, b.Left - a.Right));

                bool sameRow = (Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top))
                               >= Math.Min(a.Height, b.Height) * 0.40;

                if (sameRow)
                {
                    // Close side-by-side lines inside the same double-lobe bubble (or same line split by OCR)
                    if (hGap <= maxSameBubbleHGap)
                        Union(i, j);
                }
                else
                {
                    // Vertically stacked lines inside one bubble: overlap horizontally OR nearly touching
                    if (hOverlap > 0 || hGap <= refH * 0.45)
                        Union(i, j);
                }
            }
        }

        var map = new Dictionary<int, List<OcrLineBox>>();
        for (int i = 0; i < n; i++)
        {
            int root = Find(i);
            if (!map.TryGetValue(root, out var list))
            {
                list = new List<OcrLineBox>();
                map[root] = list;
            }
            list.Add(lines[i]);
        }

        return map.Values.ToList();
    }

    /// <summary>
    /// Absorbs stray single-line / single-word orphans (e.g. "NOW", "STAND", "ACTED") into their
    /// nearest parent bubble if vertically close and horizontally aligned, so a single word from a
    /// bubble never becomes its own standalone item.
    /// </summary>
    private static List<List<OcrLineBox>> AbsorbSingleLineOrphans(List<List<OcrLineBox>> groups, double refH)
    {
        if (groups.Count <= 1)
            return groups;

        var result = groups.Select(g => g.ToList()).ToList();
        bool changed;
        do
        {
            changed = false;
            for (int i = result.Count - 1; i >= 0; i--)
            {
                if (result[i].Count != 1)
                    continue;

                var orphan = result[i][0];
                int bestTarget = -1;
                double bestDist = double.MaxValue;

                for (int j = 0; j < result.Count; j++)
                {
                    if (i == j)
                        continue;

                    var target = result[j];
                    double tLeft = target.Min(l => l.Left);
                    double tRight = target.Max(l => l.Right);
                    double tTop = target.Min(l => l.Top);
                    double tBottom = target.Max(l => l.Bottom);

                    double vGap = Math.Max(0, Math.Max(orphan.Top - tBottom, tTop - orphan.Bottom));
                    double hOverlap = Math.Min(orphan.Right, tRight) - Math.Max(orphan.Left, tLeft);
                    double hGap = Math.Max(0, Math.Max(orphan.Left - tRight, tLeft - orphan.Right));

                    if (vGap <= refH * 1.45 && (hOverlap > 0 || hGap <= refH * 0.60))
                    {
                        double dist = vGap + hGap;
                        if (dist < bestDist)
                        {
                            bestDist = dist;
                            bestTarget = j;
                        }
                    }
                }

                if (bestTarget >= 0)
                {
                    result[bestTarget].Add(orphan);
                    result.RemoveAt(i);
                    changed = true;
                }
            }
        }
        while (changed);

        return result;
    }

    private static SpeechBubble BuildBubble(
        int index,
        IReadOnlyList<OcrLineBox> lines,
        string? sourceLanguage,
        ReadingDirection direction,
        bool preserveLineOrder = false,
        BubbleKind kind = BubbleKind.Dialogue)
    {
        var orderedLines = preserveLineOrder
            ? lines.ToList()
            : OrderLinesInsideBubble(lines, direction);

        double minX = orderedLines.Min(l => l.Left);
        double minY = orderedLines.Min(l => l.Top);
        double maxX = orderedLines.Max(l => l.Right);
        double maxY = orderedLines.Max(l => l.Bottom);

        string joined = JoinLinesWithHyphenFix(orderedLines.Select(l => l.Text).ToList(), sourceLanguage);
        return new SpeechBubble(index, orderedLines, joined, new RectD(minX, minY, maxX - minX, maxY - minY), kind);
    }

    /// <summary>
    /// Orders OCR lines within a single bubble using vertical whitespace gutter (projection profile)
    /// detection first: when a bubble contains two parallel sub-columns (e.g. a double-lobe manga
    /// bubble), reads the entire Right sub-column top-to-bottom BEFORE the Left sub-column (when
    /// RightToLeft), never interleaving lines purely by Y.
    /// </summary>
    public static List<OcrLineBox> OrderLinesInsideBubble(IReadOnlyList<OcrLineBox> lines, ReadingDirection direction)
    {
        if (lines.Count <= 1)
            return lines.ToList();

        var list = lines.ToList();
        double refH = ComputeDialogueBaselineHeight(list);

        // 1) Clean vertical whitespace gutter inside the bubble (X projection profile)
        double minSubColGap = Math.Max(2.0, refH * 0.15);
        if (TryFindWidestProjectionCut(list, l => l.Left, l => l.Right, minSubColGap, out double cutX))
        {
            var left = list.Where(l => l.CenterX < cutX).ToList();
            var right = list.Where(l => l.CenterX >= cutX).ToList();
            if (left.Count > 0 && right.Count > 0 && (left.Count >= 2 || right.Count >= 2))
            {
                var orderedLeft = OrderLinesInsideBubble(left, direction);
                var orderedRight = OrderLinesInsideBubble(right, direction);
                var combined = new List<OcrLineBox>(list.Count);
                if (direction == ReadingDirection.RightToLeft)
                {
                    combined.AddRange(orderedRight);
                    combined.AddRange(orderedLeft);
                }
                else
                {
                    combined.AddRange(orderedLeft);
                    combined.AddRange(orderedRight);
                }
                return combined;
            }
        }

        // 2) Bridged 2-column bubble (e.g. one wide line spans over/under two side-by-side sub-columns):
        // Find side-by-side line pairs on overlapping Y rows and compute their horizontal split line.
        var midpoints = new List<double>();
        for (int i = 0; i < list.Count; i++)
        {
            for (int j = i + 1; j < list.Count; j++)
            {
                var a = list[i];
                var b = list[j];
                double vOv = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
                if (vOv < Math.Min(a.Height, b.Height) * 0.35)
                    continue;

                var leftBox = a.Left <= b.Left ? a : b;
                var rightBox = a.Left <= b.Left ? b : a;
                double hGap = rightBox.Left - leftBox.Right;
                if (hGap >= 2.0)
                {
                    midpoints.Add((leftBox.Right + rightBox.Left) * 0.5);
                }
            }
        }

        if (midpoints.Count >= 2)
        {
            midpoints.Sort();
            double splitX = midpoints[midpoints.Count / 2];

            // Lines that truly straddle splitX stay as top/bottom bridge lines; others go to Left or Right sub-column
            var topBridge = new List<OcrLineBox>();
            var bottomBridge = new List<OcrLineBox>();
            var leftCol = new List<OcrLineBox>();
            var rightCol = new List<OcrLineBox>();

            var nonBridges = list.Where(l => !(l.Left < splitX - refH * 0.4 && l.Right > splitX + refH * 0.4)).ToList();
            double minSubY = nonBridges.Count > 0 ? nonBridges.Min(l => l.Top) : double.MinValue;

            foreach (var l in list)
            {
                bool straddles = l.Left < splitX - refH * 0.4 && l.Right > splitX + refH * 0.4;
                if (straddles)
                {
                    if (l.Top <= minSubY) topBridge.Add(l);
                    else bottomBridge.Add(l);
                }
                else if (l.CenterX < splitX)
                {
                    leftCol.Add(l);
                }
                else
                {
                    rightCol.Add(l);
                }
            }

            if (leftCol.Count > 0 && rightCol.Count > 0 && (leftCol.Count >= 2 || rightCol.Count >= 2))
            {
                var ordered = new List<OcrLineBox>(list.Count);
                ordered.AddRange(topBridge.OrderBy(l => l.Top).ThenBy(l => l.Left));
                var oLeft = leftCol.OrderBy(l => l.Top).ThenBy(l => l.Left).ToList();
                var oRight = rightCol.OrderBy(l => l.Top).ThenBy(l => l.Left).ToList();
                if (direction == ReadingDirection.RightToLeft)
                {
                    ordered.AddRange(oRight);
                    ordered.AddRange(oLeft);
                }
                else
                {
                    ordered.AddRange(oLeft);
                    ordered.AddRange(oRight);
                }
                ordered.AddRange(bottomBridge.OrderBy(l => l.Top).ThenBy(l => l.Left));
                return ordered;
            }
        }

        return list.OrderBy(l => l.Top).ThenBy(l => l.Left).ToList();
    }

    /// <summary>
    /// Consistent comic reading order:
    /// 1. ONLY dialogue bubbles are numbered 1..N in reading order:
    ///    - Partition dialogue bubbles into horizontal row tiers when a full-width horizontal gap
    ///      separates upper and lower panel rows.
    ///    - Within each row tier, group bubbles belonging to the same vertical column so stacked
    ///      bubbles in the same column (e.g. Left-Top + Left-Bottom) are read top-to-bottom together
    ///      before moving to the next column in the chosen reading direction (RTL default for manga,
    ///      LTR for Western comics/webtoons).
    /// 2. Title/SFX blocks are placed separately at the end with Index = 0 (unnumbered) so they
    ///    never interfere with dialogue numbering [1] [2] [3]...
    /// </summary>
    private static IReadOnlyList<SpeechBubble> SortBubblesInReadingOrder(
        List<SpeechBubble> bubbles,
        ReadingDirection direction)
    {
        if (bubbles.Count == 0)
            return Array.Empty<SpeechBubble>();

        var titles = bubbles.Where(b => b.Kind == BubbleKind.TitleOrSfx)
            .OrderBy(b => b.Bounds.Y)
            .ThenBy(b => direction == ReadingDirection.RightToLeft ? -(b.Bounds.X + b.Bounds.Width) : b.Bounds.X)
            .ToList();
        var dialogues = bubbles.Where(b => b.Kind != BubbleKind.TitleOrSfx).ToList();

        var ordered = new List<SpeechBubble>(bubbles.Count);

        // 1) Title/SFX blocks ALWAYS appear FIRST (unnumbered, Index = 0) when included in the selection
        foreach (var t in titles)
            ordered.Add(t with { Index = 0 });

        int dialogueNum = 0;

        if (dialogues.Count > 0)
        {
            var rowTiers = SplitIntoHorizontalRowTiers(dialogues);
            foreach (var tier in rowTiers)
            {
                var columns = GroupBubblesIntoColumns(tier);

                if (direction == ReadingDirection.RightToLeft)
                {
                    columns.Sort((a, b) =>
                    {
                        double rightA = a.Max(x => x.Bounds.X + x.Bounds.Width);
                        double rightB = b.Max(x => x.Bounds.X + x.Bounds.Width);
                        return rightB.CompareTo(rightA);
                    });
                }
                else
                {
                    columns.Sort((a, b) =>
                    {
                        double leftA = a.Min(x => x.Bounds.X);
                        double leftB = b.Min(x => x.Bounds.X);
                        return leftA.CompareTo(leftB);
                    });
                }

                foreach (var col in columns)
                {
                    col.Sort((a, b) =>
                    {
                        int cmpY = a.Bounds.Y.CompareTo(b.Bounds.Y);
                        if (cmpY != 0) return cmpY;
                        return direction == ReadingDirection.RightToLeft
                            ? (b.Bounds.X + b.Bounds.Width).CompareTo(a.Bounds.X + a.Bounds.Width)
                            : a.Bounds.X.CompareTo(b.Bounds.X);
                    });

                    foreach (var bubble in col)
                        ordered.Add(bubble with { Index = ++dialogueNum });
                }
            }
        }

        return ordered;
    }

    private static List<List<SpeechBubble>> SplitIntoHorizontalRowTiers(List<SpeechBubble> dialogues)
    {
        var sorted = dialogues.OrderBy(b => b.Bounds.Y).ToList();
        var tiers = new List<List<SpeechBubble>>();
        var current = new List<SpeechBubble> { sorted[0] };
        double currentMaxBottom = sorted[0].Bounds.Y + sorted[0].Bounds.Height;

        for (int i = 1; i < sorted.Count; i++)
        {
            var b = sorted[i];
            if (b.Bounds.Y > currentMaxBottom + 6)
            {
                tiers.Add(current);
                current = new List<SpeechBubble> { b };
                currentMaxBottom = b.Bounds.Y + b.Bounds.Height;
            }
            else
            {
                current.Add(b);
                double bottom = b.Bounds.Y + b.Bounds.Height;
                if (bottom > currentMaxBottom)
                    currentMaxBottom = bottom;
            }
        }

        tiers.Add(current);
        return tiers;
    }

    private static List<List<SpeechBubble>> GroupBubblesIntoColumns(List<SpeechBubble> tier)
    {
        var sorted = tier.OrderBy(b => b.Bounds.X).ToList();
        var columns = new List<List<SpeechBubble>>();

        foreach (var b in sorted)
        {
            double bLeft = b.Bounds.X;
            double bRight = b.Bounds.X + b.Bounds.Width;
            double bCenterX = bLeft + b.Bounds.Width * 0.5;

            List<SpeechBubble>? targetCol = null;
            double bestOverlap = 0;

            foreach (var col in columns)
            {
                double colLeft = col.Min(x => x.Bounds.X);
                double colRight = col.Max(x => x.Bounds.X + x.Bounds.Width);
                double colWidth = Math.Max(1, colRight - colLeft);
                double colCenterX = (colLeft + colRight) * 0.5;

                double hOverlap = Math.Min(bRight, colRight) - Math.Max(bLeft, colLeft);
                double minW = Math.Min(b.Bounds.Width, colWidth);
                double maxW = Math.Max(b.Bounds.Width, colWidth);

                if (hOverlap >= minW * 0.35 && Math.Abs(bCenterX - colCenterX) <= maxW * 0.55)
                {
                    if (hOverlap > bestOverlap)
                    {
                        bestOverlap = hOverlap;
                        targetCol = col;
                    }
                }
            }

            if (targetCol != null)
                targetCol.Add(b);
            else
                columns.Add(new List<SpeechBubble> { b });
        }

        return columns;
    }

    private static double ComputeDialogueBaselineHeight(List<OcrLineBox> lines)
    {
        var heights = lines.Select(l => l.Height).OrderBy(h => h).ToList();
        if (heights.Count == 1)
            return heights[0];

        int idx = (int)Math.Floor((heights.Count - 1) * 0.50);
        return heights[Math.Clamp(idx, 0, heights.Count - 1)];
    }

    private static bool IsHyphenOrSlashChar(char c) => c is '-' or '/' or '\\' or '\u00AD' or '\u2010' or '\u2011' or '\u2012' or '\u2013' or '\u2014' or '\u2212';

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
        return (c >= '\u3040' && c <= '\u30FF')
            || (c >= '\u4E00' && c <= '\u9FFF')
            || (c >= '\u3000' && c <= '\u303F');
    }
}
