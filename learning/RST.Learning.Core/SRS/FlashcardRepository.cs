using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;
using RSTGameTranslation.Learning.Core.Storage;
using RSTGameTranslation.Learning.Core.Tokenization;
using RSTGameTranslation.Learning.Core.Vocab;

namespace RSTGameTranslation.Learning.Core.SRS;

public sealed record FlashcardRecord(
    long CardId,
    long VocabId,
    FsrsCardState FsrsState,
    VocabItemRecord Vocab,
    ClozeResult ClozeFront,
    string ContextSentence,
    string ContextTranslation,
    string CropImageFilename);

public sealed record ReviewLogRecord(
    long Id,
    long CardId,
    ReviewRating Rating,
    DateTimeOffset ReviewedAtUtc,
    int ElapsedDays,
    int ScheduledDays,
    CardState StateBefore,
    double StabilityBefore,
    double DifficultyBefore,
    double StabilityAfter,
    double DifficultyAfter);

public sealed record SubmitReviewResult(
    FlashcardRecord UpdatedCard,
    FsrsScheduleOutcome Outcome,
    bool GraduatedToKnown,
    bool RevertedToLearning);

/// <summary>
/// SQLite repository managing one primary FSRS-5 flashcard per vocab_item,
/// due review queues, full review_logs persistence, and automatic Learning -> Known graduation.
/// </summary>
public sealed class FlashcardRepository
{
    private readonly LearningDbContext _db;
    private readonly VocabRepository _vocabRepo;
    private readonly Fsrs5Scheduler _scheduler;

    public FlashcardRepository(LearningDbContext db, VocabRepository vocabRepo, Fsrs5Scheduler? scheduler = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _vocabRepo = vocabRepo ?? throw new ArgumentNullException(nameof(vocabRepo));
        _scheduler = scheduler ?? new Fsrs5Scheduler();
    }

    public Fsrs5Scheduler Scheduler => _scheduler;

    /// <summary>
    /// Ensures exactly one primary card exists for <paramref name="vocabId"/> (never duplicates).
    /// </summary>
    public long EnsureCardForVocab(long vocabId, DateTimeOffset? nowUtc = null)
    {
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        using var conn = _db.OpenConnection();
        using var find = conn.CreateCommand();
        find.CommandText = "SELECT id FROM cards WHERE vocab_id = $vid LIMIT 1;";
        find.Parameters.AddWithValue("$vid", vocabId);
        object? existing = find.ExecuteScalar();
        if (existing != null && existing != DBNull.Value)
            return Convert.ToInt64(existing, CultureInfo.InvariantCulture);

        using var ins = conn.CreateCommand();
        ins.CommandText = """
            INSERT INTO cards (
                vocab_id, state, due_utc, stability, difficulty,
                elapsed_days, scheduled_days, reps, lapses, last_review_utc
            )
            VALUES ($vid, 0, $due, 0, 0, 0, 0, 0, 0, NULL);
            SELECT last_insert_rowid();
            """;
        ins.Parameters.AddWithValue("$vid", vocabId);
        ins.Parameters.AddWithValue("$due", now.ToString("O"));
        return (long)ins.ExecuteScalar()!;
    }

    public int CountCards()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM cards;";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public FlashcardRecord? GetCardByVocabId(long vocabId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, vocab_id, state, due_utc, stability, difficulty,
                   elapsed_days, scheduled_days, reps, lapses, last_review_utc
            FROM cards
            WHERE vocab_id = $vid
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$vid", vocabId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return null;

