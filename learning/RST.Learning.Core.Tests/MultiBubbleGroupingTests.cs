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

    [Fact]
    public void Regression_DiscountNipplesPanel_SeparatesTitleAndFourBubbles_RejoinsHyphens_AndKeepsColumnOrder()
    {
        // Exact synthetic layout matching the real-world regression panel:
        // - Oversized wide title spanning above Middle + Right columns
        // - Left column: Top bubble + Bottom bubble stacked vertically
        // - Middle column: Tall bubble overlapping both Left-Top and Left-Bottom vertically
        // - Right column: Tall bubble with UNDER- + STAND and LASCI- + VIOUS
        var lines = new List<OcrLineBox>
        {
            // Wide large-font title
            new("DISCOUNT NIPPLES", 215, 10, 400, 34),

            // Left-Top bubble (X ~ 20..170, Y ~ 60..136)
            new("NOW THERE,", 35, 60, 115, 16),
            new("NO NEED TO", 32, 80, 120, 16),
            new("GET DISTR-", 38, 100, 110, 16),
            new("ACTED", 60, 120, 68, 16),

            // Left-Bottom bubble (X ~ 18..175, Y ~ 180..256 — clear vertical gutter)
            new("WE'RE TALKING", 25, 180, 145, 16),
            new("ABOUT PAISEN'S", 20, 200, 155, 16),
            new("PEEPING", 55, 220, 82, 16),
            new("INCIDENT, HMN?", 22, 240, 150, 16),

            // Middle bubble (X ~ 230..395, Y ~ 72..172)
            new("NO WAIT, THERE'S", 232, 72, 162, 16),
            new("SOMETHING WRONG", 230, 92, 165, 16),
            new("HOW'RE YOU RELATED", 228, 112, 170, 16),
            new("TO THE STUDENT", 240, 132, 145, 16),
            new("COUNCIL?", 268, 152, 92, 16),

            // Right bubble (X ~ 455..620, Y ~ 68..208)
            new("Iyaa~ A MAN'S", 465, 68, 140, 16),
            new("HEART IS REALLY", 458, 88, 155, 16),
            new("EASY TO UNDER-", 460, 108, 150, 16),
            new("STAND", 502, 128, 66, 16),
            new("OH MY HOW", 480, 148, 110, 16),
            new("LASCI-", 505, 168, 64, 16),
            new("VIOUS", 506, 188, 60, 16),
        };

        // 1) English reading order (Left-to-Right): Title -> Left-Top -> Left-Bottom -> Middle -> Right
        var ltr = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.LeftToRight, "en");
        Assert.Equal(5, ltr.Count);

        Assert.Equal(BubbleKind.TitleOrSfx, ltr[0].Kind);
        Assert.Equal("DISCOUNT NIPPLES", ltr[0].Text);

        Assert.Equal(BubbleKind.Dialogue, ltr[1].Kind);
        Assert.Equal("NOW THERE, NO NEED TO GET DISTRACTED", ltr[1].Text);

        Assert.Equal(BubbleKind.Dialogue, ltr[2].Kind);
        Assert.Equal("WE'RE TALKING ABOUT PAISEN'S PEEPING INCIDENT, HMN?", ltr[2].Text);

        Assert.Equal(BubbleKind.Dialogue, ltr[3].Kind);
        Assert.Equal("NO WAIT, THERE'S SOMETHING WRONG HOW'RE YOU RELATED TO THE STUDENT COUNCIL?", ltr[3].Text);

        Assert.Equal(BubbleKind.Dialogue, ltr[4].Kind);
        Assert.Equal("Iyaa~ A MAN'S HEART IS REALLY EASY TO UNDERSTAND OH MY HOW LASCIVIOUS", ltr[4].Text);

        // No bubble contains corrupted cross-column token "UNDERHOW"
        Assert.All(ltr, b => Assert.DoesNotContain("UNDERHOW", b.Text, StringComparison.OrdinalIgnoreCase));

        // Token-level check: all 3 hyphenated words become single tokens
        var tokenizer = new EnglishRuleTokenizer();
        var leftTopTokens = tokenizer.Tokenize(ltr[1].Text);
        Assert.Contains(leftTopTokens, t => t.Surface.Equals("DISTRACTED", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(leftTopTokens, t => t.Surface.Equals("DISTR", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(leftTopTokens, t => t.Surface.Equals("ACTED", StringComparison.OrdinalIgnoreCase));

        var rightTokens = tokenizer.Tokenize(ltr[4].Text);
        Assert.Contains(rightTokens, t => t.Surface.Equals("UNDERSTAND", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rightTokens, t => t.Surface.Equals("LASCIVIOUS", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(rightTokens, t => t.Surface.Equals("UNDERHOW", StringComparison.OrdinalIgnoreCase));

        // 2) Japanese manga reading order (Right-to-Left): Title -> Right -> Middle -> Left-Top -> Left-Bottom
        var rtl = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.RightToLeft, "ja");
        Assert.Equal(5, rtl.Count);
        Assert.Equal("DISCOUNT NIPPLES", rtl[0].Text);
        Assert.Contains("LASCIVIOUS", rtl[1].Text);
        Assert.Contains("STUDENT COUNCIL", rtl[2].Text);
        Assert.Contains("DISTRACTED", rtl[3].Text);
        Assert.Contains("PEEPING INCIDENT", rtl[4].Text);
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
