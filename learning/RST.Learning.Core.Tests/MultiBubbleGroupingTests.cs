using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RSTGameTranslation.Learning.Core.CostControl;
using RSTGameTranslation.Learning.Core.Models;
using RSTGameTranslation.Learning.Core.RegionTranslate;
using RSTGameTranslation.Learning.Core.Storage;
using RSTGameTranslation.Learning.Core.Tokenization;
using RSTGameTranslation.Learning.Core.Vocab;
using Xunit;

namespace RSTGameTranslation.Learning.Core.Tests;

public sealed class MultiBubbleGroupingTests : IDisposable
{
    private readonly string _tempDir;
    private readonly LearningDbContext _db;
    private readonly ApiBudgetGuard _budgetGuard;

    public MultiBubbleGroupingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"rst-multibubble-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _db = new LearningDbContext(Path.Combine(_tempDir, "learning.db"));
        _db.InitializeSchema();
        _budgetGuard = new ApiBudgetGuard(_db, new ApiBudgetPolicy(MaxDailyRequests: 100, MaxDailyTokens: 100_000));
    }

    private static List<OcrLineBox> BuildThreeSideBySideBubbles()
    {
        // Three distinct speech bubbles sitting side-by-side in one dragged region:
        // Left bubble   (X=20..180):  "I WAS DISTR-" / "ACTED BY HER."
        // Middle bubble (X=240..400): "DON'T MAKE SUCH" / "LASCI-" / "VIOUS JOKES!"
        // Right bubble  (X=460..620): "IS THIS THE STUDENT" / "COUNCIL ROOM?"
        // Deliberately passed in scrambled OCR order to verify grouping + sorting!
        return new List<OcrLineBox>
        {
            new("VIOUS JOKES!", 250, 74, 140, 20),
            new("IS THIS THE STUDENT", 460, 24, 160, 20),
            new("I WAS DISTR-", 20, 20, 150, 20),
            new("LASCI-", 275, 48, 90, 20),
            new("COUNCIL ROOM?", 470, 50, 140, 20),
            new("ACTED BY HER.", 25, 46, 145, 20),
            new("DON'T MAKE SUCH", 240, 22, 160, 20)
        };
    }

    [Fact]
    public void ThreeSideBySideBubbles_GroupCleanly_RejoinHyphens_AndSortByReadingDirection()
    {
        var lines = BuildThreeSideBySideBubbles();

        // English (Auto -> LeftToRight)
        var enBubbles = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.Auto, "en");
        Assert.Equal(3, enBubbles.Count);
        Assert.Equal("I WAS DISTRACTED BY HER.", enBubbles[0].Text);
        Assert.Equal("DON'T MAKE SUCH LASCIVIOUS JOKES!", enBubbles[1].Text);
        Assert.Equal("IS THIS THE STUDENT COUNCIL ROOM?", enBubbles[2].Text);
        Assert.Equal(new[] { 1, 2, 3 }, enBubbles.Select(b => b.Index).ToArray());

        // Verify tokenizer sees rejoined words ("DISTRACTED", "LASCIVIOUS") rather than broken fragments
        var tokenizer = new EnglishRuleTokenizer();
        var tokens1 = tokenizer.Tokenize(enBubbles[0].Text);
        var tokens2 = tokenizer.Tokenize(enBubbles[1].Text);
        Assert.Contains(tokens1, t => t.Surface.Equals("DISTRACTED", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(tokens2, t => t.Surface.Equals("LASCIVIOUS", StringComparison.OrdinalIgnoreCase));

        // Japanese manga (Auto -> RightToLeft) reverses horizontal order within the same row
        var jaBubbles = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.Auto, "ja");
        Assert.Equal(3, jaBubbles.Count);
        Assert.Equal("IS THIS THE STUDENT COUNCIL ROOM?", jaBubbles[0].Text);
        Assert.Equal("DON'T MAKE SUCH LASCIVIOUS JOKES!", jaBubbles[1].Text);
        Assert.Equal("I WAS DISTRACTED BY HER.", jaBubbles[2].Text);
    }

    [Fact]
    public async Task MultiBubbleTranslation_UsesSingleGroqRequest_SplitsPerBubble_AndCachesByGrouping()
    {
        var bubbles = SpeechBubbleGrouper.GroupAndSort(BuildThreeSideBySideBubbles(), ReadingDirection.LeftToRight, "en");
        var svc = new RegionTranslationService(_budgetGuard);

        int groqCalls = 0;
        string? capturedJson = null;
        string? capturedPrompt = null;

        Task<string?> FakeGroq(string json, string prompt)
        {
            groqCalls++;
            capturedJson = json;
            capturedPrompt = prompt;
            return Task.FromResult<string?>(
                """{"text_blocks":[{"id":"region_0","text":"[1] Tôi bị cô ấy làm phân tâm."},{"id":"region_1","text":"[2] Đừng nói mấy câu đùa dâm đãng thế!"},{"id":"region_2","text":"[3] Đây là phòng hội học sinh à?"}]}""");
        }

        string prompt = ComicTranslationPrompt.Build("English", "Vietnamese", bubbles.Count);
        var result = await svc.TranslateBubblesAsync(
            bubbles: bubbles,
            sourceLanguage: "English",
            targetLanguage: "Vietnamese",
            readingDirection: ReadingDirection.LeftToRight,
            primaryService: "Groq",
            primaryModel: "llama-3.3-70b-versatile",
            basePrompt: prompt,
            storyBundle: null,
            recentPairs: null,
            primaryTranslateRawAsync: FakeGroq);

        Assert.Equal(1, groqCalls);
        Assert.Equal(1, svc.ApiRequestCount);
        Assert.False(result.FromCache);
        Assert.False(result.MultiBubbleParseFallback);
        Assert.Contains("[1] I WAS DISTRACTED BY HER.", capturedJson);
        Assert.Contains("[2] DON'T MAKE SUCH LASCIVIOUS JOKES!", capturedJson);
        Assert.Contains("[3] IS THIS THE STUDENT COUNCIL ROOM?", capturedJson);
        Assert.Contains("3 separate speech bubbles", capturedPrompt);

        Assert.NotNull(result.Bubbles);
        Assert.Equal(3, result.Bubbles!.Count);
        Assert.Equal("Tôi bị cô ấy làm phân tâm.", result.Bubbles[0].TranslatedText);
        Assert.Equal("Đừng nói mấy câu đùa dâm đãng thế!", result.Bubbles[1].TranslatedText);
        Assert.Equal("Đây là phòng hội học sinh à?", result.Bubbles[2].TranslatedText);

        // Same bubbles again -> cache hit (0 extra requests)
        var cached = await svc.TranslateBubblesAsync(
            bubbles: bubbles,
            sourceLanguage: "English",
            targetLanguage: "Vietnamese",
            readingDirection: ReadingDirection.LeftToRight,
            primaryService: "Groq",
            primaryModel: "llama-3.3-70b-versatile",
            basePrompt: prompt,
            storyBundle: null,
            recentPairs: null,
            primaryTranslateRawAsync: FakeGroq);

        Assert.True(cached.FromCache);
        Assert.Equal(1, groqCalls);

        // Manual merge changes grouping -> cache key changes, requires 1 explicit request when user clicks Re-translate
        var merged = SpeechBubbleGrouper.MergeAdjacent(bubbles, 0, "en");
        Assert.Equal(2, merged.Count);
        Assert.Contains("DISTRACTED", merged[0].Text);
        Assert.Contains("LASCIVIOUS", merged[0].Text);

        string k1 = RegionTranslationService.BuildBubblesCacheKey(bubbles, "English", "Vietnamese", ReadingDirection.LeftToRight, "Groq", "m", 0, 0);
        string k2 = RegionTranslationService.BuildBubblesCacheKey(merged, "English", "Vietnamese", ReadingDirection.LeftToRight, "Groq", "m", 0, 0);
        Assert.NotEqual(k1, k2);
    }

    [Fact]
    public async Task MultiBubbleParseFailure_FallsBackToSingleParagraphWithWarning_ZeroExtraRequests()
    {
        var bubbles = SpeechBubbleGrouper.GroupAndSort(BuildThreeSideBySideBubbles(), ReadingDirection.LeftToRight, "en");
        var svc = new RegionTranslationService(_budgetGuard);

        int groqCalls = 0;
        Task<string?> UnstructuredGroq(string json, string prompt)
        {
            groqCalls++;
            // Returns a single merged block without numbered tags
            return Task.FromResult<string?>("""{"text_blocks":[{"id":"region_0","text":"Tôi bị phân tâm. Đừng đùa thế. Đây là phòng hội học sinh à?"}]}""");
        }

        var result = await svc.TranslateBubblesAsync(
            bubbles: bubbles,
            sourceLanguage: "English",
            targetLanguage: "Vietnamese",
            readingDirection: ReadingDirection.LeftToRight,
            primaryService: "Groq",
            primaryModel: "llama-3.3-70b-versatile",
            basePrompt: ComicTranslationPrompt.Build("English", "Vietnamese", bubbles.Count),
            storyBundle: null,
            recentPairs: null,
            primaryTranslateRawAsync: UnstructuredGroq);

        Assert.Equal(1, groqCalls);
        Assert.True(result.MultiBubbleParseFallback);
        Assert.Contains("0 lượt gọi thêm", result.WarningMessage);
        Assert.Contains("phòng hội học sinh", result.TranslatedText);
    }

    [Fact]
    public void SavingWordFromSpecificBubble_UsesOnlyThatBubblesContext()
    {
        var repo = new VocabRepository(_db);
        var bubbles = SpeechBubbleGrouper.GroupAndSort(BuildThreeSideBySideBubbles(), ReadingDirection.LeftToRight, "en");
        var bubble2 = bubbles[1]; // "DON'T MAKE SUCH LASCIVIOUS JOKES!"
        const string bubble2Translation = "Đừng nói mấy câu đùa dâm đãng thế!";

        var saved = repo.SaveOrIncrementEncounter(new SaveVocabRequest(
            LanguageCode: "en",
            Surface: "LASCIVIOUS",
            Lemma: "lascivious",
            Reading: string.Empty,
            PartOfSpeech: "adj",
            MeaningShort: "dâm đãng",
            SourceSentence: bubble2.Text,
            TranslatedSentence: bubble2Translation,
            ImageFilename: "bubble2.png",
            StoryProfileId: null,
            RstProfileName: "TestComic",
            Status: VocabStatus.Learning));

        Assert.Single(saved.Encounters);
        Assert.Equal("DON'T MAKE SUCH LASCIVIOUS JOKES!", saved.ExampleSource);
        Assert.Equal(bubble2Translation, saved.ExampleTranslation);
        Assert.Equal("DON'T MAKE SUCH LASCIVIOUS JOKES!", saved.Encounters[0].SourceSentence);
        Assert.Equal(bubble2Translation, saved.Encounters[0].TranslatedSentence);
        Assert.DoesNotContain("STUDENT COUNCIL", saved.ExampleSource);
        Assert.DoesNotContain("DISTRACTED", saved.ExampleSource);
    }

    [Fact]
    public async Task SingleBubble_StillGroupsAndTranslatesCleanlyAsBefore()
    {
        var singleLines = new List<OcrLineBox>
        {
            new("IS THIS THE", 40, 20, 120, 20),
            new("STUDENT COUNCIL", 25, 44, 150, 20),
            new("ROOM?", 65, 68, 70, 20)
        };

        var bubbles = SpeechBubbleGrouper.GroupAndSort(singleLines, ReadingDirection.Auto, "en");
        Assert.Single(bubbles);
        Assert.Equal("IS THIS THE STUDENT COUNCIL ROOM?", bubbles[0].Text);

        // Manual split at line 2 -> produces 2 bubbles
        var split = SpeechBubbleGrouper.SplitBubbleAtLine(bubbles, 0, 2, "en");
        Assert.Equal(2, split.Count);
        Assert.Equal("IS THIS THE STUDENT COUNCIL", split[0].Text);
        Assert.Equal("ROOM?", split[1].Text);

        var svc = new RegionTranslationService(_budgetGuard);

        var result = await svc.TranslateBubblesAsync(
            bubbles: bubbles,
            sourceLanguage: "English",
            targetLanguage: "Vietnamese",
            readingDirection: ReadingDirection.LeftToRight,
            primaryService: "Groq",
            primaryModel: "llama-3.3-70b-versatile",
            basePrompt: ComicTranslationPrompt.Build("English", "Vietnamese", bubbles.Count),
            storyBundle: null,
            recentPairs: null,
            primaryTranslateRawAsync: (_, _) => Task.FromResult<string?>(
                """{"text_blocks":[{"id":"region_0","text":"Đây là phòng hội học sinh à?"}]}"""));

        Assert.Equal(1, svc.ApiRequestCount);
        Assert.Equal("Đây là phòng hội học sinh à?", result.TranslatedText);
        Assert.NotNull(result.Bubbles);
        Assert.Single(result.Bubbles!);
        Assert.Equal("Đây là phòng hội học sinh à?", result.Bubbles[0].TranslatedText);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }
}
