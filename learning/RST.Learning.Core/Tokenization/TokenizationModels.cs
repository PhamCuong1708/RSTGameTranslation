namespace RSTGameTranslation.Learning.Core.Tokenization;

public enum VocabStatus
{
    Unknown = 0,
    Learning = 1,
    Known = 2,
    Ignored = 3
}

/// <summary>
/// Represents a single tokenized word/morpheme with its dictionary base form (lemma),
/// reading (hiragana for Japanese, empty for English), part of speech, and character span.
/// </summary>
public sealed record TokenInfo(
    string Surface,
    string Lemma,
    string Reading,
    string PartOfSpeech,
    int StartOffset,
    int EndOffset,
    bool IsContentWord);

/// <summary>
/// Vocabulary coverage statistics computed over all content tokens in a frozen frame.
/// </summary>
public sealed record FrameCoverageReport(
    int TotalContentTokens,
    int KnownCount,
    int LearningCount,
    int UnknownCount,
    int IgnoredCount,
    double KnownCoveragePercent,
    double KnownOrLearningCoveragePercent);
