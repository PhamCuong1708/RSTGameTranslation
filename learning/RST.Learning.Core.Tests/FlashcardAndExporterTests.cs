using System;
using System.IO;
using RSTGameTranslation.Learning.Core.SRS;
using RSTGameTranslation.Learning.Core.Storage;
using RSTGameTranslation.Learning.Core.Tokenization;
using RSTGameTranslation.Learning.Core.Vocab;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class FlashcardAndExporterTests : IDisposable
{
    private readonly string _tempDir;
    private readonly LearningDbContext _db;
    private readonly VocabRepository _vocabRepo;
    private readonly FlashcardRepository _cardRepo;

    public FlashcardAndExporterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rst-flashcard-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new LearningDbContext(Path.Combine(_tempDir, "learning.db"));
        _db.InitializeSchema();
        _vocabRepo = new VocabRepository(_db);
        _cardRepo = new FlashcardRepository(_db, _vocabRepo);
    }

    [Fact]
    public void ClozeCardBuilder_BlanksExactPositionInEnglishAndJapaneseSentences()
    {
        var enCloze = ClozeCardBuilder.BuildCloze("He was running toward the pruned tree.", "running", "run", "en");
        Assert.True(enCloze.MatchedInSentence);
        Assert.Equal(7, enCloze.StartIndex);
        Assert.Equal(7, enCloze.Length);
        Assert.Equal("He was [___] toward the pruned tree.", enCloze.ClozeText);

        var jaCloze = ClozeCardBuilder.BuildCloze("私は学校でラーメンを食べました。", "食べ", "食べる", "ja");
        Assert.True(jaCloze.MatchedInSentence);
        Assert.Equal("私は学校でラーメンを[___]ました。", jaCloze.ClozeText);
    }

    [Fact]
    public void DuplicateVocabSave_DoesNotCreateDuplicateCard_AndAddsContext()
    {
        var v1 = _vocabRepo.SaveOrIncrementEncounter(new SaveVocabRequest(
            "en", "running", "run", "", "v", "chạy",
            "He was running fast.", "Cậu ấy đang chạy nhanh.", "crop1.png", null, "SchoolGame"));

        var v2 = _vocabRepo.SaveOrIncrementEncounter(new SaveVocabRequest(
            "en", "ran", "run", "", "v", "chạy",
            "She ran home early.", "Cô ấy đã chạy về nhà sớm.", "crop2.png", null, "SchoolGame"));

        Assert.Equal(v1.Id, v2.Id);
        Assert.Equal(1, _cardRepo.CountCards());

        var card = _cardRepo.GetCardByVocabId(v1.Id)!;
        Assert.Equal("She ran home early.", card.ContextSentence);
        Assert.Equal("crop2.png", card.CropImageFilename);
    }

    [Fact]
    public void SubmitReviews_RecordsFullReviewLogsAndAutoGraduatesToKnown()
    {
        var v = _vocabRepo.SaveOrIncrementEncounter(new SaveVocabRequest(
            "ja", "学校", "学校", "がっこう", "名詞", "school; trường học",
            "私は学校へ行きます。", "Tôi đi đến trường.", "", null, "SakuraVN"));
        var card = _cardRepo.GetCardByVocabId(v.Id)!;

        var t0 = new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);

        // 1) Again (lapse/learning)
        var r1 = _cardRepo.SubmitReview(card.CardId, ReviewRating.Again, t0);
        Assert.Equal(0, r1.Outcome.ScheduledDays);
        Assert.False(r1.GraduatedToKnown);

        // 2) Good (same day -> short-term -> scheduled days >= 1)
        var r2 = _cardRepo.SubmitReview(card.CardId, ReviewRating.Good, t0.AddMinutes(5));
        Assert.True(r2.Outcome.ScheduledDays >= 1);

        // 3) Hard on due date
        var t2 = r2.UpdatedCard.FsrsState.DueUtc;
        var r3 = _cardRepo.SubmitReview(card.CardId, ReviewRating.Hard, t2);
        Assert.True(r3.Outcome.ScheduledDays >= 1);

        // 4) Easy on due date -> large stability jump, keep reviewing Good/Easy until Stability >= 21d
        var current = r3.UpdatedCard;
        bool graduated = r3.GraduatedToKnown;
        for (int i = 0; i < 4 && !graduated; i++)
        {
            var next = _cardRepo.SubmitReview(card.CardId, ReviewRating.Easy, current.FsrsState.DueUtc);
            current = next.UpdatedCard;
            graduated = next.GraduatedToKnown;
        }

        Assert.True(graduated);
        Assert.Equal(VocabStatus.Known, current.Vocab.Status);
        Assert.True(current.FsrsState.Stability >= Fsrs5Scheduler.MasteryStabilityDays);

        var logs = _cardRepo.GetReviewLogs(card.CardId);
        Assert.True(logs.Count >= 4);
        Assert.Equal(ReviewRating.Again, logs[0].Rating);
        Assert.Equal(ReviewRating.Good, logs[1].Rating);
        Assert.Equal(ReviewRating.Hard, logs[2].Rating);
        Assert.True(logs[^1].StabilityAfter >= Fsrs5Scheduler.MasteryStabilityDays);
    }

    [Fact]
    public void ExportCsvAndAnkiTsv_ProduceValidReopenableFilesWithRequiredColumns()
    {
        _vocabRepo.SaveOrIncrementEncounter(new SaveVocabRequest(
            "en", "running", "run", "", "v", "chạy, vận hành",
            "He was running, fast.", "Cậu ấy đang chạy nhanh.", "", null, "SchoolGame",
            ContextMeaning: "chạy bộ", Notes: "Động từ hay gặp"));

        var items = _vocabRepo.SearchVocab();

        // CSV export
        using var csvWriter = new StringWriter();
        VocabExporter.ExportCsv(items, csvWriter);
        string[] csvLines = csvWriter.ToString().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, csvLines.Length);
        Assert.StartsWith("Language,Lemma,Surface,Reading,PartOfSpeech,Status,EncounterCount,Meaning,ContextMeaning,SourceSentence,TranslatedSentence,StoryProfile,Notes", csvLines[0]);
        Assert.Contains("\"chạy, vận hành\"", csvLines[1]);
        Assert.Contains("\"He was running, fast.\"", csvLines[1]);

        // Anki TSV export
        using var tsvWriter = new StringWriter();
        VocabExporter.ExportAnkiTsv(items, tsvWriter);
        string[] tsvLines = tsvWriter.ToString().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, tsvLines.Length); // 3 header directives + 1 card row
        Assert.Equal("#separator:tab", tsvLines[0]);
        string[] cols = tsvLines[3].Split('\t');
        Assert.Equal(7, cols.Length);
        Assert.Contains("{{c1::running}}", cols[0]);
        Assert.Equal("run", cols[1]);
        Assert.Contains("chạy bộ", cols[3]);
        Assert.Equal("He was running, fast.", cols[4]);
        Assert.Equal("Cậu ấy đang chạy nhanh.", cols[5]);
        Assert.Contains("SchoolGame", cols[6]);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
