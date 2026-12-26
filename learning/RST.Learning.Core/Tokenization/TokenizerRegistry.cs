using System;
using System.Collections.Generic;
using System.Linq;

namespace RSTGameTranslation.Learning.Core.Tokenization;

/// <summary>
/// Resolves language-specific tokenizers (Japanese Kuromoji, English rule-based)
/// and calculates vocabulary coverage across frozen OCR frames.
/// </summary>
public sealed class TokenizerRegistry
{
    private readonly JapaneseKuromojiTokenizer _japanese = new();
    private readonly EnglishRuleTokenizer _english = new();

    public ITokenizer Resolve(string? languageCode, string? sampleText = null)
    {
        string normalized = NormalizeLanguageCode(languageCode, sampleText);
        return normalized switch
        {
            "ja" => _japanese,
            _ => _english
        };
    }

    public static string NormalizeLanguageCode(string? languageCode, string? sampleText = null)
    {
        if (!string.IsNullOrWhiteSpace(languageCode))
        {
            string lower = languageCode.Trim().ToLowerInvariant();
            if (lower is "ja" or "jp" or "jpn" or "japanese" || lower.StartsWith("ja-", StringComparison.Ordinal))
                return "ja";
            if (lower is "en" or "eng" or "english" || lower.StartsWith("en-", StringComparison.Ordinal))
                return "en";
        }

        if (!string.IsNullOrEmpty(sampleText) && ContainsJapaneseScript(sampleText))
            return "ja";

        return "en";
    }

    public static bool ContainsJapaneseScript(string text)
    {
        foreach (char c in text)
        {
            if ((c >= '\u3040' && c <= '\u309F') || // Hiragana
                (c >= '\u30A0' && c <= '\u30FF') || // Katakana
                (c >= '\u4E00' && c <= '\u9FFF'))   // CJK Unified Ideographs
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Computes vocabulary coverage over all content tokens in a frame.
    /// Ignored tokens are excluded from the denominator so coverage reflects learnable words.
    /// </summary>
    public static FrameCoverageReport CalculateCoverage(
        IEnumerable<TokenInfo> tokens,
        IReadOnlyDictionary<string, VocabStatus> lemmaStatuses)
    {
        int known = 0;
        int learning = 0;
        int unknown = 0;
        int ignored = 0;

        foreach (TokenInfo token in tokens)
        {
            if (!token.IsContentWord)
                continue;

            string key = token.Lemma.Trim().ToLowerInvariant();
            VocabStatus status = lemmaStatuses.TryGetValue(key, out VocabStatus s)
                ? s
                : VocabStatus.Unknown;

            switch (status)
            {
                case VocabStatus.Known:
                    known++;
                    break;
                case VocabStatus.Learning:
                    learning++;
                    break;
                case VocabStatus.Ignored:
                    ignored++;
                    break;
                default:
                    unknown++;
                    break;
            }
        }

        int activeTotal = known + learning + unknown;
        double knownPct = activeTotal == 0 ? 100.0 : Math.Round(known * 100.0 / activeTotal, 1);
        double knownOrLearningPct = activeTotal == 0 ? 100.0 : Math.Round((known + learning) * 100.0 / activeTotal, 1);

        return new FrameCoverageReport(
            TotalContentTokens: activeTotal,
            KnownCount: known,
            LearningCount: learning,
            UnknownCount: unknown,
            IgnoredCount: ignored,
            KnownCoveragePercent: knownPct,
            KnownOrLearningCoveragePercent: knownOrLearningPct);
    }
}
