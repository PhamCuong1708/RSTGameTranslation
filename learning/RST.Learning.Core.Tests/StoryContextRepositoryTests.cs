using System;
using System.IO;
using RSTGameTranslation.Learning.Core.Context;
using RSTGameTranslation.Learning.Core.Storage;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class StoryContextRepositoryTests : IDisposable
{
    private readonly string _tempDir;
    private readonly LearningDbContext _db;
    private readonly StoryContextRepository _repo;

    public StoryContextRepositoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rst-story-repo-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new LearningDbContext(Path.Combine(_tempDir, "learning.db"));
        _db.InitializeSchema();
        _repo = new StoryContextRepository(_db);
    }

    [Fact]
    public void CrudAndPresets_SyncWithRstProfileAndIncrementVersion()
    {
        var profile = _repo.GetOrCreateProfileForRstProfile("Persona5", "ja", "vi");
        Assert.Equal("Persona5", profile.RstProfileName);
        Assert.Equal(1, profile.Version);

        // Apply editable genre preset (school) and verify user can still customize afterwards
        var presetApplied = _repo.ApplyGenrePreset(profile.Id, GenrePresets.School);
        Assert.Equal(GenrePresets.School, presetApplied.GenrePreset);
        Assert.Contains("tớ", presetApplied.DefaultTone);
        Assert.Contains("-senpai", presetApplied.HonorificRules);
        Assert.True(presetApplied.Version > profile.Version);

        var customized = _repo.UpdateProfile(
            profile.Id,
            "Persona 5 Royal",
            "High school phantom thieves",
            "Thân mật kiểu học sinh",
            GenrePresets.School,
            presetApplied.HonorificRules + " -kun: giữ tên.");
        Assert.Equal("Persona 5 Royal", customized.Title);
        Assert.Equal(presetApplied.Version + 1, customized.Version);

        // Characters CRUD
        var ren = _repo.UpsertCharacter(
            profile.Id, null, "雨宮蓮", "Ren", new[] { "Joker" },
            "Nam", "Teen", "tớ", "điềm tĩnh", "Nhân vật chính");
        var ryuji = _repo.UpsertCharacter(
            profile.Id, null, "坂本竜司", "Ryuji", new[] { "Skull" },
            "Nam", "Teen", "tớ", "sôi nổi", "Bạn thân");

        // Directed relationship A -> B
        var rel = _repo.UpsertRelationship(profile.Id, ren.Id, ryuji.Id, "tớ", "cậu", "Bạn cùng lớp");
        Assert.Equal("tớ", rel.SelfPronoun);
        Assert.Equal("cậu", rel.AddressPronoun);

        // Glossary CRUD
        var term = _repo.UpsertGlossaryTerm(profile.Id, "秀尽学園", "Học viện Shujin", "Place");
        Assert.Equal("Học viện Shujin", term.TargetTerm);

        var bundle = _repo.GetBundleByProfileId(profile.Id)!;
        Assert.Equal(2, bundle.Characters.Count);
        Assert.Single(bundle.Relationships);
        Assert.Single(bundle.GlossaryTerms);
        Assert.True(bundle.Profile.Version >= 6);

        // Verify all 3 required genre presets exist
        Assert.NotNull(GenrePresets.TryGet(GenrePresets.School));
        Assert.NotNull(GenrePresets.TryGet(GenrePresets.ModernPolite));
        Assert.NotNull(GenrePresets.TryGet(GenrePresets.Wuxia));
    }

    [Fact]
    public void DialogueBlocks_SupportUnknownSpeakerAndPreserveVersionHistory()
    {
        var profile = _repo.GetOrCreateProfileForRstProfile("VN_Test");
        var hero = _repo.UpsertCharacter(profile.Id, null, "健二", "Kenji", null, "Nam", "Teen", "tớ", "", "");

        // Record v1 with unknown/narration speaker (null)
        var b1 = _repo.RecordDialogueTranslation("sess1", profile.Id, "blk_1", "おはよう。", "Chào cậu.", profile.Version, "Gemini", "gemini-2.5-flash", speakerCharacterId: null);
        Assert.Null(b1.SpeakerCharacterId);
        Assert.Equal(1, b1.LatestVersionNumber);

        // Assign speaker, then reset back to Unknown/Narration (null)
        _repo.AssignSpeaker(b1.Id, hero.Id, null);
        Assert.Equal(hero.Id, _repo.GetDialogueBlockById(b1.Id)!.SpeakerCharacterId);
        _repo.AssignSpeaker(b1.Id, null, null);
        Assert.Null(_repo.GetDialogueBlockById(b1.Id)!.SpeakerCharacterId);

        // Append v2 without overwriting v1
        var b2 = _repo.RecordDialogueTranslation("sess1", profile.Id, "blk_1", "おはよう。", "Chào anh.", profile.Version + 1, "Gemini", "gemini-2.5-flash");
        Assert.Equal(2, b2.Versions.Count);
        Assert.Equal("Chào cậu.", b2.Versions[0].TranslatedText);
        Assert.Equal("Chào anh.", b2.Versions[1].TranslatedText);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
