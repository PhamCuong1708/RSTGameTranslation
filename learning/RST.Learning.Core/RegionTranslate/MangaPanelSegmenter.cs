using System;
using System.Collections.Generic;
using System.Linq;
using RSTGameTranslation.Learning.Core.Models;

namespace RSTGameTranslation.Learning.Core.RegionTranslate;

/// <summary>
/// A detected comic/manga panel bounding box in region-relative pixel coordinates,
/// with its 1-based reading order index.
/// </summary>
public sealed record PanelRect(
    int PanelIndex,
    RectD Bounds);

/// <summary>
/// Pure-C#, zero-dependency manga/comic panel segmenter operating on a grayscale pixel buffer.
/// Detects white/black inter-panel gutters via recursive XY-Cut projection profiles (allowing
/// minor speech-bubble / artwork bleed across panel borders), validates that each panel has
/// sufficient dimensions and ink content, and orders panels hierarchically in manga reading order
/// (default Right-to-Left, top-to-bottom).
/// Falls back cleanly (returns empty) when fewer than 2 reliable panels are detected.
/// </summary>
public static class MangaPanelSegmenter
{
    private const int MaxDepth = 5;
    private const int MaxPanels = 16;

    /// <summary>
    /// Segments a grayscale image (row-major, 1 byte per pixel, 0=black..255=white) into
    /// ordered panels in the original coordinate space (scaled by scaleToOriginal).
    /// Returns an empty list if fewer than 2 reliable panels are detected.
    /// </summary>
    public static IReadOnlyList<PanelRect> DetectAndSortPanels(
        byte[] gray,
        int width,
        int height,
        ReadingDirection direction,
        double scaleToOriginal = 1.0)
    {
        if (gray == null || width < 64 || height < 64 || gray.Length < width * height)
            return Array.Empty<PanelRect>();

        byte bgLuma = EstimateBackgroundLuminance(gray, width, height);
        bool isLightBackground = bgLuma >= 128;

        int minPanelW = Math.Max(24, (int)(width * 0.12));
        int minPanelH = Math.Max(24, (int)(height * 0.12));
        int minGutterPx = Math.Max(3, (int)(Math.Min(width, height) * 0.008));

        var rawPanels = new List<IntRect>();
        RecursiveCut(
            gray, width, height,
            new IntRect(0, 0, width, height),
            bgLuma, isLightBackground,
            minPanelW, minPanelH, minGutterPx,
            depth: 0,
            rawPanels);

        // Trim outer page margins tightly around ink inside each panel
        var trimmed = new List<RectD>();
        foreach (var p in rawPanels)
        {
            var tight = TrimBackgroundMargin(gray, width, p, bgLuma, isLightBackground);
            if (tight.Width < minPanelW * 0.75 || tight.Height < minPanelH * 0.75)
                continue;
            if (!HasSufficientInk(gray, width, tight, bgLuma, isLightBackground))
                continue;

            trimmed.Add(new RectD(
                tight.X * scaleToOriginal,
                tight.Y * scaleToOriginal,
                tight.Width * scaleToOriginal,
                tight.Height * scaleToOriginal));
        }

        // Only enable hierarchical panel mode when >= 2 reliable panels are found
        if (trimmed.Count < 2)
            return Array.Empty<PanelRect>();

        return SortPanelsInReadingOrder(trimmed, direction);
    }

