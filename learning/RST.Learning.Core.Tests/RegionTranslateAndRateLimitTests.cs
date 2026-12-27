using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using RSTGameTranslation.Learning.Core.Context;
using RSTGameTranslation.Learning.Core.CostControl;
using RSTGameTranslation.Learning.Core.Models;
using RSTGameTranslation.Learning.Core.RegionTranslate;
using RSTGameTranslation.Learning.Core.SRS;
using RSTGameTranslation.Learning.Core.Storage;
using RSTGameTranslation.Learning.Core.Tokenization;
using RSTGameTranslation.Learning.Core.Vocab;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class RegionTranslateAndRateLimitTests : IDisposable
{
    private readonly string _tempDir;
    private readonly LearningDbContext _db;
    private readonly ApiBudgetGuard _budgetGuard;
    private readonly StoryContextRepository _storyRepo;
    private readonly VocabRepository _vocabRepo;
    private readonly FlashcardRepository _cardRepo;

    public RegionTranslateAndRateLimitTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rst-region-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new LearningDbContext(Path.Combine(_tempDir, "learning.db"));
        _db.InitializeSchema();
        _budgetGuard = new ApiBudgetGuard(_db, new ApiBudgetPolicy(MaxDailyRequests: 100, MaxDailyTokens: 100_000));
        _storyRepo = new StoryContextRepository(_db);
        _vocabRepo = new VocabRepository(_db);
        _cardRepo = new FlashcardRepository(_db, _vocabRepo);
    }

    [Fact]
    public void RegionPopupPlacer_PlacesBesideSelectionWithoutOverlappingOriginalText()
    {
        var screen = new RectD(0, 0, 1920, 1080);

        // Bubble on the left -> popup placed on the right, no overlap
        var leftBubble = new RectD(100, 200, 260, 140);
        var popupRight = RegionPopupPlacer.ComputeSidePopupRect(leftBubble, 440, 320, screen);
        Assert.False(RegionPopupPlacer.RectsOverlap(leftBubble, popupRight));
        Assert.True(popupRight.X >= leftBubble.X + leftBubble.Width);

        // Bubble near the right edge -> popup placed on the left, no overlap
        var rightBubble = new RectD(1550, 200, 300, 140);
        var popupLeft = RegionPopupPlacer.ComputeSidePopupRect(rightBubble, 440, 320, screen);
        Assert.False(RegionPopupPlacer.RectsOverlap(rightBubble, popupLeft));
        Assert.True(popupLeft.X + popupLeft.Width <= rightBubble.X);
    }

    [Fact]
    public async Task RegionTranslate_ZeroCallsBeforeSelect_OneCallOnDrag_ZeroOnCacheHit_AndInvalidatesOnProfileEdit()
    {
        var service = new RegionTranslationService(_budgetGuard);

        // Before any drag selection: 0 API calls, 0 cache hits
        Assert.Equal(0, service.ApiRequestCount);
        Assert.Equal(0, service.CacheHitCount);

        var profile = _storyRepo.GetOrCreateProfileForRstProfile("EnglishComic", "en", "vi");
        var bundleV1 = _storyRepo.GetBundleByProfileId(profile.Id)!;

        // First drag on bubble -> exactly 1 API request
        var r1 = await service.TranslateRegionAsync(
            "He was running toward the secret gate.",
            "English", "Vietnamese", "Groq", "llama-3.3-70b-versatile", "Translate JSON.",
            bundleV1, null,
            primaryTranslateRawAsync: (_, _) => Task.FromResult<string?>(
                JsonSerializer.Serialize(new { text_blocks = new[] { new { id = "region_0", text = "Cậu ấy đang chạy về phía cánh cổng bí mật." } } })),
            enforceBudgetHere: true);

        Assert.False(r1.FromCache);
        Assert.Equal(1, service.ApiRequestCount);
        Assert.Equal("Groq", r1.EffectiveProvider);

        // Re-selecting the exact same bubble content -> 0 extra API calls (cache hit)
        var r2 = await service.TranslateRegionAsync(
            "He was running toward the secret gate.",
            "English", "Vietnamese", "Groq", "llama-3.3-70b-versatile", "Translate JSON.",
            bundleV1, null,
            primaryTranslateRawAsync: (_, _) => throw new InvalidOperationException("Must not call API on cache hit"),
            enforceBudgetHere: true);

        Assert.True(r2.FromCache);
        Assert.Equal(1, service.ApiRequestCount);
        Assert.Equal(1, service.CacheHitCount);

        // Edit story profile (bumps storyProfileVersion) -> cache invalidated -> calls API once more
        _storyRepo.UpdateProfile(profile.Id, "EnglishComic", "", "Lịch sự tôi/anh", GenrePresets.ModernPolite, "");
        var bundleV2 = _storyRepo.GetBundleByProfileId(profile.Id)!;
        Assert.True(bundleV2.Profile.Version > bundleV1.Profile.Version);

        var r3 = await service.TranslateRegionAsync(
            "He was running toward the secret gate.",
            "English", "Vietnamese", "Groq", "llama-3.3-70b-versatile", "Translate JSON.",
            bundleV2, null,
            primaryTranslateRawAsync: (_, _) => Task.FromResult<string?>(
                JsonSerializer.Serialize(new { text_blocks = new[] { new { id = "region_0", text = "Anh ấy đang chạy về phía cánh cổng bí mật." } } })),
            enforceBudgetHere: true);

        Assert.False(r3.FromCache);
        Assert.Equal(2, service.ApiRequestCount);
        Assert.Contains("Anh ấy", r3.TranslatedText);
    }

    [Fact]
    public async Task RegionTranslate_SwitchGroqAndGoogle_AndExplicitFallbackOn429()
    {
        var now = new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);
        var timedBudget = new ApiBudgetGuard(_db, new ApiBudgetPolicy(100, 100_000), () => now);
        timedBudget.SetProviderRateLimit("Groq", new ProviderRateLimitPolicy(MinIntervalMs: 1000, MaxRequestsPerMinute: 10));
        var service = new RegionTranslationService(timedBudget);

        // 1) Translate directly with Google Translate Free -> works and shows Group B warning
        var googleDirect = await service.TranslateRegionAsync(
            "Watch out!",
            "English", "Vietnamese", "Google Translate", "Free", "Translate JSON.",
            null, null,
            primaryTranslateRawAsync: (_, _) => Task.FromResult<string?>(
                JsonSerializer.Serialize(new { translations = new[] { new { id = "region_0", translated_text = "Coi chừng!" } } })),
            enforceBudgetHere: true);

        Assert.Equal("Google Translate", googleDirect.EffectiveProvider);
        Assert.Equal("Coi chừng!", googleDirect.TranslatedText);
        Assert.NotNull(googleDirect.WarningMessage);
        Assert.Contains("không hỗ trợ ngữ cảnh", googleDirect.WarningMessage);

        // 2) Simulate HTTP 429 Retry-After on Groq (30s) -> blocks Groq without calling it, explicitly falls back to Google Free with warning
        timedBudget.RecordRateLimitBackoff("Groq", TimeSpan.FromSeconds(30));
        var authDuringBackoff = timedBudget.TryAuthorizeCall(50, "Groq");
        Assert.False(authDuringBackoff.Allowed);
        Assert.Equal("PROVIDER_RETRY_AFTER_ACTIVE", authDuringBackoff.DenialReasonCode);
        Assert.True(authDuringBackoff.RetryAfterSeconds > 0);

        var groqFallback = await service.TranslateRegionAsync(
            "Hold on!",
            "English", "Vietnamese", "Groq", "llama-3.3-70b-versatile", "Translate JSON.",
            null, null,
            primaryTranslateRawAsync: (_, _) => throw new InvalidOperationException("Groq must be blocked during Retry-After"),
            googleFreeFallbackRawAsync: (_, _) => Task.FromResult<string?>(
                JsonSerializer.Serialize(new { translations = new[] { new { id = "region_0", translated_text = "Khoan đã!" } } })),
            allowExplicitGoogleFallback: true,
            enforceBudgetHere: true);

        Assert.True(groqFallback.UsedFallback);
        Assert.Equal("Groq", groqFallback.FallbackFromProvider);
        Assert.Equal("Google Translate", groqFallback.EffectiveProvider);
        Assert.Equal("Khoan đã!", groqFallback.TranslatedText);
        Assert.NotNull(groqFallback.WarningMessage);
        Assert.Contains("Fallback: Groq → Google Translate", groqFallback.WarningMessage);
        Assert.Contains("không đảm bảo nhất quán xưng hô", groqFallback.WarningMessage);

        // 3) After Retry-After expires (31s later), Groq is authorized again
        now = now.AddSeconds(31);
        Assert.True(timedBudget.TryAuthorizeCall(50, "Groq").Allowed);
    }

    [Fact]
    public void RegionPopup_TokenStatusesAndSavingWordCreatesVocabAndClozeCard()
    {
        // Mark "the" as Known and "gate" as Learning; "running" stays Unknown
        _vocabRepo.SetStatus("en", "the", VocabStatus.Known);
        _vocabRepo.SetStatus("en", "gate", VocabStatus.Learning);

        var tokenizer = new EnglishRuleTokenizer();
        const string sentence = "He was running toward the gate.";
        var tokens = tokenizer.Tokenize(sentence);
        var statuses = _vocabRepo.GetStatusesForLemmas("en", tokens.Where(t => t.IsContentWord).Select(t => t.Lemma));

        Assert.Equal(VocabStatus.Known, statuses["the"]);
        Assert.Equal(VocabStatus.Learning, statuses["gate"]);
        Assert.False(statuses.ContainsKey("run")); // Unknown -> highlighted blue

        // Save "running" from popup -> creates vocab item + 1 Cloze flashcard
        var saved = _vocabRepo.SaveOrIncrementEncounter(new SaveVocabRequest(
            "en", "running", "run", "", "v", "chạy",
            sentence, "Cậu ấy đang chạy về phía cổng.", "region_crop.png", null, "EnglishComic", VocabStatus.Learning));

        // 1 card already created for "gate" (Learning) + 1 new card for "run" (Learning) = 2 total
        Assert.Equal(2, _cardRepo.CountCards());
        var card = _cardRepo.GetCardByVocabId(saved.Id)!;
        Assert.Equal("He was [___] toward the gate.", card.ClozeFront.ClozeText);
        Assert.Equal("region_crop.png", card.CropImageFilename);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
