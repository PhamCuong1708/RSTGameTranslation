using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using RSTGameTranslation.Learning.Core.Models;

namespace RSTGameTranslation.Learning.Bridge;

/// <summary>
/// Crops the bounding region of a dialogue block from a frozen LearningSnapshot
/// PNG frame and persists it locally under %AppData%\RSTGameTranslation\learning\media\.
/// </summary>
public static class MediaCropStore
{
    public static string SaveBlockCrop(byte[]? framePngBytes, IntRect boundsPixel, string mediaDirectory, int paddingPx = 8)
    {
        if (framePngBytes == null || framePngBytes.Length == 0 || string.IsNullOrWhiteSpace(mediaDirectory))
            return string.Empty;

        try
        {
            Directory.CreateDirectory(mediaDirectory);
            using var ms = new MemoryStream(framePngBytes);
            using var full = new Bitmap(ms);

            int x = Math.Max(0, boundsPixel.X - paddingPx);
            int y = Math.Max(0, boundsPixel.Y - paddingPx);
            int right = Math.Min(full.Width, boundsPixel.X + boundsPixel.Width + paddingPx);
            int bottom = Math.Min(full.Height, boundsPixel.Y + boundsPixel.Height + paddingPx);
            int w = Math.Max(1, right - x);
            int h = Math.Max(1, bottom - y);

            var cropRect = new Rectangle(x, y, Math.Min(w, full.Width - x), Math.Min(h, full.Height - y));
            if (cropRect.Width <= 0 || cropRect.Height <= 0)
                return string.Empty;

            using var cropped = full.Clone(cropRect, full.PixelFormat);
            string fileName = $"crop_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}.png";
            string fullPath = Path.Combine(mediaDirectory, fileName);
            cropped.Save(fullPath, ImageFormat.Png);
            return fileName;
        }
        catch
        {
            return string.Empty;
        }
    }
}