    /// <summary>
    /// Sorts an explicit list of panel rectangles in hierarchical manga/comic reading order:
    /// - Splits panels into horizontal row tiers ONLY when a full-width horizontal separation
    ///   exists between upper and lower panels.
    /// - Within each row tier, groups vertically stacked panels in the same column, sorts columns
    ///   by reading direction (Right-to-Left for manga, Left-to-Right for Western/webtoon), and
    ///   reads each column top-to-bottom.
    /// Thus a tall Right panel is always read completely before a narrow Left panel beside it.
    /// </summary>
    public static IReadOnlyList<PanelRect> SortPanelsInReadingOrder(
        IReadOnlyList<RectD> panels,
        ReadingDirection direction)
    {
        if (panels == null || panels.Count == 0)
            return Array.Empty<PanelRect>();

        if (panels.Count == 1)
            return new[] { new PanelRect(1, panels[0]) };

        var tiers = SplitPanelsIntoRowTiers(panels);
        var ordered = new List<PanelRect>(panels.Count);

        foreach (var tier in tiers)
        {
            var columns = GroupPanelsIntoColumns(tier);

            if (direction == ReadingDirection.RightToLeft)
            {
                columns.Sort((a, b) =>
                {
                    double rightA = a.Max(r => r.X + r.Width);
                    double rightB = b.Max(r => r.X + r.Width);
                    int cmp = rightB.CompareTo(rightA);
                    return cmp != 0 ? cmp : a.Min(r => r.Y).CompareTo(b.Min(r => r.Y));
                });
            }
            else
            {
                columns.Sort((a, b) =>
                {
                    double leftA = a.Min(r => r.X);
                    double leftB = b.Min(r => r.X);
                    int cmp = leftA.CompareTo(leftB);
                    return cmp != 0 ? cmp : a.Min(r => r.Y).CompareTo(b.Min(r => r.Y));
                });
            }

            foreach (var col in columns)
            {
                col.Sort((a, b) =>
                {
                    int cmpY = a.Y.CompareTo(b.Y);
                    if (cmpY != 0) return cmpY;
                    return direction == ReadingDirection.RightToLeft
                        ? (b.X + b.Width).CompareTo(a.X + a.Width)
                        : a.X.CompareTo(b.X);
                });

                foreach (var rect in col)
                    ordered.Add(new PanelRect(ordered.Count + 1, rect));
            }
        }

        return ordered;
    }

    /// <summary>
    /// Deterministically assigns a box (bubble or OCR line) to the best-matching panel:
    /// 1) Panel containing the box's center (tie-break: largest overlap area, then smaller panel, then PanelIndex).
    /// 2) Panel with largest intersection area (for boxes straddling a panel border).
    /// 3) Nearest panel by Euclidean distance from box center to panel rectangle.
    /// </summary>
    public static int AssignToPanelIndex(RectD box, IReadOnlyList<PanelRect> panels)
    {
        if (panels == null || panels.Count == 0)
            return 0;

        double cx = box.X + box.Width * 0.5;
        double cy = box.Y + box.Height * 0.5;

        // 1) Center-in-panel check
        PanelRect? bestCenter = null;
        double bestCenterOverlap = -1;
        double bestCenterArea = double.MaxValue;

        foreach (var p in panels)
        {
            if (cx >= p.Bounds.X && cx <= p.Bounds.X + p.Bounds.Width &&
                cy >= p.Bounds.Y && cy <= p.Bounds.Y + p.Bounds.Height)
            {
                double ov = ComputeOverlapArea(box, p.Bounds);
                double area = p.Bounds.Width * p.Bounds.Height;
                if (ov > bestCenterOverlap + 0.5 ||
                    (Math.Abs(ov - bestCenterOverlap) <= 0.5 && area < bestCenterArea))
                {
                    bestCenterOverlap = ov;
                    bestCenterArea = area;
                    bestCenter = p;
                }
            }
        }

        if (bestCenter != null)
            return bestCenter.PanelIndex;

        // 2) Largest overlap area (for bubbles sitting on a panel border)
        PanelRect? bestOverlapPanel = null;
        double maxOverlap = 0;
        foreach (var p in panels)
        {
            double ov = ComputeOverlapArea(box, p.Bounds);
            if (ov > maxOverlap)
            {
                maxOverlap = ov;
                bestOverlapPanel = p;
            }
        }

        if (bestOverlapPanel != null && maxOverlap > 0)
            return bestOverlapPanel.PanelIndex;

        // 3) Deterministic nearest-panel fallback
        PanelRect nearest = panels[0];
        double minDistSq = double.MaxValue;
        foreach (var p in panels)
        {
            double dx = Math.Max(0, Math.Max(p.Bounds.X - cx, cx - (p.Bounds.X + p.Bounds.Width)));
            double dy = Math.Max(0, Math.Max(p.Bounds.Y - cy, cy - (p.Bounds.Y + p.Bounds.Height)));
            double distSq = dx * dx + dy * dy;
            if (distSq < minDistSq)
            {
                minDistSq = distSq;
                nearest = p;
            }
        }

        return nearest.PanelIndex;
    }

