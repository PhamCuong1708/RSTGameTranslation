using System;
using System.Text.RegularExpressions;

namespace RSTGameTranslation.Learning.Core.SRS;

public sealed record ClozeResult(
    string ClozeText,
    string BlankedWord,
    int StartIndex,
    int Length,
    bool MatchedInSentence);

/// <summary>
/// Generates cloze-deletion flashcard fronts from a source sentence by blanking out
/// the target word (surface first, falling back to lemma) while respecting English word boundaries.
/// </summary>
public static class ClozeCardBuilder
{
    public const string DefaultPlaceholder = "[___]";

    public static ClozeResult BuildCloze(
        string sourceSentence,
        string targetSurface,
        string targetLemma,
        string languageCode,
        string placeholder = DefaultPlaceholder)
    {
        if (string.IsNullOrWhiteSpace(sourceSentence))
        {
            return new ClozeResult(placeholder, targetSurface ?? targetLemma ?? string.Empty, 0, 0, MatchedInSentence: false);
        }

        bool isEnglish = (languageCode ?? "en").Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase);

        if (TryFindSpan(sourceSentence, targetSurface, isEnglish, out int start, out int length) ||
            TryFindSpan(sourceSentence, targetLemma, isEnglish, out start, out length))
        {
            string matched = sourceSentence.Substring(start, length);
            string cloze = string.Concat(
                sourceSentence.AsSpan(0, start),
                placeholder,
                sourceSentence.AsSpan(start + length));
            return new ClozeResult(cloze, matched, start, length, MatchedInSentence: true);
        }

        return new ClozeResult($"{sourceSentence} ({placeholder})", targetSurface ?? targetLemma ?? string.Empty, -1, 0, MatchedInSentence: false);
    }

    public static string BuildAnkiCloze(string sourceSentence, string targetSurface, string targetLemma, string languageCode)
    {
        var result = BuildCloze(sourceSentence, targetSurface, targetLemma, languageCode, DefaultPlaceholder);
        if (!result.MatchedInSentence || result.StartIndex < 0)
            return $"{sourceSentence} ({{{{c1::{targetSurface ?? targetLemma}}}}})";

        string matched = sourceSentence.Substring(result.StartIndex, result.Length);
        return sourceSentence.Substring(0, result.StartIndex)
            + "{{c1::" + matched + "}}"
            + sourceSentence.Substring(result.StartIndex + result.Length);
    }

    private static bool TryFindSpan(string sentence, string? target, bool wordBoundary, out int start, out int length)
    {
        start = -1;
        length = 0;
        if (string.IsNullOrWhiteSpace(target))
            return false;

        string needle = target.Trim();
        if (wordBoundary)
        {
            var regex = new Regex($@"\b{Regex.Escape(needle)}\b", RegexOptions.IgnoreCase);
            Match m = regex.Match(sentence);
            if (m.Success)
            {
                start = m.Index;
                length = m.Length;
                return true;
            }
            return false;
        }

        int idx = sentence.IndexOf(needle, StringComparison.Ordinal);
        if (idx >= 0)
        {
            start = idx;
            length = needle.Length;
            return true;
        }

        return false;
    }
}
