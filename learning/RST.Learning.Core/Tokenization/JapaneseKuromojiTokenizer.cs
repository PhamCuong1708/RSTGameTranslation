using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Lucene.Net.Analysis.Ja;
using Lucene.Net.Analysis.Ja.TokenAttributes;
using Lucene.Net.Analysis.TokenAttributes;

namespace RSTGameTranslation.Learning.Core.Tokenization;

/// <summary>
/// Offline Japanese morphological tokenizer powered by Lucene.Net.Analysis.Kuromoji
/// (bundled IPAdic dictionary). Extracts surface form, dictionary base form (lemma),
/// hiragana reading, part of speech, and exact character offsets.
/// </summary>
public sealed class JapaneseKuromojiTokenizer : ITokenizer
{
    public string LanguageCode => "ja";

    public IReadOnlyList<TokenInfo> Tokenize(string text)
    {
        var result = new List<TokenInfo>();
        if (string.IsNullOrEmpty(text))
            return result;

        using var reader = new StringReader(text);
        using var tokenizer = new JapaneseTokenizer(reader, userDictionary: null, discardPunctuation: false, mode: JapaneseTokenizerMode.NORMAL);

        var termAttr = tokenizer.AddAttribute<ICharTermAttribute>();
        var offsetAttr = tokenizer.AddAttribute<IOffsetAttribute>();
        var baseFormAttr = tokenizer.AddAttribute<IBaseFormAttribute>();
        var readingAttr = tokenizer.AddAttribute<IReadingAttribute>();
        var posAttr = tokenizer.AddAttribute<IPartOfSpeechAttribute>();

        tokenizer.Reset();
        while (tokenizer.IncrementToken())
        {
            string surface = termAttr.ToString();
            if (string.IsNullOrEmpty(surface))
                continue;

            int start = offsetAttr.StartOffset;
            int end = offsetAttr.EndOffset;
            string? baseForm = baseFormAttr.GetBaseForm();
            string lemma = string.IsNullOrWhiteSpace(baseForm) ? surface : baseForm;

            string? katakanaReading = readingAttr.GetReading();
            string reading = string.IsNullOrWhiteSpace(katakanaReading)
                ? KatakanaToHiragana(surface)
                : KatakanaToHiragana(katakanaReading);

            string pos = posAttr.GetPartOfSpeech() ?? string.Empty;
            bool isContentWord = IsJapaneseContentToken(surface, pos);

            result.Add(new TokenInfo(
                Surface: surface,
                Lemma: lemma,
                Reading: reading,
                PartOfSpeech: pos,
                StartOffset: start,
                EndOffset: end,
                IsContentWord: isContentWord));
        }

        tokenizer.End();
        return result;
    }

    public static string KatakanaToHiragana(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            // Standard Katakana block U+30A1..U+30F6 -> Hiragana U+3041..U+3096
            if (c >= '\u30A1' && c <= '\u30F6')
            {
                sb.Append((char)(c - 0x60));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private static bool IsJapaneseContentToken(string surface, string pos)
    {
        if (string.IsNullOrWhiteSpace(surface))
            return false;

        // Exclude punctuation/symbols (記号) and pure ASCII punctuation/digits
        if (pos.StartsWith("記号", StringComparison.Ordinal))
            return false;

        bool hasLetterOrKanaOrKanji = false;
        foreach (char c in surface)
        {
            if (char.IsLetter(c))
            {
                hasLetterOrKanaOrKanji = true;
                break;
            }
        }

        return hasLetterOrKanaOrKanji;
    }
}
