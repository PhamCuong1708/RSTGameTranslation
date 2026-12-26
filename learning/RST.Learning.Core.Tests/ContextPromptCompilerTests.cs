using System;
using System.Collections.Generic;
using RSTGameTranslation.Learning.Core.Context;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class ContextPromptCompilerTests
{
    private static StoryContextBundle BuildSampleBundle(int extraGlossaryCount = 0)
    {
        var profile = new StoryProfile(
            Id: 1,
            RstProfileName: "SchoolManga",
            Title: "Sakura Days",
            SourceLanguage: "ja",
            TargetLanguage: "vi",
            Synopsis: "School comedy",
            DefaultTone: "Trẻ trung học đường",
            GenrePreset: GenrePresets.School,
            HonorificRules: "-san: anh/chị; -chan: tên thân mật; -senpai: tiền bối",
            Version: 3,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        var chars = new List<CharacterProfile>
        {
            new(10, 1, "田中", "Tanaka", new[] { "たなか" }, "Nam", "Teen", "tớ", "thân thiện", ""),
            new(11, 1, "佐藤", "Sato", new[] { "さとう" }, "Nam", "Teen", "tớ", "trầm tính", "")
        };

        var rels = new List<CharacterRelationship>
        {
            new(1, 1, 10, 11, "tớ", "cậu", "Bạn cùng lớp")
        };

        var glossary = new List<GlossaryTerm>
        {
            new(1, 1, "桜ヶ丘高校", "Trường Sakuragaoka", "Place", false, "")
        };

        for (int i = 0; i < extraGlossaryCount; i++)
        {
            glossary.Add(new GlossaryTerm(i + 2, 1, $"TermSource_{i}_LongProperNounName", $"Thuật ngữ chuẩn số {i} rất dài để kiểm tra ngân sách token", "Term", false, ""));
        }

        return new StoryContextBundle(profile, chars, rels, glossary);
    }

    [Theory]
    [InlineData("Google Translate")]
    [InlineData("Microsoft")]
    [InlineData("Yandex")]
    [InlineData("Firefox Translations")]
    public void Compile_ForGroupBProviders_ReturnsWarningAndEmptyAddendum(string groupBService)
    {
        var result = ContextPromptCompiler.Compile(groupBService, BuildSampleBundle());

        Assert.False(result.SupportsContext);
        Assert.Equal(string.Empty, result.PromptAddendum);
        Assert.NotNull(result.WarningMessage);
        Assert.Contains(groupBService, result.WarningMessage);
    }

    [Fact]
    public void Compile_ForGroupAProviders_IncludesStrictRulesHonorificsAndEnforcesTokenBudget()
    {
        var bundle = BuildSampleBundle(extraGlossaryCount: 60);
        var currentBlocks = new[]
        {
            new CurrentBlockSpeakerHint("b1", "桜ヶ丘高校へ行くよ", SpeakerCharacterId: 10, ListenerCharacterId: 11),
            new CurrentBlockSpeakerHint("b2", "風が吹いた。", SpeakerCharacterId: null, ListenerCharacterId: null)
        };
        var recent = new[]
        {
            new DialoguePairContext("Tanaka", "元気？", "Cậu khỏe không?")
        };

        const int maxTokens = 260;
        var compiled = ContextPromptCompiler.Compile("Gemini", bundle, currentBlocks, recent, maxContextTokens: maxTokens);

        Assert.True(compiled.SupportsContext);
        Assert.Null(compiled.WarningMessage);
        Assert.True(compiled.WasTruncated);
        Assert.True(compiled.EstimatedTokens <= maxTokens, $"Expected <= {maxTokens} tokens, got {compiled.EstimatedTokens}");

        Assert.Contains("NEVER invent or change pronouns", compiled.PromptAddendum);
        Assert.Contains("Tanaka -> Sato: self=\"tớ\", address=\"cậu\"", compiled.PromptAddendum);
        Assert.Contains("-senpai", compiled.PromptAddendum);
        Assert.Contains("Trường Sakuragaoka", compiled.PromptAddendum);
    }

    [Fact]
    public void CacheContextKey_ChangesImmediatelyWhenStoryProfileVersionIncrements()
    {
        string keyV1 = TranslationCacheKeyBuilder.BuildCacheContextKey("Gemini", "gemini-2.5-flash", "ja", "vi", "prompt", "game", storyProfileId: 1, storyProfileVersion: 1);
        string keyV2 = TranslationCacheKeyBuilder.BuildCacheContextKey("Gemini", "gemini-2.5-flash", "ja", "vi", "prompt", "game", storyProfileId: 1, storyProfileVersion: 2);

        Assert.NotEqual(keyV1, keyV2);
    }
}