    private static void RecursiveCut(
        byte[] gray,
        int imgW,
        int imgH,
        IntRect rect,
        byte bgLuma,
        bool isLightBg,
        int minPanelW,
        int minPanelH,
        int minGutterPx,
        int depth,
        List<IntRect> output)
    {
        if (depth >= MaxDepth || output.Count >= MaxPanels)
        {
            output.Add(rect);
            return;
        }

        // First trim outer background margins of this sub-region so gutters are internal
        IntRect inner = TrimBackgroundMargin(gray, imgW, rect, bgLuma, isLightBg);
        if (inner.Width < minPanelW || inner.Height < minPanelH)
        {
            output.Add(rect);
            return;
        }

        // Search for best internal vertical gutter and best internal horizontal gutter
        bool hasVert = TryFindBestVerticalGutter(gray, imgW, inner, bgLuma, isLightBg, minPanelW, minGutterPx, out int cutX, out double vertScore);
        bool hasHoriz = TryFindBestHorizontalGutter(gray, imgW, inner, bgLuma, isLightBg, minPanelH, minGutterPx, out int cutY, out double horizScore);

        if (!hasVert && !hasHoriz)
        {
            output.Add(inner);
            return;
        }

        // Prefer the stronger/cleaner gutter cut
        bool cutVertically = hasVert && (!hasHoriz || vertScore >= horizScore);
        if (cutVertically)
        {
            var left = new IntRect(inner.X, inner.Y, cutX - inner.X, inner.Height);
            var right = new IntRect(cutX, inner.Y, inner.Right - cutX, inner.Height);
            RecursiveCut(gray, imgW, imgH, left, bgLuma, isLightBg, minPanelW, minPanelH, minGutterPx, depth + 1, output);
            RecursiveCut(gray, imgW, imgH, right, bgLuma, isLightBg, minPanelW, minPanelH, minGutterPx, depth + 1, output);
        }
        else
        {
            var top = new IntRect(inner.X, inner.Y, inner.Width, cutY - inner.Y);
            var bottom = new IntRect(inner.X, cutY, inner.Width, inner.Bottom - cutY);
            RecursiveCut(gray, imgW, imgH, top, bgLuma, isLightBg, minPanelW, minPanelH, minGutterPx, depth + 1, output);
            RecursiveCut(gray, imgW, imgH, bottom, bgLuma, isLightBg, minPanelW, minPanelH, minGutterPx, depth + 1, output);
        }
    }

    private static bool TryFindBestVerticalGutter(
        byte[] gray,
        int imgW,
        IntRect rect,
        byte bgLuma,
        bool isLightBg,
        int minPanelW,
        int minGutterPx,
        out int cutX,
        out double score)
    {
        cutX = 0;
        score = 0;
        if (rect.Width < minPanelW * 2 + minGutterPx)
            return false;

        int startX = rect.X + minPanelW;
        int endX = rect.Right - minPanelW;
        if (endX <= startX)
            return false;

        // A column is a gutter column if >= 91% of its pixels match the page background
        const double gutterFillThreshold = 0.91;
        int runStart = -1;
        double bestScore = 0;
        int bestCut = 0;

        for (int x = startX; x <= endX; x++)
        {
            bool isGutterCol = x < endX && ComputeColumnBgFraction(gray, imgW, rect, x, bgLuma, isLightBg) >= gutterFillThreshold;
            if (isGutterCol)
            {
                if (runStart < 0)
                    runStart = x;
            }
            else if (runStart >= 0)
            {
                int runLen = x - runStart;
                if (runLen >= minGutterPx)
                {
                    int mid = runStart + runLen / 2;
                    // Bonus if dark panel border lines flank the gutter
                    double borderBonus = HasDarkVerticalBorderNear(gray, imgW, rect, runStart - 1, runStart - 4, isLightBg)
                                      || HasDarkVerticalBorderNear(gray, imgW, rect, x, x + 3, isLightBg)
                        ? 1.35 : 1.0;
                    double s = runLen * borderBonus;
                    if (s > bestScore)
                    {
                        bestScore = s;
                        bestCut = mid;
                    }
                }
                runStart = -1;
            }
        }

        if (bestScore > 0)
        {
            cutX = bestCut;
            score = bestScore;
            return true;
        }
        return false;
    }

