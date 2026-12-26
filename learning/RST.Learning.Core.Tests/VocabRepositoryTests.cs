using System;
using System.IO;
using RSTGameTranslation.Learning.Core.Storage;
using RSTGameTranslation.Learning.Core.Tokenization;
using RSTGameTranslation.Learning.Core.Vocab;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class VocabRepositoryTests : IDisposable
{
    private readonly string _tempDir;
    private readonly LearningDbContext _db;
    private readonly VocabRepository _repo;

    public VocabRepositoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rst-vocab-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new LearningDbContext(Path.Combine(_tempDir, "learning.db"));
        _db.InitializeSchema();
        _repo = new VocabRepository(_db);
    }

    [Fact]
    public void SaveSameLemmaTwice_DoesNotDuplicate_IncrementsEncounterAndAddsNewContext()
    {
        var first = _repo.SaveOrIncrementEncounter(new SaveVocabRequest(
            LanguageCode: "en",
            Surface: "running",
            Lemma: "run",
            Reading: "",
            PartOfSpeech: "v",
            MeaningShort: "chạy",
            SourceSentence: "He was running toward the station.",
            TranslatedSentence: "Cậu ấy đang chạy về phía nhà ga.",
            ImageFilename: "crop_1.png",
            StoryProfileId: null,
            RstProfileName: "SchoolGame",
            Status: VocabStatus.Learning));

        var second = _repo.SaveOrIncrementEncounter(new SaveVocabRequest(
            LanguageCode: "en",
            Surface: "Ran",
            Lemma: "RUN", // case-insensitive deduplication for English
            Reading: "",
            PartOfSpeech: "v",
            MeaningShort: "chạy",
            SourceSentence: "She ran out of time.",
            TranslatedSentence: "Cô ấy đã hết thời gian.",
            ImageFilename: "crop_2.png",
            StoryProfileId: null,
            RstProfileName: "SchoolGame",
            Status: VocabStatus.Learning));

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, _repo.CountAll("en"));
        Assert.Equal(2, second.EncounterCount);
        Assert.Equal(2, second.Encounters.Count);
        Assert.Equal("He was running toward the station.", second.Encounters[0].SourceSentence);
        Assert.Equal("She ran out of time.", second.Encounters[1].SourceSentence);
    }

    [Fact]
    public void SetStatusAndLookupStatuses_TracksKnownLearningIgnored()
    {
        _repo.SetStatus("ja", "食べる", VocabStatus.Known, "食べ", "たべる", "動詞");
        _repo.SetStatus("ja", "学校", VocabStatus.Learning, "学校", "がっこう", "名詞");
        _repo.SetStatus("ja", "私", VocabStatus.Ignored, "私", "わたし", "名詞");

        var statuses = _repo.GetStatusesForLemmas("ja", new[] { "食べる", "学校", "私", "未知" });
        Assert.Equal(VocabStatus.Known, statuses["食べる"]);
        Assert.Equal(VocabStatus.Learning, statuses["学校"]);
        Assert.Equal(VocabStatus.Ignored, statuses["私"]);
        Assert.False(statuses.ContainsKey("未知"));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
