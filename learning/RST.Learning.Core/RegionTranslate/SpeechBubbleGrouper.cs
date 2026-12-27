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
/// A grouped comic speech bubble / dialogue block (or separated Title/SFX block)
/// with its constituent OCR lines, hyphen-rejoined text, union bounding box,
/// kind tag, and 1-based reading order index.
/// </summary>
public sealed record SpeechBubble(
    int Index,
    IReadOnlyList<OcrLineBox> Lines,
    string Text,
    RectD Bounds,
    BubbleKind Kind = BubbleKind.Dialogue);

/// <summary>
/// Groups OCR line boxes inside a dragged comic region into distinct speech bubbles:
/// 1. Separates oversized Title/SFX lines (height noticeably larger than dialogue lines) so wide
///    titles never bridge separate dialogue columns.
/// 2. Applies recursive projection-profile XY-Cut with column priority: clean vertical whitespace
///    gutters split horizontal columns first; horizontal whitespace gutters split stacked bubbles.
/// 3. Refines leaf clusters with strict column-alignment checks so side-by-side bubbles never merge.
/// 4. Rejoins end-of-line and intra-line split hyphens (e.g. DISTR- + ACTED -> DISTRACTED,
///    UNDER- + STAND -> UNDERSTAND, LASCI- + VIOUS -> LASCIVIOUS) strictly within each bubble.
/// 5. Sorts bubbles in consistent comic reading order: full horizontal row tiers top-to-bottom;
///    within each tier, groups vertically stacked bubbles in the same column and reads each column
///    top-to-bottom in the configured horizontal direction (LTR for English/webtoon, RTL for Japanese).
/// </summary>
public static class SpeechBubbleGrouper
{
    private static readonly Regex TrailingHyphenRegex = new(@"[\p{L}]\s*(?:[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]\s*)+$", RegexOptions.Compiled);
    private static readonly Regex LeadingLetterRegex = new(@"^[\p{L}]", RegexOptions.Compiled);
    // Rejoins OCR line-wrap hyphen artifacts on a single line:
    // "DISTR- ACTED", "DISTR-- ACTED", "DISTR- - ACTED", "DISTR--ACTED", "DISTR - ACTED"
    private static readonly Regex IntraLineSpacedHyphenRegex = new(
        @"([\p{L}]{2,})(?:\s*(?:[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]\s*){2,}|[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]+\s+|\s+[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]+\s*)([\p{L}]{2,})",
        RegexOptions.Compiled);

