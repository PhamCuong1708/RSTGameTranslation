using System.Collections.Generic;

namespace RSTGameTranslation.Learning.Core.Dictionary;

public sealed record DictionaryPackInfo(
    string Id,
    string DisplayName,
    string LanguageCode,
    string TargetDbFileName,
    string DownloadUrl,
    double EstimatedDownloadMb,
    double EstimatedDiskMb,
    string LicenseName,
    string AttributionText);

public sealed record DictionaryEntry(
    string SourcePack,
    string Headword,
    string Reading,
    string PartOfSpeech,
    string MeaningPrimary,
    string MeaningSecondary,
    bool IsVietnamese);

public sealed record KanjiEntry(
    string Literal,
    string Onyomi,
    string Kunyomi,
    string MeaningsEn,
    int? JlptLevel,
    int? Grade,
    int? StrokeCount);

public sealed record DictionaryLookupResult(
    string QueryLemma,
    string LanguageCode,
    bool IsDictionaryInstalled,
    IReadOnlyList<DictionaryEntry> Entries,
    IReadOnlyList<KanjiEntry> KanjiBreakdown);

public sealed record DictionaryPackStatus(
    DictionaryPackInfo Pack,
    bool IsInstalled,
    int EntryCount);