    private static bool TryFindBestHorizontalGutter(
        byte[] gray,
        int imgW,
        IntRect rect,
        byte bgLuma,
        bool isLightBg,
        int minPanelH,
        int minGutterPx,
        out int cutY,
        out double score)
    {
        cutY = 0;
        score = 0;
        if (rect.Height < minPanelH * 2 + minGutterPx)
            return false;

        int startY = rect.Y + minPanelH;
        int endY = rect.Bottom - minPanelH;
        if (endY <= startY)
            return false;

        const double gutterFillThreshold = 0.91;
        int runStart = -1;
        double bestScore = 0;
        int bestCut = 0;

        for (int y = startY; y <= endY; y++)
        {
            bool isGutterRow = y < endY && ComputeRowBgFraction(gray, imgW, rect, y, bgLuma, isLightBg) >= gutterFillThreshold;
            if (isGutterRow)
            {
                if (runStart < 0)
                    runStart = y;
            }
            else if (runStart >= 0)
            {
                int runLen = y - runStart;
                if (runLen >= minGutterPx)
                {
                    int mid = runStart + runLen / 2;
                    double borderBonus = HasDarkHorizontalBorderNear(gray, imgW, rect, runStart - 1, runStart - 4, isLightBg)
                                      || HasDarkHorizontalBorderNear(gray, imgW, rect, y, y + 3, isLightBg)
                        ? 1.35 : 1.0;
                    double s = runLen * borderBonus;
                    if (s > bestScore)
                    {
                        bestScore = s;
                        bestCut = mid;
                    }
                }
                runStart = -1;
            }
        }

        if (bestScore > 0)
        {
            cutY = bestCut;
            score = bestScore;
            return true;
        }
        return false;
    }

