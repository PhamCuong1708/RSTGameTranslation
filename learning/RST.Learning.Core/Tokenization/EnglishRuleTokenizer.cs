using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace RSTGameTranslation.Learning.Core.Tokenization;

/// <summary>
/// Rule-based English tokenizer and basic lemmatizer supporting irregular verbs/nouns,
/// contractions, and standard inflectional suffixes (-ing, -ed, -ies, -es, -s).
/// Preserves exact character offsets for clickable token rendering.
/// </summary>
public sealed class EnglishRuleTokenizer : ITokenizer
{
    public string LanguageCode => "en";

    private static readonly Regex TokenRegex = new(
        @"[A-Za-z]+(?:['’][A-Za-z]+)*|\d+(?:[.,]\d+)*|[^\sA-Za-z0-9]",
        RegexOptions.Compiled);

    // Rejoins OCR line-break hyphen splits if any slip directly into the tokenizer:
    // e.g. "DISTR- ACTED", "DISTR-- ACTED", "DISTR- - ACTED", "LASCI /-- VIOUS", "DISTR-\nACTED"
    private static readonly Regex BrokenHyphenWordRegex = new(
        @"([A-Za-z]{2,})(?:\s*[/\\]\s*[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]+\s*|\s*(?:[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]\s*){2,}|[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]+\s+|\s+[-\u00AD\u2010\u2011\u2012\u2013\u2014\u2212]+\s*)([A-Za-z]{2,})",
        RegexOptions.Compiled);

    private static readonly Dictionary<string, string> IrregularLemmas = new(StringComparer.OrdinalIgnoreCase)
    {
        // Common irregular verbs
        ["am"] = "be", ["is"] = "be", ["are"] = "be", ["was"] = "be", ["were"] = "be", ["been"] = "be", ["being"] = "be",
        ["has"] = "have", ["had"] = "have", ["having"] = "have",
        ["does"] = "do", ["did"] = "do", ["done"] = "do", ["doing"] = "do",
        ["went"] = "go", ["gone"] = "go", ["goes"] = "go", ["going"] = "go",
        ["ran"] = "run", ["running"] = "run",
        ["ate"] = "eat", ["eaten"] = "eat", ["eating"] = "eat",
        ["saw"] = "see", ["seen"] = "see", ["seeing"] = "see",
        ["came"] = "come", ["coming"] = "come",
        ["took"] = "take", ["taken"] = "take", ["taking"] = "take",
        ["made"] = "make", ["making"] = "make",
        ["gave"] = "give", ["given"] = "give", ["giving"] = "give",
        ["knew"] = "know", ["known"] = "know",
        ["thought"] = "think", ["thinking"] = "think",
        ["told"] = "tell", ["telling"] = "tell",
        ["found"] = "find", ["finding"] = "find",
        ["said"] = "say", ["saying"] = "say",
        ["got"] = "get", ["gotten"] = "get", ["getting"] = "get",
        ["wrote"] = "write", ["written"] = "write", ["writing"] = "write",
        ["spoke"] = "speak", ["spoken"] = "speak", ["speaking"] = "speak",
        ["broke"] = "break", ["broken"] = "break", ["breaking"] = "break",
        ["fell"] = "fall", ["fallen"] = "fall",
        ["felt"] = "feel", ["feeling"] = "feel",
        ["kept"] = "keep", ["left"] = "leave", ["leaving"] = "leave",
        ["held"] = "hold", ["heard"] = "hear", ["brought"] = "bring", ["bought"] = "buy",
        ["caught"] = "catch", ["taught"] = "teach", ["fought"] = "fight",
        ["began"] = "begin", ["begun"] = "begin", ["beginning"] = "begin",
        ["drank"] = "drink", ["drunk"] = "drink",
        ["drove"] = "drive", ["driven"] = "drive", ["driving"] = "drive",
        ["flew"] = "fly", ["flown"] = "fly",
        ["grew"] = "grow", ["grown"] = "grow",
        ["lost"] = "lose", ["losing"] = "lose",
        ["met"] = "meet", ["paid"] = "pay", ["put"] = "put", ["putting"] = "put",
        ["sat"] = "sit", ["sitting"] = "sit",
        ["slept"] = "sleep", ["spent"] = "spend", ["stood"] = "stand",
        ["understood"] = "understand", ["won"] = "win", ["winning"] = "win",
        // Common irregular nouns & adjectives
        ["children"] = "child", ["men"] = "man", ["women"] = "woman",
        ["people"] = "person", ["feet"] = "foot", ["teeth"] = "tooth", ["mice"] = "mouse",
        ["better"] = "good", ["best"] = "good", ["worse"] = "bad", ["worst"] = "bad",
        // Contractions
        ["don't"] = "do", ["doesn't"] = "do", ["didn't"] = "do",
        ["can't"] = "can", ["won't"] = "will", ["isn't"] = "be", ["aren't"] = "be",
        ["wasn't"] = "be", ["weren't"] = "be", ["haven't"] = "have", ["hasn't"] = "have",
        ["i'm"] = "be", ["you're"] = "be", ["he's"] = "be", ["she's"] = "be", ["it's"] = "be", ["they're"] = "be"
    };

