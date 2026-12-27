using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using RSTGameTranslation.Learning.Core.Context;
using RSTGameTranslation.Learning.Core.CostControl;
using RSTGameTranslation.Learning.Core.Models;
using RSTGameTranslation.Learning.Core.RegionTranslate;
using RSTGameTranslation.Learning.Core.Storage;
using Xunit;

namespace RST.Learning.Core.Tests;

/// <summary>
/// Verifies the single-flow comic reading experience:
/// 1) Zero OCR/API calls on startup or while idle/scrolling.
/// 2) Natural Vietnamese comic prompt (e.g., "IS THIS THE STUDENT COUNCIL ROOM?" ->
///    "Đây là phòng hội học sinh à?", never literal calques).
/// 3) Max 1 Groq request per drag-select (0 on cache hit); Google fallback only on failure/quota.
/// </summary>
public sealed class SingleFlowComicTests : IDisposable
{
    private readonly string _tempDir;
    private readonly LearningDbContext _db;
    private readonly ApiBudgetGuard _budgetGuard;
    private readonly StoryContextRepository _storyRepo;

    public SingleFlowComicTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rst-singleflow-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new LearningDbContext(Path.Combine(_tempDir, "learning.db"));
        _db.InitializeSchema();
        _budgetGuard = new ApiBudgetGuard(_db, new ApiBudgetPolicy(MaxDailyRequests: 100, MaxDailyTokens: 100_000));
        _storyRepo = new StoryContextRepository(_db);
    }

    [Fact]
    public void ComicTranslationPrompt_EnforcesNaturalVietnameseAndStudentCouncilExample()
    {
        string prompt = ComicTranslationPrompt.Build("English", "Vietnamese");

        Assert.Contains("NEVER translate word-for-word", prompt);
        Assert.Contains("IS THIS THE STUDENT COUNCIL ROOM?", prompt);
        Assert.Contains("Đây là phòng hội học sinh à?", prompt);
        Assert.Contains("ALL CAPS", prompt);
        Assert.Contains("[STORY CONSISTENCY RULES]", prompt);
    }

    [Fact]
    public async Task SingleFlow_ZeroIdleCalls_ExactlyOneGroqCall_ZeroOnCacheHit_AndNaturalOutput()
    {
        var regionService = new RegionTranslationService(_budgetGuard);

        // 1) Startup / reading normally before pressing Ctrl+Alt+S: 0 API calls
        Assert.Equal(0, regionService.ApiRequestCount);
        Assert.Equal(0, regionService.CacheHitCount);

        var profile = _storyRepo.GetOrCreateProfileForRstProfile("SchoolComic", "en", "vi");
        _storyRepo.ApplyGenrePreset(profile.Id, GenrePresets.School);
        var bundle = _storyRepo.GetBundleByProfileId(profile.Id)!;

        int groqCalls = 0;
        int googleFallbackCalls = 0;
        string? capturedPrompt = null;

        // 2) User presses Ctrl+Alt+S on browser, drags 1 bubble -> exactly 1 Groq request, 0 Google fallback
        string prompt = ComicTranslationPrompt.Build("English", "Vietnamese");
        var r1 = await regionService.TranslateRegionAsync(
            sourceText: "IS THIS THE STUDENT COUNCIL ROOM?",
            sourceLanguage: "English",
            targetLanguage: "Vietnamese",
            primaryService: "Groq",
            primaryModel: "llama-3.3-70b-versatile",
            basePrompt: prompt,
            storyBundle: bundle,
            recentPairs: null,
            primaryTranslateRawAsync: (json, p) =>
            {
                groqCalls++;
                capturedPrompt = p;
                return Task.FromResult<string?>(JsonSerializer.Serialize(new
                {
                    text_blocks = new[] { new { id = "region_0", text = "Đây là phòng hội học sinh à?" } }
                }));
            },
            googleFreeFallbackRawAsync: (_, _) =>
            {
                googleFallbackCalls++;
                return Task.FromResult<string?>(null);
            },
            allowExplicitGoogleFallback: true,
            enforceBudgetHere: true);

        Assert.Equal(1, groqCalls);
        Assert.Equal(0, googleFallbackCalls);
        Assert.Equal(1, regionService.ApiRequestCount);
        Assert.False(r1.FromCache);
        Assert.False(r1.UsedFallback);
        Assert.Equal("Đây là phòng hội học sinh à?", r1.TranslatedText);
        Assert.DoesNotContain("Là này cái", r1.TranslatedText);
        Assert.NotNull(capturedPrompt);
        Assert.Contains("NEVER translate word-for-word", capturedPrompt);

        // 3) Popup closes & user scrolls page (no TranslateRegionAsync triggered) -> still 1 request total
        Assert.Equal(1, groqCalls);
        Assert.Equal(1, regionService.ApiRequestCount);

        // 4) Re-selecting the same bubble content -> 0 API requests (served from cache)
        var r2 = await regionService.TranslateRegionAsync(
            sourceText: "IS THIS THE STUDENT COUNCIL ROOM?",
            sourceLanguage: "English",
            targetLanguage: "Vietnamese",
            primaryService: "Groq",
            primaryModel: "llama-3.3-70b-versatile",
            basePrompt: prompt,
            storyBundle: bundle,
            recentPairs: null,
            primaryTranslateRawAsync: (_, _) => throw new InvalidOperationException("Must not call Groq on cache hit"),
            enforceBudgetHere: true);

        Assert.True(r2.FromCache);
        Assert.Equal(1, groqCalls);
        Assert.Equal(1, regionService.ApiRequestCount);
        Assert.Equal(1, regionService.CacheHitCount);
        Assert.Equal("Đây là phòng hội học sinh à?", r2.TranslatedText);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