        return MapCard(r);
    }

    public FlashcardRecord? GetCardById(long cardId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, vocab_id, state, due_utc, stability, difficulty,
                   elapsed_days, scheduled_days, reps, lapses, last_review_utc
            FROM cards
            WHERE id = $id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", cardId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return null;

        return MapCard(r);
    }

    /// <summary>
    /// Returns due cards ordered by due date ascending (excludes Ignored vocab items).
    /// </summary>
    public IReadOnlyList<FlashcardRecord> GetDueCards(DateTimeOffset? nowUtc = null, int limit = 100)
    {
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        var cards = new List<FlashcardRecord>();

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.id, c.vocab_id, c.state, c.due_utc, c.stability, c.difficulty,
                   c.elapsed_days, c.scheduled_days, c.reps, c.lapses, c.last_review_utc
            FROM cards c
            INNER JOIN vocab_items v ON v.id = c.vocab_id
            WHERE c.due_utc <= $now
              AND v.status <> $ignored
            ORDER BY c.due_utc ASC, c.id ASC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$now", now.ToString("O"));
        cmd.Parameters.AddWithValue("$ignored", (int)VocabStatus.Ignored);
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var card = MapCard(r);
            if (card != null)
                cards.Add(card);
        }

        return cards;
    }

    /// <summary>
    /// Schedules the card using FSRS-5, persists updated card state + full review_log,
    /// and automatically graduates Learning -> Known when mastery stability/reps threshold is reached.
    /// </summary>
    public SubmitReviewResult SubmitReview(long cardId, ReviewRating rating, DateTimeOffset? nowUtc = null)
    {
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        FlashcardRecord current = GetCardById(cardId)
            ?? throw new InvalidOperationException($"Flashcard {cardId} not found.");

        FsrsCardState before = current.FsrsState;
        FsrsScheduleOutcome outcome = _scheduler.Schedule(before, rating, now);
        FsrsCardState after = outcome.NextCard;

        bool graduatedToKnown = false;
        bool revertedToLearning = false;
        VocabStatus nextVocabStatus = current.Vocab.Status;

        if (current.Vocab.Status == VocabStatus.Learning && Fsrs5Scheduler.HasReachedMastery(after, rating))
        {
            nextVocabStatus = VocabStatus.Known;
            graduatedToKnown = true;
        }
        else if (current.Vocab.Status == VocabStatus.Known && rating == ReviewRating.Again)
        {
            nextVocabStatus = VocabStatus.Learning;
            revertedToLearning = true;
        }

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        using (var upd = conn.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = """
                UPDATE cards
                SET state = $state,
                    due_utc = $due,
                    stability = $stab,
                    difficulty = $diff,
                    elapsed_days = $elapsed,
                    scheduled_days = $sched,
                    reps = $reps,
                    lapses = $lapses,
                    last_review_utc = $last
                WHERE id = $id;
                """;
            upd.Parameters.AddWithValue("$state", (int)after.State);
            upd.Parameters.AddWithValue("$due", after.DueUtc.ToString("O"));
            upd.Parameters.AddWithValue("$stab", after.Stability);
            upd.Parameters.AddWithValue("$diff", after.Difficulty);
            upd.Parameters.AddWithValue("$elapsed", after.ElapsedDays);
            upd.Parameters.AddWithValue("$sched", after.ScheduledDays);
            upd.Parameters.AddWithValue("$reps", after.Reps);
            upd.Parameters.AddWithValue("$lapses", after.Lapses);
            upd.Parameters.AddWithValue("$last", after.LastReviewUtc.HasValue ? after.LastReviewUtc.Value.ToString("O") : DBNull.Value);
            upd.Parameters.AddWithValue("$id", cardId);
            upd.ExecuteNonQuery();
        }

        using (var log = conn.CreateCommand())
        {
            log.Transaction = tx;
            log.CommandText = """
                INSERT INTO review_logs (
                    card_id, rating, reviewed_at_utc, elapsed_days, scheduled_days,
                    state_before, stability_before, difficulty_before, stability_after, difficulty_after
                )
                VALUES ($cid, $rating, $at, $elapsed, $sched, $stBefore, $sBefore, $dBefore, $sAfter, $dAfter);
                """;
            log.Parameters.AddWithValue("$cid", cardId);
            log.Parameters.AddWithValue("$rating", (int)rating);
            log.Parameters.AddWithValue("$at", now.ToString("O"));
            log.Parameters.AddWithValue("$elapsed", outcome.ElapsedDays);
            log.Parameters.AddWithValue("$sched", outcome.ScheduledDays);
            log.Parameters.AddWithValue("$stBefore", (int)before.State);
            log.Parameters.AddWithValue("$sBefore", before.Stability);
            log.Parameters.AddWithValue("$dBefore", before.Difficulty);
            log.Parameters.AddWithValue("$sAfter", after.Stability);
            log.Parameters.AddWithValue("$dAfter", after.Difficulty);
            log.ExecuteNonQuery();
        }

        if (nextVocabStatus != current.Vocab.Status)
        {
            using var vUpd = conn.CreateCommand();
            vUpd.Transaction = tx;
            vUpd.CommandText = "UPDATE vocab_items SET status = $status, updated_at_utc = $now WHERE id = $vid;";
            vUpd.Parameters.AddWithValue("$status", (int)nextVocabStatus);
            vUpd.Parameters.AddWithValue("$now", now.ToString("O"));
            vUpd.Parameters.AddWithValue("$vid", current.VocabId);
            vUpd.ExecuteNonQuery();
        }

        tx.Commit();

        FlashcardRecord updatedCard = GetCardById(cardId)!;
        return new SubmitReviewResult(updatedCard, outcome, graduatedToKnown, revertedToLearning);
    }

    public IReadOnlyList<ReviewLogRecord> GetReviewLogs(long cardId)
    {
        var logs = new List<ReviewLogRecord>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, card_id, rating, reviewed_at_utc, elapsed_days, scheduled_days,
                   state_before, stability_before, difficulty_before, stability_after, difficulty_after
            FROM review_logs
            WHERE card_id = $cid
            ORDER BY id ASC;
            """;
        cmd.Parameters.AddWithValue("$cid", cardId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            logs.Add(new ReviewLogRecord(
                Id: r.GetInt64(0),
                CardId: r.GetInt64(1),
                Rating: (ReviewRating)r.GetInt32(2),
                ReviewedAtUtc: DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture),
                ElapsedDays: r.GetInt32(4),
                ScheduledDays: r.GetInt32(5),
                StateBefore: (CardState)r.GetInt32(6),
                StabilityBefore: r.GetDouble(7),
                DifficultyBefore: r.GetDouble(8),
                StabilityAfter: r.GetDouble(9),
                DifficultyAfter: r.GetDouble(10)));
        }

        return logs;
    }

    private FlashcardRecord? MapCard(SqliteDataReader r)
    {
        long cardId = r.GetInt64(0);
        long vocabId = r.GetInt64(1);
        var state = new FsrsCardState(
            State: (CardState)r.GetInt32(2),
            DueUtc: DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture),
            Stability: r.GetDouble(4),
            Difficulty: r.GetDouble(5),
            ElapsedDays: r.GetInt32(6),
            ScheduledDays: r.GetInt32(7),
            Reps: r.GetInt32(8),
            Lapses: r.GetInt32(9),
            LastReviewUtc: r.IsDBNull(10) ? null : DateTimeOffset.Parse(r.GetString(10), CultureInfo.InvariantCulture));

        VocabItemRecord? vocab = _vocabRepo.GetById(vocabId);
        if (vocab == null)
            return null;

        // Prefer latest encounter context, falling back to vocab_items primary fields
        string sentence = vocab.Encounters.Count > 0 ? vocab.Encounters[^1].SourceSentence : vocab.ExampleSource;
        string translation = vocab.Encounters.Count > 0 ? vocab.Encounters[^1].TranslatedSentence : vocab.ExampleTranslation;
        string cropImage = vocab.Encounters.Count > 0 && !string.IsNullOrWhiteSpace(vocab.Encounters[^1].ImageFilename)
            ? vocab.Encounters[^1].ImageFilename
            : vocab.ImageFilename;

        var cloze = ClozeCardBuilder.BuildCloze(sentence, vocab.Surface, vocab.Lemma, vocab.LanguageCode);
        return new FlashcardRecord(cardId, vocabId, state, vocab, cloze, sentence, translation, cropImage);
    }
}
