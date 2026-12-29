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
    TitleOrSfx = 1,
    Sfx = 2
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
/// and appear FIRST when included in the selection.
/// </summary>
public sealed record SpeechBubble(
    int Index,
    IReadOnlyList<OcrLineBox> Lines,
    string Text,
    RectD Bounds,
    BubbleKind Kind = BubbleKind.Dialogue,
    bool HasSuspiciousHyphenSplit = false,
    int PanelIndex = 0);

/// <summary>
/// Groups OCR line boxes inside a dragged comic region into cohesive speech bubbles:
/// 1. Filters standalone OCR noise lines (stray single digits "1", "3" from hearts/artwork strokes).
/// 2. Separates ONLY genuinely oversized &amp; spatially isolated Title/SFX lines (&gt;= 1.65x baseline
///    height) and places them FIRST with Index = 0 (unnumbered).
/// 3. Applies recursive projection-profile XY-Cut (column gap &gt;= 1.15x H, row gap &gt;= 0.95x H)
///    + cohesive leaf clustering (maxVGap = 0.88x H) + single-word orphan absorption so Left-Top
///    and Left-Bottom split cleanly into [3] and [4] while lines inside one bubble stay together.
/// 4. Inside each bubble, splits parallel sub-columns FIRST, sorts lines top-to-bottom WITHIN each
///    sub-column, rejoins hyphens STRICTLY WITHIN each sub-column (validated against offline
///    dictionary to prevent monster tokens like UNDERLASCISTANDVIOUS), and then concatenates
///    sub-columns in reading order (Right sub-column first for RightToLeft).
/// </summary>
public static class SpeechBubbleGrouper
{
    private static readonly Regex TrailingHyphenRegex = new(@"[\p{L}]\s*(?:[/\\]?\s*[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]\s*)+$", RegexOptions.Compiled);
    private static readonly Regex LeadingLetterRegex = new(@"^[\p{L}]", RegexOptions.Compiled);
    private static readonly Regex LeadingWordRegex = new(@"^([\p{L}]+)", RegexOptions.Compiled);
    private static readonly Regex TrailingWordBeforeHyphenRegex = new(@"([\p{L}]+)\s*(?:[/\\]?\s*[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]\s*)+$", RegexOptions.Compiled);
    private static readonly Regex IntraLineSpacedHyphenRegex = new(
        @"([\p{L}]{2,})(?:\s*[/\\]\s*[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]+\s*|\s*(?:[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]\s*){2,}|[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]+\s+|\s+[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]+\s*)([\p{L}]{2,})",
        RegexOptions.Compiled);

