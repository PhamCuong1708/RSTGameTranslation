using System;
using RSTGameTranslation.Learning.Core.Models;

namespace RSTGameTranslation.Learning.Core.RegionTranslate;

/// <summary>
/// Computes a non-overlapping side position for the Region Translation Popup
/// relative to the user's dragged selection rectangle so the original comic
/// speech bubble is never obscured when screen space permits.
/// Priority order: Right -> Left -> Below -> Above.
/// </summary>
public static class RegionPopupPlacer
{
    public static RectD ComputeSidePopupRect(
        RectD selectionRect,
        double popupWidth,
        double popupHeight,
        RectD workArea,
        double gap = 12.0)
    {
        double w = Math.Min(Math.Max(120, popupWidth), Math.Max(120, workArea.Width));
        double h = Math.Min(Math.Max(100, popupHeight), Math.Max(100, workArea.Height));

        double workRight = workArea.X + workArea.Width;
        double workBottom = workArea.Y + workArea.Height;
        double selRight = selectionRect.X + selectionRect.Width;
        double selBottom = selectionRect.Y + selectionRect.Height;

        // 1. Try placing to the RIGHT of the selection
        if (selRight + gap + w <= workRight)
        {
            double y = Clamp(selectionRect.Y, workArea.Y, workBottom - h);
            return new RectD(selRight + gap, y, w, h);
        }

        // 2. Try placing to the LEFT of the selection
        if (selectionRect.X - gap - w >= workArea.X)
        {
            double y = Clamp(selectionRect.Y, workArea.Y, workBottom - h);
            return new RectD(selectionRect.X - gap - w, y, w, h);
        }

        // 3. Try placing BELOW the selection
        if (selBottom + gap + h <= workBottom)
        {
            double x = Clamp(selectionRect.X, workArea.X, workRight - w);
            return new RectD(x, selBottom + gap, w, h);
        }

        // 4. Try placing ABOVE the selection
        if (selectionRect.Y - gap - h >= workArea.Y)
        {
            double x = Clamp(selectionRect.X, workArea.X, workRight - w);
            return new RectD(x, selectionRect.Y - gap - h, w, h);
        }

        // Fallback: pick whichever side (right or left) leaves more clearance, clamped to workArea
        double spaceRight = workRight - selRight;
        double spaceLeft = selectionRect.X - workArea.X;
        double fallbackX = spaceRight >= spaceLeft
            ? Clamp(selRight + gap, workArea.X, workRight - w)
            : Clamp(selectionRect.X - gap - w, workArea.X, workRight - w);
        double fallbackY = Clamp(selectionRect.Y, workArea.Y, workBottom - h);
        return new RectD(fallbackX, fallbackY, w, h);
    }

    public static bool RectsOverlap(RectD a, RectD b)
    {
        return a.X < b.X + b.Width &&
               a.X + a.Width > b.X &&
               a.Y < b.Y + b.Height &&
               a.Y + a.Height > b.Y;
    }

    private static double Clamp(double value, double min, double max)
    {
        if (max < min) return min;
        return Math.Max(min, Math.Min(max, value));
    }
}
