using System.Collections.Generic;
using System.Linq;
using RSTGameTranslation.Learning.Core.Tokenization;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class TokenizerAndCoverageTests
{
    [Fact]
    public void JapaneseKuromojiTokenizer_TokenizesKanjiKanaAndExtractsLemmaAndReading()
    {
        var tokenizer = new JapaneseKuromojiTokenizer();
        const string sentence = "私は学校で美味しいラーメンを食べました。";

        var tokens = tokenizer.Tokenize(sentence);

        Assert.NotEmpty(tokens);
        Assert.Contains(tokens, t => t.Surface == "学校" && t.Lemma == "学校" && t.Reading == "がっこう");
        Assert.Contains(tokens, t => t.Surface == "食べ" && t.Lemma == "食べる");
        Assert.All(tokens, t =>
        {
            Assert.True(t.StartOffset >= 0);
            Assert.True(t.EndOffset > t.StartOffset);
            Assert.Equal(t.Surface, sentence.Substring(t.StartOffset, t.EndOffset - t.StartOffset));
        });
    }

    [Fact]
    public void EnglishRuleTokenizer_TokenizesAndLemmatizesInflections()
    {
        var tokenizer = new EnglishRuleTokenizer();
        const string sentence = "She was running quickly and studied three stories.";

        var tokens = tokenizer.Tokenize(sentence);

        Assert.Contains(tokens, t => t.Surface == "running" && t.Lemma == "run" && t.IsContentWord);
        Assert.Contains(tokens, t => t.Surface == "was" && t.Lemma == "be" && t.IsContentWord);
        Assert.Contains(tokens, t => t.Surface == "studied" && t.Lemma == "study" && t.IsContentWord);
        Assert.Contains(tokens, t => t.Surface == "stories" && t.Lemma == "story" && t.IsContentWord);
        Assert.Contains(tokens, t => t.Surface == "." && !t.IsContentWord);
    }

    [Fact]
    public void CalculateCoverage_ComputesAccurateCountsAndPercentages()
    {
        var tokenizer = new EnglishRuleTokenizer();
        // 5 content tokens: "the", "hero", "was", "running", "fast"
        var tokens = tokenizer.Tokenize("The hero was running fast.");
        var statuses = new Dictionary<string, VocabStatus>
        {
            ["the"] = VocabStatus.Ignored,     // excluded from denominator
            ["hero"] = VocabStatus.Known,      // known (1)
            ["be"] = VocabStatus.Known,        // known (2) via lemma of "was"
            ["run"] = VocabStatus.Learning     // learning (1) via lemma of "running"
            // "fast" -> unknown (1)
        };

        var report = TokenizerRegistry.CalculateCoverage(tokens, statuses);

        Assert.Equal(4, report.TotalContentTokens); // 2 known + 1 learning + 1 unknown (ignored excluded)
        Assert.Equal(2, report.KnownCount);
        Assert.Equal(1, report.LearningCount);
        Assert.Equal(1, report.UnknownCount);
        Assert.Equal(1, report.IgnoredCount);
        Assert.Equal(50.0, report.KnownCoveragePercent);
        Assert.Equal(75.0, report.KnownOrLearningCoveragePercent);
    }
}
