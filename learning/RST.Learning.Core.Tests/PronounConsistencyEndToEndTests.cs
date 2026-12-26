using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using RSTGameTranslation.Learning.Core.Context;
using RSTGameTranslation.Learning.Core.CostControl;
using RSTGameTranslation.Learning.Core.Storage;
using Xunit;

namespace RST.Learning.Core.Tests;

/// <summary>
/// Mandatory Phase 2 end-to-end verification:
/// 1) 12-block Japanese dialogue maintains one consistent pronoun pair & proper noun throughout.
/// 2) Editing pronoun ("cậu" -> "anh") increments storyProfileVersion, invalidates cache so stale
///    translations are never returned, updates all blocks on re-translate, and preserves v1 history.
/// </summary>
public sealed class PronounConsistencyEndToEndTests : IDisposable
{
    private readonly string _tempDir;
    private readonly LearningDbContext _db;
    private readonly StoryContextRepository _repo;
    private readonly ApiBudgetGuard _budgetGuard;
    private readonly RetranslationWorkflow _workflow;

    public PronounConsistencyEndToEndTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rst-pronoun-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new LearningDbContext(Path.Combine(_tempDir, "learning.db"));
        _db.InitializeSchema();
        _repo = new StoryContextRepository(_db);
        _budgetGuard = new ApiBudgetGuard(_db, new ApiBudgetPolicy(MaxDailyRequests: 50, MaxDailyTokens: 100_000));
        _workflow = new RetranslationWorkflow(_repo, _budgetGuard);
    }

    [Fact]
    public async Task TenPlusBlocks_StayConsistent_AndEditCauToAnh_InvalidatesCacheAndPreservesOldVersion()
    {
        const string sessionId = "session-e2e-01";
        var profile = _repo.GetOrCreateProfileForRstProfile("SakuraVN", "ja", "vi");
        _repo.ApplyGenrePreset(profile.Id, GenrePresets.School);

        var aoi = _repo.UpsertCharacter(profile.Id, null, "葵", "Aoi", null, "Nữ", "Teen", "tớ", "thân mật", "");
        var ren = _repo.UpsertCharacter(profile.Id, null, "蓮", "Ren", null, "Nam", "Teen", "tớ", "ôn hòa", "");
        _repo.UpsertRelationship(profile.Id, aoi.Id, ren.Id, selfPronoun: "tớ", addressPronoun: "cậu", toneNote: "Bạn học");
        _repo.UpsertGlossaryTerm(profile.Id, "桜ヶ丘高校", "Trường Sakuragaoka", "Place");

        // 12 Japanese dialogue blocks (11 spoken by Aoi->Ren + 1 narration block with null speaker)
        var sourceLines = new[]
        {
            "おはよう、蓮。桜ヶ丘高校へ一緒に行こう。",
            "昨日のノート、持ってきたよ。",
            "本当に大丈夫？顔色が悪いよ。",
            "桜ヶ丘高校の屋上で昼ごはんを食べよう。",
            "放課後、部活が終わったら待ってるね。",
            "さっきの数学の問題、わかった？",
            "ほら、ここに答えが書いてあるよ。",
            "雨が降りそうだから傘を持って行って。",
            "桜ヶ丘高校の文化祭、楽しみだね。",
            "明日も同じ時間に駅前で会おう。",
            "約束だよ、絶対忘れないでね。",
            "夕日が校庭を静かに照らしていた。" // Block 12: Unknown / Narration (speaker = null)
        };

        var bundleV1 = _repo.GetBundleByProfileId(profile.Id)!;
        var cache = new Dictionary<string, Dictionary<string, string>>();
        string cacheKeyV1 = TranslationCacheKeyBuilder.BuildCacheContextKey(
            "Gemini", "gemini-2.5-flash", "ja", "vi", "base", "game", bundleV1.Profile.Id, bundleV1.Profile.Version);

        // Seed 12 dialogue blocks with speaker assignments
        var initialBlocks = new List<DialogueBlockRecord>();
        for (int i = 0; i < sourceLines.Length; i++)
        {
            long? speakerId = i < 11 ? aoi.Id : null;
            long? listenerId = i < 11 ? ren.Id : null;
            var rec = _repo.RecordDialogueTranslation(
                sessionId, profile.Id, $"blk_{i + 1}", sourceLines[i], "(pending)",
                bundleV1.Profile.Version, "Gemini", "gemini-2.5-flash", speakerId, listenerId);
            initialBlocks.Add(rec);
        }

        // First translation pass (v1 rules: Aoi -> Ren uses tớ / cậu)
        var pass1 = await _workflow.RetranslateBlocksAsync(
            sessionId, profile.Id, "Gemini", "gemini-2.5-flash", "Japanese", "Vietnamese",
            "Translate JSON.", initialBlocks,
            translateRawJsonAsync: SimulatePromptDrivenLlmAsync,
            enforceBudgetHere: true,
            batchSize: 6);

        Assert.False(pass1.BlockedByBudget);
        Assert.Equal(2, pass1.RequestsSent); // 12 blocks / batchSize 6 = 2 requests
        Assert.Equal(12, pass1.UpdatedBlocks.Count);

        // Store v1 results in simulated cache under cacheKeyV1
        cache[cacheKeyV1] = pass1.UpdatedBlocks.ToDictionary(b => b.SourceText, b => b.LatestTranslation);

        // Assert all 11 Aoi->Ren blocks consistently use "tớ" & "cậu", and all 3 proper-noun blocks use "Trường Sakuragaoka"
        foreach (var b in pass1.UpdatedBlocks.Take(11))
        {
            Assert.Contains("tớ", b.LatestTranslation);
            Assert.Contains("cậu", b.LatestTranslation);
            Assert.DoesNotContain("anh", b.LatestTranslation);
        }
        Assert.Equal(3, pass1.UpdatedBlocks.Count(b => b.LatestTranslation.Contains("Trường Sakuragaoka")));

        // User edits pronoun: "cậu" -> "anh" (and self "tớ" -> "em")
        _repo.UpsertRelationship(profile.Id, aoi.Id, ren.Id, selfPronoun: "em", addressPronoun: "anh", toneNote: "Đàn anh");
        var bundleV2 = _repo.GetBundleByProfileId(profile.Id)!;
        Assert.True(bundleV2.Profile.Version > bundleV1.Profile.Version);

        // Cache key MUST change so old "cậu" translations are NEVER returned from cache
        string cacheKeyV2 = TranslationCacheKeyBuilder.BuildCacheContextKey(
            "Gemini", "gemini-2.5-flash", "ja", "vi", "base", "game", bundleV2.Profile.Id, bundleV2.Profile.Version);
        Assert.NotEqual(cacheKeyV1, cacheKeyV2);
        Assert.False(cache.ContainsKey(cacheKeyV2));

        // Second translation pass (re-translate all 12 blocks under v2 rules)
        var sessionBlocksBeforeV2 = _repo.GetSessionDialogueBlocks(sessionId, profile.Id);
        var pass2 = await _workflow.RetranslateBlocksAsync(
            sessionId, profile.Id, "Gemini", "gemini-2.5-flash", "Japanese", "Vietnamese",
            "Translate JSON.", sessionBlocksBeforeV2,
            translateRawJsonAsync: SimulatePromptDrivenLlmAsync,
            enforceBudgetHere: true,
            batchSize: 6);

        Assert.False(pass2.BlockedByBudget);
        Assert.Equal(12, pass2.UpdatedBlocks.Count);

        // Every Aoi->Ren block now uses "em" & "anh", AND previous version ("cậu") is preserved and readable
        foreach (var b in pass2.UpdatedBlocks.Take(11))
        {
            Assert.Contains("em", b.LatestTranslation);
            Assert.Contains("anh", b.LatestTranslation);
            Assert.DoesNotContain("cậu", b.LatestTranslation);

            // Version history has initial pending (v1), pass1 "cậu" (v2), and pass2 "anh" (v3)
            Assert.Equal(3, b.Versions.Count);
            Assert.Contains("cậu", b.Versions[1].TranslatedText);
            Assert.Contains("anh", b.Versions[2].TranslatedText);
        }

        // ApiBudgetGuard recorded all 4 calls (2 in pass1 + 2 in pass2)
        var usage = _budgetGuard.GetUsageSnapshot();
        Assert.Equal(4, usage.DailyRequests);
        Assert.True(usage.DailyTokens > 0);
    }

    /// <summary>
    /// Deterministic LLM stub that reads the compiled Pronoun Matrix and Glossary directly
    /// from the prompt to verify ContextPromptCompiler actually communicates the rules.
    /// </summary>
    private static Task<string?> SimulatePromptDrivenLlmAsync(string jsonData, string prompt)
    {
        var relMatch = Regex.Match(prompt, @"Aoi -> Ren: self=""([^""]+)"", address=""([^""]+)""");
        string selfP = relMatch.Success ? relMatch.Groups[1].Value : "tôi";
        string addrP = relMatch.Success ? relMatch.Groups[2].Value : "bạn";

        var glossaryMatch = Regex.Match(prompt, @"桜ヶ丘高校 => ([^\r\n]+)");
        string schoolName = glossaryMatch.Success ? glossaryMatch.Groups[1].Value.Trim() : "Sakuragaoka";

        using JsonDocument doc = JsonDocument.Parse(jsonData);
        var outputBlocks = new List<object>();

        foreach (JsonElement blk in doc.RootElement.GetProperty("text_blocks").EnumerateArray())
        {
            string id = blk.GetProperty("id").GetString()!;
            string text = blk.GetProperty("text").GetString()!;

            bool isNarration = prompt.Contains($"- {id}: Unknown/Narration", StringComparison.Ordinal);
            string translated = isNarration
                ? "Hoàng hôn lặng lẽ chiếu xuống sân trường."
                : $"{selfP} nói với {addrP}: {(text.Contains("桜ヶ丘高校") ? $"hãy đến {schoolName}" : text)}";

            outputBlocks.Add(new { id, text = translated });
        }

        string payload = JsonSerializer.Serialize(new
        {
            text_blocks = outputBlocks,
            usageMetadata = new { promptTokenCount = 150, candidatesTokenCount = 80, thoughtsTokenCount = 0 }
        });
        return Task.FromResult<string?>(payload);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