    // Standalone OCR noise line (e.g. a single digit "1", "3" or stray stroke "|" "/" from hearts/sparkles)
    private static readonly Regex StandaloneNoiseLineRegex = new(@"^[\s0-9|/\\~•·\-_.,;:'""`^*]{1,2}$", RegexOptions.Compiled);
    // Stray single digit embedded between words in a comic line (e.g. "HEART 3 IS", "Iyaa~ 1 A MAN'S")
    // Does NOT match "Chapter 3", "No. 1", "#1", "$5", "1st", "10", "3:00"
    private static readonly Regex EmbeddedStrayDigitRegex = new(
        @"(?<!(?:Chapter|Ch\.?|Vol\.?|No\.?|Part|Episode|Ep\.?|Page|#|[$€£¥])\s*)(?<=[\p{L}~!?.,]\s+)[0-9](?=\s+[\p{L}]|\s*$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex LeadingStrayDigitRegex = new(@"^[0-9]\s+(?=[\p{L}]{2,})", RegexOptions.Compiled);
    private static readonly Regex MultiSpaceRegex = new(@"\s{2,}", RegexOptions.Compiled);

    public static ReadingDirection ResolveDirection(ReadingDirection configured, string? sourceLanguage)
    {
        if (configured != ReadingDirection.Auto)
            return configured;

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

    /// <summary>
    /// Removes stray single digits ("1", "3") hallucinated by OCR from hearts/artwork strokes
    /// inside a sentence containing letters, while preserving real numbers and chapter labels.
    /// </summary>
    public static string StripStrayOcrDigits(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        string trimmed = text.Trim();
        if (StandaloneNoiseLineRegex.IsMatch(trimmed))
            return string.Empty;

        // Only strip embedded stray single digits if the line actually contains letters
        if (!trimmed.Any(char.IsLetter))
            return trimmed;

        string cleaned = LeadingStrayDigitRegex.Replace(trimmed, string.Empty);
        cleaned = EmbeddedStrayDigitRegex.Replace(cleaned, string.Empty);
        cleaned = MultiSpaceRegex.Replace(cleaned, " ").Trim();
        return cleaned;
    }

    public static IReadOnlyList<SpeechBubble> GroupAndSort(
        IReadOnlyList<OcrLineBox> rawLines,
        ReadingDirection configuredDirection,
        string? sourceLanguage,
        Func<string, bool>? isKnownWord = null,
        IReadOnlyList<PanelRect>? detectedPanels = null)
    {
        if (rawLines == null || rawLines.Count == 0)
            return Array.Empty<SpeechBubble>();

        var validLines = new List<OcrLineBox>();
        foreach (var l in rawLines)
        {
            string cleaned = StripStrayOcrDigits(l.Text);
            if (string.IsNullOrWhiteSpace(cleaned))
                continue;
            validLines.Add(l with { Text = cleaned, Width = Math.Max(1, l.Width), Height = Math.Max(1, l.Height) });
        }

        if (validLines.Count == 0)
            return Array.Empty<SpeechBubble>();

        ReadingDirection effectiveDirection = ResolveDirection(configuredDirection, sourceLanguage);

        // Hierarchical Panel -> Bubble mode when >= 2 reliable panels are detected
        if (detectedPanels != null && detectedPanels.Count >= 2)
        {
            return GroupAndSortByPanels(validLines, detectedPanels, effectiveDirection, sourceLanguage, isKnownWord);
        }

        return GroupAndSortSingleRegion(validLines, effectiveDirection, sourceLanguage, isKnownWord, panelIndex: 0);
    }

    private static IReadOnlyList<SpeechBubble> GroupAndSortByPanels(
        List<OcrLineBox> validLines,
        IReadOnlyList<PanelRect> detectedPanels,
        ReadingDirection effectiveDirection,
        string? sourceLanguage,
        Func<string, bool>? isKnownWord)
    {
        // Ensure panels are ordered in the effective reading direction
        var orderedPanels = MangaPanelSegmenter.SortPanelsInReadingOrder(
            detectedPanels.Select(p => p.Bounds).ToList(),
            effectiveDirection);

        double dialogueH = ComputeDialogueBaselineHeight(validLines);

        // Keep top-of-selection Chapter Titles outside panel grouping so they ALWAYS appear first (unnumbered)
        var topTitleLines = new List<OcrLineBox>();
        var panelCandidateLines = new List<OcrLineBox>();
        double minNormalY = validLines.Where(l => l.Height < dialogueH * 1.65).Select(l => l.Top).DefaultIfEmpty(double.MaxValue).Min();
        var normalSized = validLines.Where(l => l.Height < dialogueH * 1.65).ToList();

        foreach (var line in validLines)
        {
            bool isTopOversized = line.Height >= dialogueH * 1.65
                                  && line.Bottom <= minNormalY + dialogueH * 0.35
                                  && !line.Text.TrimEnd().EndsWith("!", StringComparison.Ordinal)
                                  && !line.Text.TrimEnd().EndsWith("~", StringComparison.Ordinal)
                                  && (normalSized.Count == 0 || !IsAttachedToDialogueColumn(line, normalSized, dialogueH));
            if (isTopOversized)
                topTitleLines.Add(line);
            else
                panelCandidateLines.Add(line);
        }

        var finalOrdered = new List<SpeechBubble>();
        if (topTitleLines.Count > 0)
        {
            double titleH = ComputeDialogueBaselineHeight(topTitleLines);
            foreach (var grp in PartitionByProjectionAndCluster(topTitleLines, titleH))
            {
                finalOrdered.Add(BuildBubble(0, grp, sourceLanguage, effectiveDirection, preserveLineOrder: false, BubbleKind.TitleOrSfx, isKnownWord, panelIndex: 0));
            }
        }

        // Partition lines deterministically into their containing panel BEFORE bubble grouping
        var linesByPanel = new Dictionary<int, List<OcrLineBox>>();
        foreach (var line in panelCandidateLines)
        {
            int pIdx = MangaPanelSegmenter.AssignToPanelIndex(
                new RectD(line.X, line.Y, line.Width, line.Height),
                orderedPanels);
            if (!linesByPanel.TryGetValue(pIdx, out var bucket))
            {
                bucket = new List<OcrLineBox>();
                linesByPanel[pIdx] = bucket;
            }
            bucket.Add(line);
        }

        // Only count panels that actually have text; if <= 1 non-empty panel, fall back to single-panel mode (PanelIndex = 0)
        var nonEmptyPanelIds = orderedPanels
            .Select(p => p.PanelIndex)
            .Where(id => linesByPanel.ContainsKey(id) && linesByPanel[id].Count > 0)
            .ToList();

        if (nonEmptyPanelIds.Count < 2)
        {
            return GroupAndSortSingleRegion(validLines, effectiveDirection, sourceLanguage, isKnownWord, panelIndex: 0);
        }

        int sequentialPanelNum = 0;
        int sequentialDialogueNum = 0;
        foreach (int pId in nonEmptyPanelIds)
        {
            sequentialPanelNum++;
            var panelBubbles = GroupAndSortSingleRegion(
                linesByPanel[pId],
                effectiveDirection,
                sourceLanguage,
                isKnownWord,
                panelIndex: sequentialPanelNum);

            foreach (var b in panelBubbles)
            {
                int dialogueIdx = b.Kind == BubbleKind.Dialogue ? ++sequentialDialogueNum : 0;
                finalOrdered.Add(b with { Index = dialogueIdx, PanelIndex = sequentialPanelNum });
            }
        }

        return finalOrdered;
    }

    private static IReadOnlyList<SpeechBubble> GroupAndSortSingleRegion(
        List<OcrLineBox> validLines,
        ReadingDirection effectiveDirection,
        string? sourceLanguage,
        Func<string, bool>? isKnownWord,
        int panelIndex)
    {
        double dialogueH = ComputeDialogueBaselineHeight(validLines);

        // Step 1A: Detect repeated identical 1-word SFX (e.g. "WIPE" + "WIPE" near each other)
        // BEFORE size-splitting, because one copy may be drawn larger than the other.
        var consumedAsSfx = new HashSet<int>();
        var sfxGroups = new List<List<OcrLineBox>>();
        ExtractRepeatedSfxGroups(validLines, dialogueH, consumedAsSfx, sfxGroups);

        var remainingLines = new List<OcrLineBox>();
        for (int i = 0; i < validLines.Count; i++)
        {
            if (!consumedAsSfx.Contains(i))
                remainingLines.Add(validLines[i]);
        }

        // Step 1B: Separate genuinely oversized & spatially isolated lines from normal dialogue
        var oversizedIsolated = new List<OcrLineBox>();
        var dialogueLines = new List<OcrLineBox>();
        if (remainingLines.Count >= 3)
        {
            var normalSized = remainingLines.Where(l => l.Height < dialogueH * 1.65).ToList();
            foreach (var line in remainingLines)
            {
                bool isOversized = line.Height >= dialogueH * 1.65;
                if (isOversized && normalSized.Count > 0 && !IsAttachedToDialogueColumn(line, normalSized, dialogueH))
                    oversizedIsolated.Add(line);
                else
                    dialogueLines.Add(line);
            }

            if (dialogueLines.Count == 0 && sfxGroups.Count == 0)
            {
                dialogueLines.AddRange(oversizedIsolated);
                oversizedIsolated.Clear();
            }
        }
        else
        {
            dialogueLines.AddRange(remainingLines);
        }

        var unsortedBubbles = new List<SpeechBubble>();

        double minDialogueY = dialogueLines.Count > 0
            ? dialogueLines.Min(l => l.Top)
            : double.MaxValue;

        // Add grouped repeated SFX (e.g. "WIPE WIPE") as BubbleKind.Sfx (stays in reading order!)
        foreach (var grp in sfxGroups)
        {
            unsortedBubbles.Add(BuildBubble(0, grp, sourceLanguage, effectiveDirection, preserveLineOrder: false, BubbleKind.Sfx, isKnownWord, panelIndex));
        }

        // Classify each oversized isolated cluster as Chapter Title (top multi-word non-repeated) vs In-Panel SFX
        if (oversizedIsolated.Count > 0)
        {
            double titleH = ComputeDialogueBaselineHeight(oversizedIsolated);
            var overGroups = PartitionByProjectionAndCluster(oversizedIsolated, titleH);
            foreach (var grp in overGroups)
            {
                var built = BuildBubble(0, grp, sourceLanguage, effectiveDirection, preserveLineOrder: false, BubbleKind.TitleOrSfx, isKnownWord, panelIndex);
                bool isTrueTopTitle = panelIndex == 0 && IsTrueChapterTitle(built, minDialogueY, dialogueH);
                unsortedBubbles.Add(isTrueTopTitle ? built : built with { Kind = BubbleKind.Sfx });
            }
        }

        if (dialogueLines.Count > 0)
        {
            double refinedDialogueH = ComputeDialogueBaselineHeight(dialogueLines);
            var dialogueGroups = PartitionByProjectionAndCluster(dialogueLines, refinedDialogueH);
            dialogueGroups = AbsorbSingleLineOrphans(dialogueGroups, refinedDialogueH);
            foreach (var grp in dialogueGroups)
            {
                unsortedBubbles.Add(BuildBubble(0, grp, sourceLanguage, effectiveDirection, preserveLineOrder: false, BubbleKind.Dialogue, isKnownWord, panelIndex));
            }
        }

        return SortBubblesInReadingOrder(unsortedBubbles, effectiveDirection);
    }

    private static void ExtractRepeatedSfxGroups(
        List<OcrLineBox> lines,
        double dialogueH,
        HashSet<int> consumed,
        List<List<OcrLineBox>> sfxGroups)
    {
        // Identify standalone 1-word ALL-CAPS / katakana SFX candidates (e.g. "WIPE", "RUB", "THUMP")
        var candidatesByWord = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < lines.Count; i++)
        {
            string word = lines[i].Text.Trim().TrimEnd('!', '~', '.');
            if (!IsStandaloneSfxWord(word))
                continue;

            // Skip if this line is tightly embedded vertically inside a normal multi-line dialogue bubble
            if (IsTightlyInsideDialogueColumn(i, lines, dialogueH))
                continue;

            if (!candidatesByWord.TryGetValue(word, out var idxList))
            {
                idxList = new List<int>();
                candidatesByWord[word] = idxList;
            }
            idxList.Add(i);
        }

        double maxSfxPairDist = Math.Max(48.0, dialogueH * 6.0);
        foreach (var kv in candidatesByWord)
        {
            var indices = kv.Value;
            if (indices.Count < 2)
                continue;

            // Group nearby identical SFX words into a single SFX cluster (e.g. "WIPE" + "WIPE" -> "WIPE WIPE")
            var visited = new HashSet<int>();
            foreach (int start in indices)
            {
                if (visited.Contains(start))
                    continue;

                var cluster = new List<int> { start };
                visited.Add(start);
                bool added;
                do
                {
                    added = false;
                    foreach (int other in indices)
                    {
                        if (visited.Contains(other))
                            continue;

                        bool nearAny = cluster.Any(cIdx =>
                        {
                            var a = lines[cIdx];
                            var b = lines[other];
                            double dx = Math.Max(0, Math.Max(a.Left - b.Right, b.Left - a.Right));
                            double dy = Math.Max(0, Math.Max(a.Top - b.Bottom, b.Top - a.Bottom));
                            return dx <= maxSfxPairDist && dy <= maxSfxPairDist;
                        });
                        if (nearAny)
                        {
                            cluster.Add(other);
                            visited.Add(other);
                            added = true;
                        }
                    }
                }
                while (added);

                if (cluster.Count >= 2)
                {
                    var groupBoxes = new List<OcrLineBox>(cluster.Count);
                    foreach (int idx in cluster)
                    {
                        consumed.Add(idx);
                        groupBoxes.Add(lines[idx]);
                    }
                    sfxGroups.Add(groupBoxes);
                }
            }
        }
    }

    private static bool IsStandaloneSfxWord(string word)
    {
        if (string.IsNullOrWhiteSpace(word) || word.Contains(' '))
            return false;
        if (word.Length < 2 || word.Length > 14)
            return false;
        // ALL-CAPS English SFX (e.g. "WIPE", "BAM", "THUD") or Katakana SFX
        bool allCapsLatin = word.All(c => (c >= 'A' && c <= 'Z') || c == '-');
        bool allKatakana = word.All(c => (c >= '\u30A0' && c <= '\u30FF') || c == 'ー');
        return allCapsLatin || allKatakana;
    }

    private static bool IsTightlyInsideDialogueColumn(int idx, List<OcrLineBox> lines, double dialogueH)
    {
        var target = lines[idx];
        string targetWord = target.Text.Trim().TrimEnd('!', '~', '.');
        for (int j = 0; j < lines.Count; j++)
        {
            if (j == idx)
                continue;
            var other = lines[j];
            string otherWord = other.Text.Trim().TrimEnd('!', '~', '.');
            if (string.Equals(targetWord, otherWord, StringComparison.OrdinalIgnoreCase))
                continue;

            double vGap = Math.Max(0, Math.Max(target.Top - other.Bottom, other.Top - target.Bottom));
            double hOverlap = Math.Min(target.Right, other.Right) - Math.Max(target.Left, other.Left);
            if (vGap <= dialogueH * 0.75 && hOverlap > 0)
                return true;
        }
        return false;
    }

    private static bool IsTrueChapterTitle(SpeechBubble bubble, double minDialogueY, double dialogueH)
    {
        // A true chapter/panel title sits at or above the top of dialogue bubbles (outside the dialogue flow).
        // Supports BOTH multi-word titles ("DISCOUNT NIPPLES") AND single-word chapter titles ("PRESIDENT")
        // when strictly above the dialogue and not an exclamation SFX ("BAM!").
        if (bubble.Bounds.Y > minDialogueY + dialogueH * 0.5)
            return false;

        string trimmed = bubble.Text.Trim();
        if (trimmed.EndsWith("!", StringComparison.Ordinal) || trimmed.EndsWith("~", StringComparison.Ordinal))
            return false;

        string[] words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return false;

        // Multi-word non-repeated banner at top (e.g. "DISCOUNT NIPPLES")
        if (words.Length >= 2)
        {
            var distinctWords = words
                .Select(w => w.TrimEnd('!', '~', '.'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            return distinctWords >= 2;
        }

        // Single-word oversized header strictly above dialogue (e.g. "PRESIDENT", "PROLOGUE", "EPILOGUE")
        return bubble.Bounds.Y + bubble.Bounds.Height <= minDialogueY + dialogueH * 0.35
               && words[0].Length >= 4;
    }

    private static bool IsAttachedToDialogueColumn(OcrLineBox candidate, List<OcrLineBox> normalLines, double dialogueH)
    {
        foreach (var other in normalLines)
        {
            double vGap = Math.Max(0, Math.Max(candidate.Top - other.Bottom, other.Top - candidate.Bottom));
            if (vGap > dialogueH * 0.90)
                continue;

            double hOverlap = Math.Min(candidate.Right, other.Right) - Math.Max(candidate.Left, other.Left);
            if (hOverlap <= 0)
                continue;

            if (candidate.Width <= other.Width * 1.75)
                return true;
        }
        return false;
    }

    public static IReadOnlyList<SpeechBubble> MergeAdjacent(
        IReadOnlyList<SpeechBubble> bubbles,
        int firstIndexZeroBased,
        string? sourceLanguage,
        Func<string, bool>? isKnownWord = null)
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
                result.Add(BuildBubble(0, combinedLines, sourceLanguage, ReadingDirection.RightToLeft, preserveLineOrder: true, mergedKind, isKnownWord, bubbles[i].PanelIndex));
                i++;
            }
            else
            {
                result.Add(bubbles[i]);
            }
        }

        return RenumberDialogueBubbles(result);
    }

