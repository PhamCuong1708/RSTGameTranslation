using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using RSTGameTranslation.Learning.Core.Context;
using RSTGameTranslation.Learning.Core.Models;

namespace RSTGameTranslation.Learning.Core.RegionTranslate;

/// <summary>
/// Post-processes translated comic dialogue to eliminate distorted mixed-case proper nouns
/// (e.g. "PaiseN" produced from ALL-CAPS OCR "PAISEN'S") and enforce exact casing from the
/// active StoryContext profile (characters, aliases, glossary).
/// </summary>
public static class ProperNounCasingNormalizer
{
    private static readonly Regex SourceWordRegex = new(@"\b[A-Z]{3,}(?:'S)?\b", RegexOptions.Compiled);
    private static readonly Regex WeirdMixedCaseRegex = new(@"\b[\p{Lu}][\p{Ll}]+[\p{Lu}][\p{L}]*\b", RegexOptions.Compiled);

    public static string Normalize(string translatedText, string sourceText, StoryContextBundle? storyBundle)
    {
        if (string.IsNullOrWhiteSpace(translatedText))
            return translatedText ?? string.Empty;

        string result = translatedText;

        // 1) Enforce exact canonical casing for any known character name or glossary term in StoryContext
        if (storyBundle != null)
        {
            var canonicalTerms = CollectCanonicalTerms(storyBundle);
            foreach (string canonical in canonicalTerms)
            {
                if (canonical.Length < 2)
                    continue;

                string pattern = $@"(?<![\p{{L}}]){Regex.Escape(canonical)}(?![\p{{L}}])";
                result = Regex.Replace(result, pattern, canonical, RegexOptions.IgnoreCase);
            }
        }

        // 2) Fix abnormal mid-word uppercase artifacts (e.g. "PaiseN", "SenpAI") derived from ALL-CAPS source words
        var allCapsSourceRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(sourceText))
        {
            foreach (Match m in SourceWordRegex.Matches(sourceText))
            {
                string root = m.Value.EndsWith("'S", StringComparison.Ordinal) ? m.Value[..^2] : m.Value;
                if (root.Length >= 3)
                    allCapsSourceRoots.Add(root);
            }
        }

        result = WeirdMixedCaseRegex.Replace(result, m =>
        {
            string token = m.Value;
            // Only normalize if the weird-cased word matches an ALL-CAPS source word (or ends with a stray trailing capital like "PaiseN")
            bool matchesSource = allCapsSourceRoots.Contains(token);
            bool strayTrailingCap = token.Length >= 4
                                    && char.IsUpper(token[0])
                                    && char.IsUpper(token[^1])
                                    && token.Skip(1).Take(token.Length - 2).All(char.IsLower);

            if (!matchesSource && !strayTrailingCap)
                return token;

            return ToTitleCaseSingleWord(token);
        });

        return result;
    }

    private static List<string> CollectCanonicalTerms(StoryContextBundle bundle)
    {
        var terms = new List<string>();
        foreach (var ch in bundle.Characters)
        {
            if (!string.IsNullOrWhiteSpace(ch.CanonicalName))
                terms.Add(ch.CanonicalName.Trim());
            if (!string.IsNullOrWhiteSpace(ch.OriginalName))
                terms.Add(ch.OriginalName.Trim());
        }

        foreach (var g in bundle.GlossaryTerms)
        {
            if (!string.IsNullOrWhiteSpace(g.TargetTerm))
                terms.Add(g.TargetTerm.Trim());
        }

        // Longest first so multi-word names match before shorter substrings
        return terms
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(t => t.Length)
            .ToList();
    }

    private static string ToTitleCaseSingleWord(string word)
    {
        if (string.IsNullOrEmpty(word))
            return word;

        string lower = word.ToLower(CultureInfo.CurrentCulture);
        return char.ToUpper(lower[0], CultureInfo.CurrentCulture) + lower[1..];
    }
}
