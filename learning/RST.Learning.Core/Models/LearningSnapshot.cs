using System;
using System.Collections.Generic;

namespace RSTGameTranslation.Learning.Core.Models;

public readonly record struct RectD(double X, double Y, double Width, double Height);

public readonly record struct IntRect(int X, int Y, int Width, int Height);

/// <summary>
/// Immutable representation of one OCR + translated text block captured for Learning Mode.
/// Stores both DIP bounds (overlay space) and pixel bounds (captured bitmap space) so
/// flashcard image cropping remains accurate across multi-monitor DPI scales.
/// </summary>
public sealed record SnapshotTextBlock(
    string Id,
    string SourceText,
    string TranslatedText,
    RectD BoundsDip,
    IntRect BoundsPixel,
    bool IsRightToLeft,
    int CaptureOriginX,
    int CaptureOriginY);

/// <summary>
/// Point-in-time frozen snapshot handed to Learning Mode when the user toggles it.
/// Completely decoupled from RST's live mutable TextObject list.
/// </summary>
public sealed record LearningSnapshot(
    Guid SnapshotId,
    DateTimeOffset CapturedAtUtc,
    string SourceLanguage,
    string TargetLanguage,
    string OcrEngine,
    string TranslationService,
    string TranslationModel,
    string ActiveProfileName,
    double DpiScaleX,
    double DpiScaleY,
    IReadOnlyList<SnapshotTextBlock> Blocks,
    byte[]? CapturedFramePngBytes);
