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

        // Explicit LeftToRight (Western comic / webtoon)
        var enBubbles = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.LeftToRight, "en");
        Assert.Equal(3, enBubbles.Count);
        Assert.Equal("I WAS DISTRACTED BY HER.", enBubbles[0].Text);
        Assert.Equal("DON'T MAKE SUCH LASCIVIOUS JOKES!", enBubbles[1].Text);
        Assert.Equal("IS THIS THE STUDENT COUNCIL ROOM?", enBubbles[2].Text);
        Assert.Equal(new[] { 1, 2, 3 }, enBubbles.Select(b => b.Index).ToArray());

        // Verify tokenizer sees rejoined words ("DISTRACTED", "LASCIVIOUS") as single chips
        var tokenizer = new EnglishRuleTokenizer();
        var tokens1 = tokenizer.Tokenize(enBubbles[0].Text);
        var tokens2 = tokenizer.Tokenize(enBubbles[1].Text);
        Assert.Contains(tokens1, t => t.IsContentWord && t.Surface.Equals("DISTRACTED", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(tokens2, t => t.IsContentWord && t.Surface.Equals("LASCIVIOUS", StringComparison.OrdinalIgnoreCase));

        // Default comic mode (Auto -> RightToLeft even for English-translated manga)
        var defaultRtlEn = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.Auto, "en");
        Assert.Equal(3, defaultRtlEn.Count);
        Assert.Equal("IS THIS THE STUDENT COUNCIL ROOM?", defaultRtlEn[0].Text);
        Assert.Equal("DON'T MAKE SUCH LASCIVIOUS JOKES!", defaultRtlEn[1].Text);
        Assert.Equal("I WAS DISTRACTED BY HER.", defaultRtlEn[2].Text);

        // Japanese manga (Auto -> RightToLeft)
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
    public void Regression_DiscountNipplesPanel_RtlDefault_FourIntactDialogues_UnnumberedTitle_AndSingleChipHyphens()
    {
        // Exact synthetic layout matching the real-world regression panel:
        // - Oversized wide title "DISCOUNT NIPPLES" outside bubbles (H=34)
        // - Left-Top bubble with slightly bold "NOW" (H=22) directly above "THERE," + "DISTR--" / "ACTED"
        // - Left-Bottom bubble "WE'RE TALKING ABOUT PAISEN'S PEEPING INCIDENT, HMN?"
        // - Middle bubble "NO WAIT, THERE'S SOMETHING WRONG HOW'RE YOU RELATED TO THE STUDENT COUNCIL?"
        // - Right double-lobe bubble with 2 close sub-columns (gap 8px < 1.15*16):
        //     Right sub-column: "Iyaa~ A MAN'S HEART IS REALLY EASY TO UNDER- -" + "STAND"
        //     Left sub-column:  "OH MY HOW LASCI-" + "VIOUS"
        var lines = new List<OcrLineBox>
        {
            // Wide large-font title outside bubbles
            new("DISCOUNT NIPPLES", 215, 6, 440, 34),

            // Left-Top bubble (X ~ 20..170, Y ~ 62..162) with emphasized "NOW" (H=22) + "DISTR--" / "ACTED"
            new("NOW", 65, 62, 52, 22),
            new("THERE,", 55, 86, 72, 16),
            new("NO NEED TO", 32, 106, 120, 16),
            new("GET DISTR--", 38, 126, 114, 16),
            new("ACTED", 60, 146, 68, 16),

            // Left-Bottom bubble (X ~ 18..175, Y ~ 180..256 — realistic ~18px gap = 1.12x H)
            new("WE'RE TALKING", 25, 180, 145, 16),
            new("ABOUT PAISEN'S", 20, 200, 155, 16),
            new("PEEPING", 55, 220, 82, 16),
            new("INCIDENT, HMN?", 22, 240, 150, 16),

            // Middle bubble (X ~ 230..398, Y ~ 72..168)
            new("NO WAIT, THERE'S", 232, 72, 162, 16),
            new("SOMETHING WRONG", 230, 92, 165, 16),
            new("HOW'RE YOU RELATED", 228, 112, 170, 16),
            new("TO THE STUDENT", 240, 132, 145, 16),
            new("COUNCIL?", 268, 152, 92, 16),

            // Right double-lobe bubble (X ~ 460..665, Y ~ 68..164) with TWO parallel sub-columns (gap = 8px)
            // Includes real-world OCR artifacts: "LASCI /--" + "VIOUS" AND stray heart/stroke digits "1", "3"
            new("1", 535, 72, 8, 12),
            new("Iyaa~ 1 A MAN'S", 543, 68, 122, 16),
            new("HEART 3 IS REALLY", 543, 88, 122, 16),
            new("EASY TO UNDER- -", 543, 108, 122, 16),
            new("STAND", 575, 128, 66, 16),
            new("3", 455, 112, 8, 12),
            new("OH MY", 460, 88, 75, 16),
            new("HOW", 468, 108, 67, 16),
            new("LASCI /--", 462, 128, 73, 16),
            new("VIOUS", 464, 148, 71, 16),
        };

        var knownDict = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "distracted", "understand", "lascivious"
        };

        // Default manga reading order (Auto -> RightToLeft even for English source!)
        var rtl = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.Auto, "en", w => knownDict.Contains(w));

        // Title/SFX MUST appear FIRST (unnumbered, Index = 0), followed by [1..4] dialogue bubbles
        Assert.Equal(5, rtl.Count);
        Assert.Equal(BubbleKind.TitleOrSfx, rtl[0].Kind);
        Assert.Equal(0, rtl[0].Index);
        Assert.Equal("DISCOUNT NIPPLES", rtl[0].Text);

        var dialogues = rtl.Skip(1).ToList();
        Assert.All(dialogues, b => Assert.Equal(BubbleKind.Dialogue, b.Kind));
        Assert.Equal(new[] { 1, 2, 3, 4 }, dialogues.Select(b => b.Index).ToArray());

        // Exact expected dialogue order [1]..[4] (Right -> Middle -> Left-Top -> Left-Bottom)
        Assert.Equal("Iyaa~ A MAN'S HEART IS REALLY EASY TO UNDERSTAND OH MY HOW LASCIVIOUS", dialogues[0].Text);
        Assert.Equal("NO WAIT, THERE'S SOMETHING WRONG HOW'RE YOU RELATED TO THE STUDENT COUNCIL?", dialogues[1].Text);
        Assert.Equal("NOW THERE, NO NEED TO GET DISTRACTED", dialogues[2].Text);
        Assert.Equal("WE'RE TALKING ABOUT PAISEN'S PEEPING INCIDENT, HMN?", dialogues[3].Text);

        // No single-word shattered bubbles, no "UNDERHOW", no monster "UNDERLASCISTANDVIOUS", no stray "1"/"3"
        Assert.All(dialogues, b =>
        {
            Assert.True(b.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 4, $"Unexpected tiny bubble: '{b.Text}'");
            Assert.DoesNotContain("UNDERHOW", b.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("UNDERLASCISTANDVIOUS", b.Text, StringComparison.OrdinalIgnoreCase);
        });

        // Display-token layer check (EnglishRuleTokenizer): all 3 hyphenated words render as ONE single chip each, zero stray digits
        var tokenizer = new EnglishRuleTokenizer();

        var rightAllTokens = tokenizer.Tokenize(dialogues[0].Text);
        Assert.DoesNotContain(rightAllTokens, t => t.Surface == "1" || t.Surface == "3");
        var rightTokens = rightAllTokens.Where(t => t.IsContentWord).ToList();
        Assert.Single(rightTokens, t => t.Surface.Equals("UNDERSTAND", StringComparison.OrdinalIgnoreCase));
        Assert.Single(rightTokens, t => t.Surface.Equals("LASCIVIOUS", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(rightTokens, t => t.Surface.Equals("UNDERLASCISTANDVIOUS", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(rightTokens, t => t.Surface.Equals("UNDER", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(rightTokens, t => t.Surface.Equals("STAND", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(rightTokens, t => t.Surface.Equals("LASCI", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(rightTokens, t => t.Surface.Equals("VIOUS", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("understand", rightTokens.First(t => t.Surface.Equals("UNDERSTAND", StringComparison.OrdinalIgnoreCase)).Lemma);
        Assert.Equal("lascivious", rightTokens.First(t => t.Surface.Equals("LASCIVIOUS", StringComparison.OrdinalIgnoreCase)).Lemma);

        var leftTopTokens = tokenizer.Tokenize(dialogues[2].Text).Where(t => t.IsContentWord).ToList();
        Assert.Single(leftTopTokens, t => t.Surface.Equals("DISTRACTED", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(leftTopTokens, t => t.Surface.Equals("DISTR", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(leftTopTokens, t => t.Surface.Equals("ACTED", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("distract", leftTopTokens.First(t => t.Surface.Equals("DISTRACTED", StringComparison.OrdinalIgnoreCase)).Lemma);

        // Dictionary guard: abnormally long non-dictionary join is REJECTED instead of creating a monster token
        string guarded = SpeechBubbleGrouper.JoinLinesWithHyphenFix(
            new[] { "UNDERLASCI-", "STANDVIOUS" },
            "en",
            w => knownDict.Contains(w),
            out bool suspicious);
        Assert.True(suspicious);
        Assert.DoesNotContain("UNDERLASCISTANDVIOUS", guarded, StringComparison.OrdinalIgnoreCase);

        // Chapter title uses [TITLE] (NOT [SFX]) and strips any echoed [Âm thanh] prefix
        var svc = new RegionTranslationService(_budgetGuard);
        string? capturedPayload = null;
        var titleResult = svc.TranslateBubblesAsync(
            bubbles: new[] { rtl[0], dialogues[0] },
            sourceLanguage: "English",
            targetLanguage: "Vietnamese",
            readingDirection: ReadingDirection.RightToLeft,
            primaryService: "Groq",
            primaryModel: "llama-3.3-70b-versatile",
            basePrompt: ComicTranslationPrompt.Build("English", "Vietnamese", 2),
            storyBundle: null,
            recentPairs: null,
            primaryTranslateRawAsync: (json, _) =>
            {
                capturedPayload = json;
                return Task.FromResult<string?>(
                    """{"text_blocks":[{"id":"region_0","text":"[Âm thanh] Đầu ti giảm giá"},{"id":"region_1","text":"[1] Ôi chao~"}]}""");
            }).GetAwaiter().GetResult();

        Assert.Contains("[TITLE] DISCOUNT NIPPLES", capturedPayload);
        Assert.DoesNotContain("[SFX] DISCOUNT NIPPLES", capturedPayload);
        Assert.Equal("Đầu ti giảm giá", titleResult.Bubbles![0].TranslatedText);

        // Direct tokenizer guard: even if raw OCR text with "--", "- -", or "/--" reaches EnglishRuleTokenizer, it emits 1 chip
        var directTokens = tokenizer.Tokenize("GET DISTR-- ACTED, UNDER- - STAND, LASCI /-- VIOUS")
            .Where(t => t.IsContentWord)
            .Select(t => t.Surface)
            .ToList();
        Assert.Equal(new[] { "GET", "DISTRACTED", "UNDERSTAND", "LASCIVIOUS" }, directTokens);
    }

    [Fact]
    public async Task ProperNounCasingNormalizer_FixesPaiseNToPaisen_AndHonorsStoryProfile()
    {
        var svc = new RegionTranslationService(_budgetGuard);
        var bubble = new SpeechBubble(
            1,
            new[] { new OcrLineBox("WE'RE TALKING ABOUT PAISEN'S PEEPING INCIDENT, HMN?", 0, 0, 200, 20) },
            "WE'RE TALKING ABOUT PAISEN'S PEEPING INCIDENT, HMN?",
            new RectD(0, 0, 200, 20));

        var result = await svc.TranslateBubblesAsync(
            bubbles: new[] { bubble },
            sourceLanguage: "English",
            targetLanguage: "Vietnamese",
            readingDirection: ReadingDirection.RightToLeft,
            primaryService: "Groq",
            primaryModel: "llama-3.3-70b-versatile",
            basePrompt: ComicTranslationPrompt.Build("English", "Vietnamese", 1),
            storyBundle: null,
            recentPairs: null,
            primaryTranslateRawAsync: (_, _) => Task.FromResult<string?>(
                """{"text_blocks":[{"id":"region_0","text":"Chúng ta đang nói về vụ nhìn trộm của PaiseN mà, hửm?"}]}"""));

        Assert.Contains("Paisen", result.TranslatedText);
        Assert.DoesNotContain("PaiseN", result.TranslatedText);
        Assert.Equal("Chúng ta đang nói về vụ nhìn trộm của Paisen mà, hửm?", result.Bubbles![0].TranslatedText);
    }

    [Fact]
    public async Task Regression_WipeWipePanel_GroupsRepeatedSfxInReadingOrder_AndPromptEnforcesActionMeaning()
    {
        // Panel layout:
        // - Right bubble:  "UWAHH" / "My first job..."
        // - Middle SFX:    "WIPE" (large H=28) + "WIPE" (normal H=18) between bubbles
        // - Left bubble:   "NNGH" / "This rag..."
        var lines = new List<OcrLineBox>
        {
            new("UWAHH", 430, 40, 90, 16),
            new("My first job...", 405, 62, 145, 16),
            new("WIPE", 230, 58, 72, 28),
            new("WIPE", 258, 92, 56, 18),
            new("NNGH", 65, 50, 75, 16),
            new("This rag...", 35, 72, 135, 16),
        };

        var rtl = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.Auto, "en");

        // Exact order: [1] Right bubble -> [SFX] WIPE WIPE (unnumbered, in reading order!) -> [2] Left bubble
        Assert.Equal(3, rtl.Count);

        Assert.Equal(BubbleKind.Dialogue, rtl[0].Kind);
        Assert.Equal(1, rtl[0].Index);
        Assert.Equal("UWAHH My first job...", rtl[0].Text);

        Assert.Equal(BubbleKind.Sfx, rtl[1].Kind);
        Assert.Equal(0, rtl[1].Index);
        Assert.Equal("WIPE WIPE", rtl[1].Text);

        Assert.Equal(BubbleKind.Dialogue, rtl[2].Kind);
        Assert.Equal(2, rtl[2].Index);
        Assert.Equal("NNGH This rag...", rtl[2].Text);

        // Prompt includes explicit SFX rule with WIPE WIPE -> Lau lau (NOT Xét)
        string prompt = ComicTranslationPrompt.Build("English", "Vietnamese", rtl.Count);
        Assert.Contains("WIPE WIPE", prompt);
        Assert.Contains("Lau lau", prompt);
        Assert.Contains("Xét", prompt);

        // Single Groq request sends [1], [SFX] WIPE WIPE, [2] in exact popup order
        var svc = new RegionTranslationService(_budgetGuard);
        string? capturedJson = null;
        var translated = await svc.TranslateBubblesAsync(
            bubbles: rtl,
            sourceLanguage: "English",
            targetLanguage: "Vietnamese",
            readingDirection: ReadingDirection.RightToLeft,
            primaryService: "Groq",
            primaryModel: "llama-3.3-70b-versatile",
            basePrompt: prompt,
            storyBundle: null,
            recentPairs: null,
            primaryTranslateRawAsync: (json, _) =>
            {
                capturedJson = json;
                return Task.FromResult<string?>(
                    """{"text_blocks":[{"id":"region_0","text":"[1] Oa, công việc đầu tiên của mình..."},{"id":"region_1","text":"[SFX] Lau lau"},{"id":"region_2","text":"[2] Ưm, cái giẻ này..."}]}""");
            });

        Assert.Equal(1, svc.ApiRequestCount);
        Assert.Contains("[SFX] WIPE WIPE", capturedJson);
        Assert.Equal("Lau lau", translated.Bubbles![1].TranslatedText);
        Assert.Equal(0, translated.Bubbles[1].Index);
        Assert.Equal(2, translated.Bubbles[2].Index);
    }

    [Fact]
    public void OneTapVocabSave_CreatesOneWordAndOneCard_ReclickDoesNotDuplicate_AndUndoDeletesCleanly()
    {
        var vocabRepo = new VocabRepository(_db);
        var cardRepo = new RSTGameTranslation.Learning.Core.SRS.FlashcardRepository(_db, vocabRepo);
        var oneTap = new OneTapVocabService(vocabRepo);

        var req = new SaveVocabRequest(
            LanguageCode: "en",
            Surface: "LASCIVIOUS",
            Lemma: "lascivious",
            Reading: string.Empty,
            PartOfSpeech: "adj",
            MeaningShort: "dâm đãng",
            SourceSentence: "OH MY HOW LASCIVIOUS",
            TranslatedSentence: "Ôi trời, thật dâm đãng",
            ImageFilename: "crop.png",
            StoryProfileId: null,
            RstProfileName: "TestComic",
            Status: VocabStatus.Learning);

        // 1) First click on Unknown chip -> saves immediately + creates 1 Cloze card
        var first = oneTap.HandleChipClick(req);
        Assert.True(first.SavedNew);
        Assert.True(first.CanUndo);
        Assert.Equal(VocabStatus.Learning, first.Item.Status);
        Assert.Equal(1, first.Item.EncounterCount);
        Assert.Single(vocabRepo.SearchVocab(languageCode: "en"));
        Assert.Equal(1, cardRepo.GetDueCards(DateTimeOffset.UtcNow.AddDays(1)).Count);

        // 2) Re-click on already saved chip -> inspects only, NO duplicate, NO encounter bump
        var second = oneTap.HandleChipClick(req);
        Assert.False(second.SavedNew);
        Assert.False(second.CanUndo);
        Assert.Equal(first.Item.Id, second.Item.Id);
        Assert.Equal(1, second.Item.EncounterCount);
        Assert.Single(vocabRepo.SearchVocab(languageCode: "en"));
        Assert.Equal(1, cardRepo.GetDueCards(DateTimeOffset.UtcNow.AddDays(1)).Count);

        // 3) Undo -> cleanly deletes vocab item + encounter + Cloze card
        Assert.True(oneTap.UndoOneTapSave(first.Item.Id));
        Assert.Null(vocabRepo.FindByLanguageAndLemma("en", "lascivious"));
        Assert.Empty(vocabRepo.SearchVocab(languageCode: "en"));
        Assert.Empty(cardRepo.GetDueCards(DateTimeOffset.UtcNow.AddDays(1)));

        // 4) Known word clicked -> inspect only, never auto-saved back to Learning
        vocabRepo.SetStatus("en", "understand", VocabStatus.Known, "UNDERSTAND", string.Empty, "verb");
        var knownClick = oneTap.HandleChipClick(req with { Surface = "UNDERSTAND", Lemma = "understand" });
        Assert.False(knownClick.SavedNew);
        Assert.Equal(VocabStatus.Known, knownClick.Item.Status);
    }

    [Fact]
    public void Regression_PresidentPanel_ClassifiesTitle_OrdersTwoColumnBubbleWithoutTail_AndFixesOcrCasingAndNoi()
    {
        // Panel layout:
        // - Top single-word chapter title "PRESIDENT" (H=34, strictly above dialogue)
        // - Bubble [1] (Right): "sO YOu" / "DIDN'T HATE IT?"
        // - Bubble [2] (Left): 2-column bubble where "LIKE I DIDN'T" slightly overhangs splitX and "BETTER" sits between TAKE & CARE:
        //     Right sub-column: "NOI DIDN'T" / "HATE IT..." / "IT'S NOT" / "LIKE I DIDN'T" / "LIKE IT OR" / "ANYTHING..."
        //     Left sub-column:  "...BUT PLEASE" / "TAKE" / "BETTER" / "CARE OF YOUR" / "CHASTITY!"
        var lines = new List<OcrLineBox>
        {
            // Chapter title strictly above dialogue
            new("PRESIDENT", 180, 10, 220, 34),

            // Bubble [1] (Right, X ~ 420..560)
            new("sO YOu", 435, 70, 95, 16),
            new("DIDN'T HATE IT?", 420, 92, 138, 16),

            // Bubble [2] (Left, X ~ 20..300) — two parallel sub-columns separated around X=158
            // Right sub-column (CenterX ~ 230)
            new("NOI DIDN'T", 172, 72, 110, 16),
            new("HATE IT...", 180, 92, 95, 16),
            new("IT'S NOT", 185, 112, 85, 16),
            new("LIKE I DIDN'T", 150, 132, 145, 16), // slightly overhangs splitX=158 on left edge, CenterX=222.5 -> MUST stay in right sub-column!
            new("LIKE IT OR", 178, 152, 100, 16),
            new("ANYTHING...", 175, 172, 110, 16),

            // Left sub-column (CenterX ~ 88)
            new("...BUT PLEASE", 25, 76, 125, 16),
            new("TAKE", 62, 96, 52, 16),
            new("BETTER", 48, 116, 116, 16),        // slightly wide, CenterX=106 < 158 -> MUST stay between TAKE and CARE!
            new("CARE OF YOUR", 22, 136, 128, 16),
            new("CHASTITY!", 42, 156, 95, 16),
        };

        var rtl = SpeechBubbleGrouper.GroupAndSort(lines, ReadingDirection.Auto, "en");
        Assert.Equal(3, rtl.Count);

        // Title "PRESIDENT" FIRST, unnumbered (Index = 0), TitleOrSfx (NOT Sfx!)
        Assert.Equal(BubbleKind.TitleOrSfx, rtl[0].Kind);
        Assert.Equal(0, rtl[0].Index);
        Assert.Equal("PRESIDENT", rtl[0].Text);

        // [1] Right bubble: OCR casing glitch "sO YOu" normalized to "SO YOU"
        Assert.Equal(BubbleKind.Dialogue, rtl[1].Kind);
        Assert.Equal(1, rtl[1].Index);
        Assert.Equal("SO YOU DIDN'T HATE IT?", rtl[1].Text);

        // [2] Left 2-column bubble: Right sub-column completely BEFORE Left sub-column,
        // "NOI" -> "NO I", "TAKE BETTER CARE", ends cleanly with "CHASTITY!" (NO stray "BETTER LIKE I DIDN'T" tail!)
        Assert.Equal(BubbleKind.Dialogue, rtl[2].Kind);
        Assert.Equal(2, rtl[2].Index);
        Assert.Equal(
            "NO I DIDN'T HATE IT... IT'S NOT LIKE I DIDN'T LIKE IT OR ANYTHING... ...BUT PLEASE TAKE BETTER CARE OF YOUR CHASTITY!",
            rtl[2].Text);
        Assert.EndsWith("CHASTITY!", rtl[2].Text);
        Assert.DoesNotContain("BETTER LIKE I DIDN'T", rtl[2].Text);

        // Token check: "NOI" is split into "NO" + "I"
        var tokenizer = new EnglishRuleTokenizer();
        var tokens2 = tokenizer.Tokenize(rtl[2].Text).Where(t => t.IsContentWord).Select(t => t.Surface).ToList();
        Assert.Equal("NO", tokens2[0]);
        Assert.Equal("I", tokens2[1]);
        Assert.DoesNotContain("NOI", tokens2);
    }

    [Fact]
    public void DictionaryImporter_AutoExtractsZipArchive_AndLookupWorksImmediatelyWithoutRestart()
    {
        string dictsDir = Path.Combine(_tempDir, "dicts_zip_test");
        Directory.CreateDirectory(dictsDir);

        string teiXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <TEI>
              <text><body>
                <entry>
                  <form><orth>president</orth></form>
                  <sense><cit type="trans"><quote>hội trưởng, chủ tịch</quote></cit></sense>
                </entry>
              </body></text>
            </TEI>
            """;

        string zipPath = Path.Combine(_tempDir, "freedict-test.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("eng-vie/eng-vie.tei");
            using var writer = new StreamWriter(entry.Open());
            writer.Write(teiXml);
        }

        var importer = new Dictionary.DictionaryImporter(dictsDir);
        int count = importer.ImportLocalFileOrArchive(Dictionary.DictionaryCatalog.FreeDictEnViId, zipPath);
        Assert.Equal(1, count);

        // OfflineDictionaryService immediately sees the imported word with zero restart
        var lookupSvc = new Dictionary.OfflineDictionaryService(dictsDir);
        var result = lookupSvc.Lookup("en", "president", "PRESIDENT");
        Assert.True(result.IsDictionaryInstalled);
        Assert.NotEmpty(result.Entries);
        Assert.Contains("hội trưởng", result.Entries[0].MeaningPrimary);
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