    public static ReadingDirection ResolveDirection(ReadingDirection configured, string? sourceLanguage)
    {
        if (configured != ReadingDirection.Auto)
            return configured;

        // Manga reading order (Right-to-Left) is the default for comic mode even when translated into English.
        // Users reading Western comics / webtoons can explicitly select LeftToRight in Settings.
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

        // Use 40th percentile line height as baseline dialogue height so 1-2 oversized titles don't skew it
        double dialogueH = ComputeDialogueBaselineHeight(validLines);

        // Step 1: Separate oversized Title / SFX lines from normal dialogue lines
        var titleLines = new List<OcrLineBox>();
        var dialogueLines = new List<OcrLineBox>();
        if (validLines.Count >= 3)
        {
            foreach (var line in validLines)
            {
                if (line.Height >= dialogueH * 1.38)
                    titleLines.Add(line);
                else
                    dialogueLines.Add(line);
            }

            // If everything was classified as title (e.g. uniform large font), treat as dialogue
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

        // Group title/SFX lines separately using their own baseline height
        if (titleLines.Count > 0)
        {
            double titleH = ComputeDialogueBaselineHeight(titleLines);
            var titleGroups = PartitionByProjectionAndCluster(titleLines, titleH);
            foreach (var grp in titleGroups)
            {
                unsortedBubbles.Add(BuildBubble(0, grp, sourceLanguage, effectiveDirection, preserveLineOrder: false, BubbleKind.TitleOrSfx));
            }
        }

        // Step 2: Partition dialogue lines via recursive XY-Cut (column-first) + strict leaf clustering
        if (dialogueLines.Count > 0)
        {
            double refinedDialogueH = ComputeDialogueBaselineHeight(dialogueLines);
            var dialogueGroups = PartitionByProjectionAndCluster(dialogueLines, refinedDialogueH);
            foreach (var grp in dialogueGroups)
            {
                unsortedBubbles.Add(BuildBubble(0, grp, sourceLanguage, effectiveDirection, preserveLineOrder: false, BubbleKind.Dialogue));
            }
        }

        return SortBubblesInReadingOrder(unsortedBubbles, effectiveDirection);
    }

    /// <summary>
    /// Manually merges two adjacent bubbles (at index and index + 1) and renumbers all bubbles.
    /// Preserves each bubble's existing line order (never re-interleaves by Y).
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
                result.Add(BuildBubble(result.Count + 1, combinedLines, sourceLanguage, ReadingDirection.RightToLeft, preserveLineOrder: true, mergedKind));
                i++;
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
                result.Add(BuildBubble(result.Count + 1, firstPart, sourceLanguage, ReadingDirection.RightToLeft, preserveLineOrder: true, target.Kind));
                result.Add(BuildBubble(result.Count + 1, secondPart, sourceLanguage, ReadingDirection.RightToLeft, preserveLineOrder: true, target.Kind));
            }
            else
            {
                result.Add(bubbles[i] with { Index = result.Count + 1 });
            }
        }

        return result;
    }

    /// <summary>
    /// Joins OCR lines within a single bubble, rejoining end-of-line and intra-line hyphenated words
    /// (e.g., "DISTR-" + "ACTED" -> "DISTRACTED", "UNDER-" + "STAND" -> "UNDERSTAND",
    /// "LASCI-" + "VIOUS" -> "LASCIVIOUS").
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
                // Strip any trailing whitespace and 1+ hyphen characters (handles "-", "--", "- -", " -")
                int end = current.Length;
                while (end > 0 && (char.IsWhiteSpace(current[end - 1]) || IsHyphenChar(current[end - 1])))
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
        // Rejoin OCR artifacts like "DISTR- ACTED", "DISTR-- ACTED", "DISTR- - ACTED", "DISTR--ACTED"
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
    /// Recursive XY-Cut using whitespace projection profiles (vertical column gutters first,
    /// then horizontal row gutters), followed by strict leaf-level column clustering.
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

            finalGroups.AddRange(ClusterLeafColumnStrict(part, refH));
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

        // 1) Column priority: look for the widest clean vertical whitespace gutter (X projection profile)
        double minColGap = Math.Max(6.0, refH * 0.55);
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

        // 2) Row gutter: look for the widest clean horizontal whitespace gutter (Y projection profile)
        double minRowGap = Math.Max(8.0, refH * 0.85);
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
    /// Leaf-level clustering for regions that had no full-span projection cut (e.g. slightly staggered bubbles).
    /// Enforces strict column alignment and horizontal gap checks so two columns never merge.
    /// </summary>
    private static List<List<OcrLineBox>> ClusterLeafColumnStrict(List<OcrLineBox> lines, double refH)
    {
        var sorted = lines
            .OrderBy(l => l.Top)
            .ThenBy(l => l.Left)
            .ToList();

        var clusters = new List<ClusterBuilder>();
        foreach (var line in sorted)
        {
            ClusterBuilder? best = null;
            double bestScore = double.MaxValue;

            foreach (var cluster in clusters)
            {
                if (!CanBelongToClusterStrict(line, cluster, refH, out double score))
                    continue;

                if (score < bestScore)
                {
                    bestScore = score;
                    best = cluster;
                }
            }

            if (best != null)
                best.Add(line);
            else
                clusters.Add(new ClusterBuilder(line));
        }

        return clusters.Select(c => c.Lines).ToList();
    }

    private static bool CanBelongToClusterStrict(OcrLineBox line, ClusterBuilder cluster, double refH, out double score)
    {
        score = double.MaxValue;

        // Vertical gap from the cluster's bottom-most line (use refH, never an inflated title height)
        double vGap = Math.Max(0, Math.Max(line.Top - cluster.Bottom, cluster.Top - line.Bottom));
        if (vGap > refH * 1.05)
            return false;

        double hOverlap = Math.Min(line.Right, cluster.Right) - Math.Max(line.Left, cluster.Left);
        double hGap = Math.Max(0, Math.Max(line.Left - cluster.Right, cluster.Left - line.Right));

        bool sameRowAsLast = (Math.Min(line.Bottom, cluster.LastLine.Bottom) - Math.Max(line.Top, cluster.LastLine.Top))
                             >= Math.Min(line.Height, cluster.LastLine.Height) * 0.50;

        if (sameRowAsLast)
        {
            // Side-by-side on the same row: only merge if practically touching (same line split by OCR),
            // and penalize score vs directly vertically-stacked column lines so stacked columns never break apart.
            if (hGap <= refH * 0.45)
            {
                score = hGap * 3.0 + vGap * 2.0 + refH;
                return true;
            }
            return false;
        }

        // Vertically stacked: must overlap horizontally AND stay aligned with the column center
        if (hOverlap <= 0 || hGap > 0)
            return false;

        double minW = Math.Min(cluster.Width, line.Width);
        double maxW = Math.Max(cluster.Width, line.Width);
        double centerDx = Math.Abs(line.CenterX - cluster.CenterX);

        // Require substantial horizontal overlap relative to the narrower line AND aligned column center
        bool alignedColumn = hOverlap >= minW * 0.45 && centerDx <= maxW * 0.50 + refH * 0.25;
        if (!alignedColumn)
            return false;

        // Never merge if this line overlaps vertically with an existing line in the cluster in a different X slot
        foreach (var existing in cluster.Lines)
        {
            double vOv = Math.Min(line.Bottom, existing.Bottom) - Math.Max(line.Top, existing.Top);
            if (vOv >= Math.Min(line.Height, existing.Height) * 0.45)
            {
                double pairHGap = Math.Max(0, Math.Max(line.Left - existing.Right, existing.Left - line.Right));
                if (pairHGap > refH * 0.45)
                    return false;
            }
        }

        score = vGap * 2.0 + centerDx * 0.6;
        return true;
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
    /// Orders OCR lines within a single bubble. If the bubble contains two or more side-by-side
    /// sub-columns (e.g. a double-lobe manga bubble with two parallel text columns), reads each
    /// sub-column completely top-to-bottom in the configured reading direction (right sub-column
    /// first for RightToLeft, left sub-column first for LeftToRight) instead of interleaving by Y.
    /// </summary>
    public static List<OcrLineBox> OrderLinesInsideBubble(IReadOnlyList<OcrLineBox> lines, ReadingDirection direction)
    {
        if (lines.Count <= 1)
            return lines.ToList();

        double refH = ComputeDialogueBaselineHeight(lines.ToList());

        // Group lines into vertical sub-columns: two lines share a sub-column if they are vertically
        // stacked (not overlapping on the same row) and horizontally aligned.
        var sortedByY = lines.OrderBy(l => l.Top).ThenBy(l => l.Left).ToList();
        var subColumns = new List<List<OcrLineBox>>();

        foreach (var line in sortedByY)
        {
            List<OcrLineBox>? bestCol = null;
            double bestScore = double.MaxValue;

            foreach (var col in subColumns)
            {
                // Cannot join a sub-column if this line sits side-by-side on the same row as a line already in col
                bool conflictsOnSameRow = col.Any(existing =>
                {
                    double vOv = Math.Min(line.Bottom, existing.Bottom) - Math.Max(line.Top, existing.Top);
                    return vOv >= Math.Min(line.Height, existing.Height) * 0.45;
                });
                if (conflictsOnSameRow)
                    continue;

                double colLeft = col.Min(x => x.Left);
                double colRight = col.Max(x => x.Right);
                double colWidth = Math.Max(1, colRight - colLeft);
                double colCenterX = (colLeft + colRight) * 0.5;

                double hOverlap = Math.Min(line.Right, colRight) - Math.Max(line.Left, colLeft);
                double minW = Math.Min(line.Width, colWidth);
                double maxW = Math.Max(line.Width, colWidth);
                double centerDx = Math.Abs(line.CenterX - colCenterX);

                if (hOverlap >= minW * 0.25 && centerDx <= maxW * 0.65 + refH * 0.35)
                {
                    double score = centerDx;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestCol = col;
                    }
                }
            }

            if (bestCol != null)
                bestCol.Add(line);
            else
                subColumns.Add(new List<OcrLineBox> { line });
        }

        // Only treat as a multi-column bubble if >= 2 sub-columns exist AND at least one sub-column
        // has multi-line vertical depth (so a single horizontal line split into 2 word fragments stays LTR).
        bool isMultiColumnBubble = subColumns.Count >= 2 && subColumns.Any(c => c.Count >= 2);
        if (!isMultiColumnBubble)
        {
            return sortedByY;
        }

        if (direction == ReadingDirection.RightToLeft)
        {
            subColumns.Sort((a, b) =>
            {
                double rightA = a.Max(x => x.Right);
                double rightB = b.Max(x => x.Right);
                return rightB.CompareTo(rightA);
            });
        }
        else
        {
            subColumns.Sort((a, b) =>
            {
                double leftA = a.Min(x => x.Left);
                double leftB = b.Min(x => x.Left);
                return leftA.CompareTo(leftB);
            });
        }

        var ordered = new List<OcrLineBox>(lines.Count);
        foreach (var col in subColumns)
        {
            col.Sort((a, b) =>
            {
                int cmpY = a.Top.CompareTo(b.Top);
                return cmpY != 0 ? cmpY : a.Left.CompareTo(b.Left);
            });
            ordered.AddRange(col);
        }

        return ordered;
    }

    /// <summary>
    /// Consistent comic reading order:
    /// 1. Separate Title/SFX blocks at the very top precede dialogue (or sort with their row tier).
    /// 2. Partition dialogue bubbles into horizontal row tiers ONLY when a full-width horizontal
    ///    gap separates upper and lower panel rows.
    /// 3. Within each row tier, group bubbles belonging to the same vertical column so stacked
    ///    bubbles in the same column (e.g. Left-Top + Left-Bottom) are read top-to-bottom together
    ///    before moving to the next column in the chosen reading direction (LTR or RTL).
    /// </summary>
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

        var titles = bubbles.Where(b => b.Kind == BubbleKind.TitleOrSfx)
            .OrderBy(b => b.Bounds.Y)
            .ThenBy(b => direction == ReadingDirection.RightToLeft ? -(b.Bounds.X + b.Bounds.Width) : b.Bounds.X)
            .ToList();
        var dialogues = bubbles.Where(b => b.Kind != BubbleKind.TitleOrSfx).ToList();

        var ordered = new List<SpeechBubble>(bubbles.Count);

        // Place top-positioned titles first, bottom-positioned titles last
        double minDialogueY = dialogues.Count > 0 ? dialogues.Min(b => b.Bounds.Y) : double.MaxValue;
        var topTitles = titles.Where(t => t.Bounds.Y <= minDialogueY + 12).ToList();
        var otherTitles = titles.Where(t => t.Bounds.Y > minDialogueY + 12).ToList();

        foreach (var t in topTitles)
            ordered.Add(t with { Index = ordered.Count + 1 });

        if (dialogues.Count > 0)
        {
            // Split dialogue bubbles into full-width horizontal row tiers (connected components on Y intervals)
            var rowTiers = SplitIntoHorizontalRowTiers(dialogues);
            foreach (var tier in rowTiers)
            {
                // Within each row tier, group bubbles by vertical column so Left-Top & Left-Bottom stay together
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
                        ordered.Add(bubble with { Index = ordered.Count + 1 });
                }
            }
        }

        foreach (var t in otherTitles)
            ordered.Add(t with { Index = ordered.Count + 1 });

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
            // If this bubble starts strictly below EVERY bubble in the current tier, start a new tier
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

        // 40th percentile avoids inflation from 1-2 large title/SFX lines
        int idx = (int)Math.Floor((heights.Count - 1) * 0.40);
        return heights[Math.Clamp(idx, 0, heights.Count - 1)];
    }

    private static bool IsHyphenChar(char c) => c is '-' or '\u00AD' or '\u2010' or '\u2011' or '\u2012' or '\u2013' or '\u2014' or '\u2212';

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