    public static IReadOnlyList<SpeechBubble> SplitBubbleAtLine(
        IReadOnlyList<SpeechBubble> bubbles,
        int bubbleIndexZeroBased,
        int splitAtLineIndex,
        string? sourceLanguage,
        Func<string, bool>? isKnownWord = null)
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
                result.Add(BuildBubble(0, firstPart, sourceLanguage, ReadingDirection.RightToLeft, preserveLineOrder: true, target.Kind, isKnownWord, target.PanelIndex));
                result.Add(BuildBubble(0, secondPart, sourceLanguage, ReadingDirection.RightToLeft, preserveLineOrder: true, target.Kind, isKnownWord, target.PanelIndex));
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
            int idx = b.Kind == BubbleKind.Dialogue ? ++dialogueNum : 0;
            numbered.Add(b with { Index = idx });
        }
        return numbered;
    }

    /// <summary>
    /// Joins OCR lines strictly within a single vertical sub-column, rejoining hyphenated words
    /// (including "-", "--", "- -", "/--") and validating against the offline dictionary / length
    /// guard so monster tokens like "UNDERLASCISTANDVIOUS" are NEVER created.
    /// </summary>
    public static string JoinLinesWithHyphenFix(
        IReadOnlyList<string> lines,
        string? sourceLanguage = null,
        Func<string, bool>? isKnownWord = null)
    {
        return JoinLinesWithHyphenFix(lines, sourceLanguage, isKnownWord, out _);
    }

    public static string JoinLinesWithHyphenFix(
        IReadOnlyList<string> lines,
        string? sourceLanguage,
        Func<string, bool>? isKnownWord,
        out bool hasSuspiciousSplit)
    {
        hasSuspiciousSplit = false;
        if (lines == null || lines.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        bool isCjk = IsCjkLanguage(sourceLanguage);

        foreach (string raw in lines)
        {
            string line = NormalizeIntraLineHyphens(StripStrayOcrDigits(raw), isKnownWord, ref hasSuspiciousSplit);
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
                string leftWord = TrailingWordBeforeHyphenRegex.Match(current).Groups[1].Value;
                string rightWord = LeadingWordRegex.Match(line).Groups[1].Value;
                string candidate = leftWord + rightWord;

                if (IsValidHyphenJoin(candidate, isKnownWord))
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
                else
                {
                    // Suspicious / abnormally long non-dictionary join: keep pieces separate instead of making a monster token
                    hasSuspiciousSplit = true;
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

        string cleaned = NormalizeIntraLineHyphens(sb.ToString(), isKnownWord, ref hasSuspiciousSplit);
        return NormalizeComicOcrText(cleaned, isKnownWord);
    }

    private static readonly Regex ComicWordRegex = new(@"\b[A-Za-z]{2,}\b", RegexOptions.Compiled);
    private static readonly HashSet<string> CommonGluedPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "NO", "SO", "DO", "GO", "TO", "IN", "ON", "IF", "OR", "AS", "AT", "BY", "OF", "UP",
        "WE", "HE", "ME", "MY", "AM", "IS", "BE", "BUT", "AND", "NOT", "FOR", "NOW", "HOW", "WHY", "YES", "YET", "DID", "CAN", "WAS"
    };

    /// <summary>
    /// Normalizes OCR glitches inside predominantly ALL-CAPS comic dialogue:
    /// 1) Fixes stray mixed-case OCR noise like "sO" -> "SO", "YOu" -> "YOU" (preserves intentional Title Case like "Iyaa~", "Paisen").
    /// 2) Splits common glued tokens like "NOI" -> "NO I" when the glued token is not a valid dictionary word
    ///    and both split parts are common English words.
    /// </summary>
    public static string NormalizeComicOcrText(string text, Func<string, bool>? isKnownWord = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var wordMatches = ComicWordRegex.Matches(text);
        if (wordMatches.Count == 0)
            return text;

        int allCapsCount = 0;
        foreach (Match m in wordMatches)
        {
            if (m.Value.All(char.IsUpper))
                allCapsCount++;
        }

        bool isPredominantlyAllCaps = allCapsCount * 2 >= wordMatches.Count;

        return ComicWordRegex.Replace(text, m =>
        {
            string w = m.Value;

            // 1) Fix OCR case glitch in ALL-CAPS bubbles: e.g. "sO" -> "SO", "YOu" -> "YOU", "iT" -> "IT"
            if (isPredominantlyAllCaps && w.Any(char.IsUpper) && w.Any(char.IsLower))
            {
                bool startsLowerHasUpper = char.IsLower(w[0]) && w.Any(char.IsUpper);
                bool hasMultipleUppers = w.Count(char.IsUpper) >= 2;
                if (startsLowerHasUpper || hasMultipleUppers)
                {
                    w = w.ToUpperInvariant();
                }
            }

            // 2) Split glued OCR tokens where thin "I" merges with preceding word: "NOI" -> "NO I", "SOI" -> "SO I", "BUTI" -> "BUT I"
            if (w.Length >= 3 && w.Length <= 5 && w.All(char.IsUpper) && w[^1] == 'I')
            {
                string prefix = w[..^1];
                bool isAlreadyValidWord = isKnownWord != null && isKnownWord(w);
                if (!isAlreadyValidWord && CommonGluedPrefixes.Contains(prefix))
                {
                    return $"{prefix} I";
                }
            }

            return w;
        });
    }

    private static bool IsValidHyphenJoin(string candidate, Func<string, bool>? isKnownWord)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return false;

        // Hard sanity cap: English comic words joined across lines are never 18+ chars unless verified in dictionary
        if (candidate.Length >= 15)
        {
            return isKnownWord != null && isKnownWord(candidate);
        }

        // For 12..14 chars, if dictionary is available and explicitly rejects a non-word, guard against gibberish
        if (candidate.Length >= 13 && isKnownWord != null && !isKnownWord(candidate))
        {
            return false;
        }

        return true;
    }

    private static string NormalizeIntraLineHyphens(string text, Func<string, bool>? isKnownWord, ref bool hasSuspiciousSplit)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        bool suspicious = hasSuspiciousSplit;
        string prev;
        string curr = text;
        do
        {
            prev = curr;
            curr = IntraLineSpacedHyphenRegex.Replace(prev, m =>
            {
                string candidate = m.Groups[1].Value + m.Groups[2].Value;
                if (IsValidHyphenJoin(candidate, isKnownWord))
                    return candidate;

                suspicious = true;
                return m.Groups[1].Value + " " + m.Groups[2].Value;
            });
        }
        while (!string.Equals(curr, prev, StringComparison.Ordinal));

        hasSuspiciousSplit = suspicious;
        return curr;
    }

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

        // 1) Column priority: cut on genuine inter-bubble vertical whitespace gutters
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

        // 2) Row gutter: split vertically stacked bubbles (e.g. Left-Top [3] vs Left-Bottom [4])
        // Normal intra-bubble line spacing is ~0.2-0.55x H; inter-bubble vertical gap is >= 0.95x H.
        double minRowGap = Math.Max(11.0, refH * 0.95);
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

    private static List<List<OcrLineBox>> ClusterLeafCohesive(List<OcrLineBox> lines, double refH)
    {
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

        // Tight enough to keep Left-Top/Left-Bottom and side-by-side speech bubbles (e.g. "OKAY..." vs "HEY...") separate,
        // while keeping normal intra-bubble spacing and close double-lobe sub-columns together.
        double maxVGap = Math.Max(9.0, refH * 0.88);
        double maxSameBubbleHGap = Math.Max(10.0, refH * 0.72);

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
                    if (hGap <= maxSameBubbleHGap)
                        Union(i, j);
                }
                else
                {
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

                    if (vGap <= refH * 0.95 && (hOverlap > 0 || hGap <= refH * 0.55))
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
        BubbleKind kind = BubbleKind.Dialogue,
        Func<string, bool>? isKnownWord = null,
        int panelIndex = 0)
    {
        bool suspicious = false;
        List<OcrLineBox> orderedLines;
        string joined;

        if (preserveLineOrder)
        {
            orderedLines = lines.ToList();
            joined = JoinLinesWithHyphenFix(orderedLines.Select(l => l.Text).ToList(), sourceLanguage, isKnownWord, out suspicious);
        }
        else
        {
            // Mandatory order:
            // 1) Split into vertical sub-columns FIRST
            // 2) Sort lines top-to-bottom within EACH sub-column
            // 3) Rejoin hyphens STRICTLY WITHIN each sub-column (never across sub-column boundaries!)
            // 4) Concatenate sub-column texts in reading order (Right sub-column first for RightToLeft)
            var subColumns = SplitIntoOrderedSubColumns(lines, direction);
            orderedLines = subColumns.SelectMany(c => c).ToList();

            var subTexts = new List<string>(subColumns.Count);
            foreach (var col in subColumns)
            {
                string colText = JoinLinesWithHyphenFix(col.Select(l => l.Text).ToList(), sourceLanguage, isKnownWord, out bool colSuspicious);
                if (colSuspicious)
                    suspicious = true;
                if (!string.IsNullOrWhiteSpace(colText))
                    subTexts.Add(colText);
            }

            joined = string.Join(" ", subTexts);
        }

        double minX = orderedLines.Min(l => l.Left);
        double minY = orderedLines.Min(l => l.Top);
        double maxX = orderedLines.Max(l => l.Right);
        double maxY = orderedLines.Max(l => l.Bottom);

        return new SpeechBubble(index, orderedLines, joined, new RectD(minX, minY, maxX - minX, maxY - minY), kind, suspicious, panelIndex);
    }

    /// <summary>
    /// Splits lines inside a bubble into ordered vertical sub-columns using vertical whitespace
    /// gutter detection (and side-by-side pair midpoints for bridged bubbles).
    /// Returns sub-columns ordered in reading direction (Right -> Left for RightToLeft),
    /// with lines inside each sub-column sorted top-to-bottom.
    /// </summary>
    public static List<List<OcrLineBox>> SplitIntoOrderedSubColumns(IReadOnlyList<OcrLineBox> lines, ReadingDirection direction)
    {
        if (lines.Count <= 1)
            return new List<List<OcrLineBox>> { lines.ToList() };

        var list = lines.ToList();
        double refH = ComputeDialogueBaselineHeight(list);

        // 1) Clean vertical whitespace gutter inside the bubble (X projection profile)
        double minSubColGap = Math.Max(2.0, refH * 0.12);
        if (TryFindWidestProjectionCut(list, l => l.Left, l => l.Right, minSubColGap, out double cutX))
        {
            var left = list.Where(l => l.CenterX < cutX).ToList();
            var right = list.Where(l => l.CenterX >= cutX).ToList();
            if (left.Count > 0 && right.Count > 0 && (left.Count >= 2 || right.Count >= 2))
            {
                var leftCols = SplitIntoOrderedSubColumns(left, direction);
                var rightCols = SplitIntoOrderedSubColumns(right, direction);
                var combined = new List<List<OcrLineBox>>(leftCols.Count + rightCols.Count);
                if (direction == ReadingDirection.RightToLeft)
                {
                    combined.AddRange(rightCols);
                    combined.AddRange(leftCols);
                }
                else
                {
                    combined.AddRange(leftCols);
                    combined.AddRange(rightCols);
                }
                return combined;
            }
        }

        // 2) Bridged 2-column bubble (one wide line spans over/under two side-by-side sub-columns):
        // Even 1 overlapping side-by-side pair is enough to locate the vertical gutter midpoint!
        var midpoints = new List<double>();
        for (int i = 0; i < list.Count; i++)
        {
            for (int j = i + 1; j < list.Count; j++)
            {
                var a = list[i];
                var b = list[j];
                double vOv = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
                if (vOv < Math.Min(a.Height, b.Height) * 0.30)
                    continue;

                var leftBox = a.Left <= b.Left ? a : b;
                var rightBox = a.Left <= b.Left ? b : a;
                double hGap = rightBox.Left - leftBox.Right;
                if (hGap >= 1.5)
                {
                    midpoints.Add((leftBox.Right + rightBox.Left) * 0.5);
                }
            }
        }

        if (midpoints.Count >= 1)
        {
            midpoints.Sort();
            double splitX = midpoints[midpoints.Count / 2];

            var topBridge = new List<OcrLineBox>();
            var bottomBridge = new List<OcrLineBox>();
            var leftCol = new List<OcrLineBox>();
            var rightCol = new List<OcrLineBox>();

            // Assign lines strictly to Left or Right sub-column by CenterX vs splitX.
            // NEVER dump a middle-Y line into bottomBridge just because its edge slightly crosses splitX!
            var clearlySideLines = list.Where(l => l.Right <= splitX + refH * 0.35 || l.Left >= splitX - refH * 0.35).ToList();
            double minSubY = clearlySideLines.Count > 0 ? clearlySideLines.Min(l => l.Top) : double.MinValue;
            double maxSubBottom = clearlySideLines.Count > 0 ? clearlySideLines.Max(l => l.Bottom) : double.MaxValue;

            foreach (var l in list)
            {
                bool wideStraddle = l.Left < splitX - refH * 0.45 && l.Right > splitX + refH * 0.45;
                if (wideStraddle && l.Bottom <= minSubY + 2)
                {
                    topBridge.Add(l);
                }
                else if (wideStraddle && l.Top >= maxSubBottom - 2)
                {
                    bottomBridge.Add(l);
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
                var result = new List<List<OcrLineBox>>();
                if (topBridge.Count > 0)
                    result.Add(topBridge.OrderBy(l => l.Top).ThenBy(l => l.Left).ToList());

                var oLeft = leftCol.OrderBy(l => l.Top).ThenBy(l => l.Left).ToList();
                var oRight = rightCol.OrderBy(l => l.Top).ThenBy(l => l.Left).ToList();
                if (direction == ReadingDirection.RightToLeft)
                {
                    result.Add(oRight);
                    result.Add(oLeft);
                }
                else
                {
                    result.Add(oLeft);
                    result.Add(oRight);
                }

                if (bottomBridge.Count > 0)
                    result.Add(bottomBridge.OrderBy(l => l.Top).ThenBy(l => l.Left).ToList());

                return result;
            }
        }

        return new List<List<OcrLineBox>>
        {
            list.OrderBy(l => l.Top).ThenBy(l => l.Left).ToList()
        };
    }

    public static List<OcrLineBox> OrderLinesInsideBubble(IReadOnlyList<OcrLineBox> lines, ReadingDirection direction)
    {
        return SplitIntoOrderedSubColumns(lines, direction).SelectMany(c => c).ToList();
    }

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
        // Dialogue AND in-panel SFX are sorted TOGETHER in reading order; only Dialogue is numbered 1..N
        var inPanelItems = bubbles.Where(b => b.Kind != BubbleKind.TitleOrSfx).ToList();

        var ordered = new List<SpeechBubble>(bubbles.Count);

        // True chapter titles ALWAYS appear FIRST (unnumbered, Index = 0)
        foreach (var t in titles)
            ordered.Add(t with { Index = 0 });

        int dialogueNum = 0;

        if (inPanelItems.Count > 0)
        {
            var rowTiers = SplitIntoHorizontalRowTiers(inPanelItems);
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

                    foreach (var item in col)
                    {
                        int idx = item.Kind == BubbleKind.Dialogue ? ++dialogueNum : 0;
                        ordered.Add(item with { Index = idx });
                    }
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