    private static double ComputeColumnBgFraction(byte[] gray, int imgW, IntRect rect, int x, byte bgLuma, bool isLightBg)
    {
        int bgCount = 0;
        int total = rect.Height;
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            if (IsBackgroundPixel(gray[y * imgW + x], bgLuma, isLightBg))
                bgCount++;
        }
        return total > 0 ? (double)bgCount / total : 0;
    }

    private static double ComputeRowBgFraction(byte[] gray, int imgW, IntRect rect, int y, byte bgLuma, bool isLightBg)
    {
        int bgCount = 0;
        int total = rect.Width;
        int rowOffset = y * imgW;
        for (int x = rect.X; x < rect.Right; x++)
        {
            if (IsBackgroundPixel(gray[rowOffset + x], bgLuma, isLightBg))
                bgCount++;
        }
        return total > 0 ? (double)bgCount / total : 0;
    }

    private static bool HasDarkVerticalBorderNear(byte[] gray, int imgW, IntRect rect, int xFrom, int xTo, bool isLightBg)
    {
        if (!isLightBg) return false;
        int lo = Math.Max(rect.X, Math.Min(xFrom, xTo));
        int hi = Math.Min(rect.Right - 1, Math.Max(xFrom, xTo));
        for (int x = lo; x <= hi; x++)
        {
            int dark = 0;
            for (int y = rect.Y; y < rect.Bottom; y++)
            {
                if (gray[y * imgW + x] <= 75) dark++;
            }
            if ((double)dark / rect.Height >= 0.45)
                return true;
        }
        return false;
    }

    private static bool HasDarkHorizontalBorderNear(byte[] gray, int imgW, IntRect rect, int yFrom, int yTo, bool isLightBg)
    {
        if (!isLightBg) return false;
        int lo = Math.Max(rect.Y, Math.Min(yFrom, yTo));
        int hi = Math.Min(rect.Bottom - 1, Math.Max(yFrom, yTo));
        for (int y = lo; y <= hi; y++)
        {
            int dark = 0;
            int rowOffset = y * imgW;
            for (int x = rect.X; x < rect.Right; x++)
            {
                if (gray[rowOffset + x] <= 75) dark++;
            }
            if ((double)dark / rect.Width >= 0.45)
                return true;
        }
        return false;
    }

    private static IntRect TrimBackgroundMargin(byte[] gray, int imgW, IntRect rect, byte bgLuma, bool isLightBg)
    {
        int left = rect.X, right = rect.Right - 1, top = rect.Y, bottom = rect.Bottom - 1;
        while (left < right && ComputeColumnBgFraction(gray, imgW, rect, left, bgLuma, isLightBg) >= 0.985) left++;
        while (right > left && ComputeColumnBgFraction(gray, imgW, rect, right, bgLuma, isLightBg) >= 0.985) right--;

        var hTrimmed = new IntRect(left, top, right - left + 1, bottom - top + 1);
        while (top < bottom && ComputeRowBgFraction(gray, imgW, hTrimmed, top, bgLuma, isLightBg) >= 0.985) top++;
        while (bottom > top && ComputeRowBgFraction(gray, imgW, hTrimmed, bottom, bgLuma, isLightBg) >= 0.985) bottom--;

        return new IntRect(left, top, right - left + 1, bottom - top + 1);
    }

    private static bool HasSufficientInk(byte[] gray, int imgW, IntRect rect, byte bgLuma, bool isLightBg)
    {
        int nonBg = 0;
        int total = 0;
        for (int y = rect.Y; y < rect.Bottom; y += 2)
        {
            int rowOffset = y * imgW;
            for (int x = rect.X; x < rect.Right; x += 2)
            {
                total++;
                if (!IsBackgroundPixel(gray[rowOffset + x], bgLuma, isLightBg))
                    nonBg++;
            }
        }
        return total > 0 && (double)nonBg / total >= 0.012;
    }

    private static byte EstimateBackgroundLuminance(byte[] gray, int width, int height)
    {
        // Sample border pixels (top/bottom/left/right 2px strips) to find dominant page gutter color
        var samples = new List<byte>((width + height) * 4);
        for (int x = 0; x < width; x++)
        {
            samples.Add(gray[x]);
            samples.Add(gray[(height - 1) * width + x]);
        }
        for (int y = 0; y < height; y++)
        {
            samples.Add(gray[y * width]);
            samples.Add(gray[y * width + (width - 1)]);
        }

        samples.Sort();
        // 75th percentile handles pages where artwork bleeds onto one edge while gutters are white
        return samples[(int)(samples.Count * 0.75)];
    }

    private static bool IsBackgroundPixel(byte pixel, byte bgLuma, bool isLightBg)
    {
        return isLightBg ? pixel >= Math.Max(220, bgLuma - 22) : pixel <= Math.Min(40, bgLuma + 22);
    }

    private static List<List<RectD>> SplitPanelsIntoRowTiers(IReadOnlyList<RectD> panels)
    {
        var sorted = panels.OrderBy(r => r.Y).ToList();
        var tiers = new List<List<RectD>>();
        var current = new List<RectD> { sorted[0] };
        double currentMaxBottom = sorted[0].Y + sorted[0].Height;

        for (int i = 1; i < sorted.Count; i++)
        {
            var r = sorted[i];
            if (r.Y >= currentMaxBottom - 4)
            {
                tiers.Add(current);
                current = new List<RectD> { r };
                currentMaxBottom = r.Y + r.Height;
            }
            else
            {
                current.Add(r);
                double bottom = r.Y + r.Height;
                if (bottom > currentMaxBottom)
                    currentMaxBottom = bottom;
            }
        }

        tiers.Add(current);
        return tiers;
    }

    private static List<List<RectD>> GroupPanelsIntoColumns(List<RectD> tier)
    {
        var sorted = tier.OrderBy(r => r.X).ToList();
        var columns = new List<List<RectD>>();

        foreach (var r in sorted)
        {
            double rLeft = r.X;
            double rRight = r.X + r.Width;
            double rCenterX = rLeft + r.Width * 0.5;

            List<RectD>? targetCol = null;
            double bestOverlap = 0;

            foreach (var col in columns)
            {
                double colLeft = col.Min(c => c.X);
                double colRight = col.Max(c => c.X + c.Width);
                double colWidth = Math.Max(1, colRight - colLeft);
                double colCenterX = (colLeft + colRight) * 0.5;

                double hOverlap = Math.Min(rRight, colRight) - Math.Max(rLeft, colLeft);
                double minW = Math.Min(r.Width, colWidth);
                double maxW = Math.Max(r.Width, colWidth);

                if (hOverlap >= minW * 0.35 && Math.Abs(rCenterX - colCenterX) <= maxW * 0.55)
                {
                    if (hOverlap > bestOverlap)
                    {
                        bestOverlap = hOverlap;
                        targetCol = col;
                    }
                }
            }

            if (targetCol != null)
                targetCol.Add(r);
            else
                columns.Add(new List<RectD> { r });
        }

        return columns;
    }

    private static double ComputeOverlapArea(RectD a, RectD b)
    {
        double ox = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
        double oy = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
        return ox > 0 && oy > 0 ? ox * oy : 0;
    }

    private readonly record struct IntRect(int X, int Y, int Width, int Height)
    {
        public int Right => X + Width;
        public int Bottom => Y + Height;
    }
}