    private static readonly HashSet<string> SilentEStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "mak", "tak", "com", "giv", "writ", "driv", "lov", "liv", "mov", "us", "hop", "clos", "chang", "believ", "leav", "los", "decid", "creat", "sav", "smil"
    };

    public IReadOnlyList<TokenInfo> Tokenize(string text)
    {
        var result = new List<TokenInfo>();
        if (string.IsNullOrEmpty(text))
            return result;

        string normalized = NormalizeBrokenHyphens(text);

        foreach (Match match in TokenRegex.Matches(normalized))
        {
            string surface = match.Value;
            bool isWord = char.IsLetter(surface[0]);
            string lemma = isWord ? Lemmatize(surface) : surface;
            string pos = isWord ? "word" : "punct";

            result.Add(new TokenInfo(
                Surface: surface,
                Lemma: lemma,
                Reading: string.Empty,
                PartOfSpeech: pos,
                StartOffset: match.Index,
                EndOffset: match.Index + match.Length,
                IsContentWord: isWord));
        }

        return result;
    }

    private static string NormalizeBrokenHyphens(string text)
    {
        string prev;
        string curr = text;
        do
        {
            prev = curr;
            curr = BrokenHyphenWordRegex.Replace(prev, "$1$2");
        }
        while (!string.Equals(curr, prev, StringComparison.Ordinal));
        return curr;
    }

    public static string Lemmatize(string word)
    {
        if (string.IsNullOrWhiteSpace(word))
            return string.Empty;

        string lower = word.Replace('’', '\'').ToLowerInvariant();

        if (IrregularLemmas.TryGetValue(lower, out string? irregular))
            return irregular;

        // Strip possessive 's
        if (lower.EndsWith("'s", StringComparison.Ordinal) && lower.Length > 3)
            lower = lower[..^2];

        if (IrregularLemmas.TryGetValue(lower, out irregular))
            return irregular;

        // -ing: running -> run, making -> make, playing -> play
        if (lower.EndsWith("ing", StringComparison.Ordinal) && lower.Length > 5)
        {
            string stem = lower[..^3];
            if (stem.Length >= 3 && stem[^1] == stem[^2] && IsConsonant(stem[^1]))
                return stem[..^1];
            if (SilentEStems.Contains(stem))
                return stem + "e";
            return stem;
        }

        // -ied: studied -> study
        if (lower.EndsWith("ied", StringComparison.Ordinal) && lower.Length > 4)
        {
            return lower[..^3] + "y";
        }

        // -ed: stopped -> stop, loved -> love, played -> play
        if (lower.EndsWith("ed", StringComparison.Ordinal) && lower.Length > 4)
        {
            string stem = lower[..^2];
            if (stem.Length >= 3 && stem[^1] == stem[^2] && IsConsonant(stem[^1]))
                return stem[..^1];
            if (SilentEStems.Contains(stem))
                return stem + "e";
            return stem;
        }

        // -ies: stories -> story, flies -> fly
        if (lower.EndsWith("ies", StringComparison.Ordinal) && lower.Length > 4)
        {
            return lower[..^3] + "y";
        }

        // -es after sibilants: boxes -> box, watches -> watch, washes -> wash
        if (lower.EndsWith("es", StringComparison.Ordinal) && lower.Length > 4)
        {
            string stem = lower[..^2];
            if (stem.EndsWith("s", StringComparison.Ordinal) ||
                stem.EndsWith("x", StringComparison.Ordinal) ||
                stem.EndsWith("z", StringComparison.Ordinal) ||
                stem.EndsWith("ch", StringComparison.Ordinal) ||
                stem.EndsWith("sh", StringComparison.Ordinal))
            {
                return stem;
            }
        }

        // -s plural / 3rd person singular: runs -> run, books -> book (avoid glass, boss, this)
        if (lower.EndsWith("s", StringComparison.Ordinal) &&
            lower.Length > 3 &&
            !lower.EndsWith("ss", StringComparison.Ordinal) &&
            !lower.EndsWith("us", StringComparison.Ordinal) &&
            !lower.EndsWith("is", StringComparison.Ordinal))
        {
            return lower[..^1];
        }

        return lower;
    }

    private static bool IsConsonant(char c) =>
        char.IsLetter(c) && c is not ('a' or 'e' or 'i' or 'o' or 'u');
}
