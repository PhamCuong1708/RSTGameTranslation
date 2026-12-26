using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using RSTGameTranslation.Learning.Core.Storage;
using RSTGameTranslation.Learning.Core.Tokenization;

namespace RSTGameTranslation.Learning.Core.Vocab;

/// <summary>
/// SQLite repository for learner vocabulary items and context encounters.
/// Guarantees strict deduplication by (language_code, normalized_lemma): re-saving
/// an existing lemma increments encounter_count and appends the new context sentence.
/// </summary>
public sealed class VocabRepository
{
    private readonly LearningDbContext _db;

    public VocabRepository(LearningDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public VocabItemRecord SaveOrIncrementEncounter(SaveVocabRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.LanguageCode))
            throw new ArgumentException("Language code is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Lemma))
            throw new ArgumentException("Lemma is required.", nameof(request));

        string lang = TokenizerRegistry.NormalizeLanguageCode(request.LanguageCode, request.Lemma);
        string lemma = NormalizeLemma(lang, request.Lemma);
        string now = DateTimeOffset.UtcNow.ToString("O");

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        long vocabId;
        using (var find = conn.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = "SELECT id FROM vocab_items WHERE language_code = $lang AND lemma = $lemma;";
            find.Parameters.AddWithValue("$lang", lang);
            find.Parameters.AddWithValue("$lemma", lemma);
            object? existing = find.ExecuteScalar();

            if (existing != null && existing != DBNull.Value)
            {
                vocabId = Convert.ToInt64(existing, CultureInfo.InvariantCulture);
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE vocab_items
                    SET encounter_count = encounter_count + 1,
                        status = $status,
                        meaning_short = CASE WHEN $meaning <> '' THEN $meaning ELSE meaning_short END,
                        context_meaning = CASE WHEN $ctxMean <> '' THEN $ctxMean ELSE context_meaning END,
                        reading = CASE WHEN $reading <> '' THEN $reading ELSE reading END,
                        part_of_speech = CASE WHEN $pos <> '' THEN $pos ELSE part_of_speech END,
                        example_source = CASE WHEN $exSrc <> '' THEN $exSrc ELSE example_source END,
                        example_translation = CASE WHEN $exTrans <> '' THEN $exTrans ELSE example_translation END,
                        image_filename = CASE WHEN $img <> '' THEN $img ELSE image_filename END,
                        rst_profile_name = CASE WHEN $rstProf <> '' THEN $rstProf ELSE rst_profile_name END,
                        updated_at_utc = $now
                    WHERE id = $id;
                    """;
                upd.Parameters.AddWithValue("$status", (int)request.Status);
                upd.Parameters.AddWithValue("$meaning", request.MeaningShort?.Trim() ?? string.Empty);
                upd.Parameters.AddWithValue("$ctxMean", request.ContextMeaning?.Trim() ?? string.Empty);
                upd.Parameters.AddWithValue("$reading", request.Reading?.Trim() ?? string.Empty);
                upd.Parameters.AddWithValue("$pos", request.PartOfSpeech?.Trim() ?? string.Empty);
                upd.Parameters.AddWithValue("$exSrc", request.SourceSentence?.Trim() ?? string.Empty);
                upd.Parameters.AddWithValue("$exTrans", request.TranslatedSentence?.Trim() ?? string.Empty);
                upd.Parameters.AddWithValue("$img", request.ImageFilename?.Trim() ?? string.Empty);
                upd.Parameters.AddWithValue("$rstProf", request.RstProfileName?.Trim() ?? string.Empty);
                upd.Parameters.AddWithValue("$now", now);
                upd.Parameters.AddWithValue("$id", vocabId);
                upd.ExecuteNonQuery();
            }
            else
            {
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO vocab_items (
                        language_code, surface, lemma, reading, part_of_speech,
                        meaning_short, example_source, example_translation, image_filename,
                        story_profile_id, notes, status, encounter_count, context_meaning,
                        ai_explanation, ai_provider, rst_profile_name, created_at_utc, updated_at_utc
                    )
                    VALUES (
                        $lang, $surface, $lemma, $reading, $pos,
                        $meaning, $exSrc, $exTrans, $img,
                        $profileId, $notes, $status, 1, $ctxMean,
                        '', '', $rstProf, $now, $now
                    );
                    SELECT last_insert_rowid();
                    """;
                ins.Parameters.AddWithValue("$lang", lang);
                ins.Parameters.AddWithValue("$surface", request.Surface?.Trim() ?? lemma);
                ins.Parameters.AddWithValue("$lemma", lemma);
                ins.Parameters.AddWithValue("$reading", request.Reading?.Trim() ?? string.Empty);
                ins.Parameters.AddWithValue("$pos", request.PartOfSpeech?.Trim() ?? string.Empty);
                ins.Parameters.AddWithValue("$meaning", request.MeaningShort?.Trim() ?? string.Empty);
                ins.Parameters.AddWithValue("$exSrc", request.SourceSentence?.Trim() ?? string.Empty);
                ins.Parameters.AddWithValue("$exTrans", request.TranslatedSentence?.Trim() ?? string.Empty);
                ins.Parameters.AddWithValue("$img", request.ImageFilename?.Trim() ?? string.Empty);
                ins.Parameters.AddWithValue("$profileId", request.StoryProfileId.HasValue ? request.StoryProfileId.Value : DBNull.Value);
                ins.Parameters.AddWithValue("$notes", request.Notes?.Trim() ?? string.Empty);
                ins.Parameters.AddWithValue("$status", (int)request.Status);
                ins.Parameters.AddWithValue("$ctxMean", request.ContextMeaning?.Trim() ?? string.Empty);
                ins.Parameters.AddWithValue("$rstProf", request.RstProfileName?.Trim() ?? string.Empty);
                ins.Parameters.AddWithValue("$now", now);
                vocabId = (long)ins.ExecuteScalar()!;
            }
        }

        // Always append the new context encounter when a source sentence is provided
        if (!string.IsNullOrWhiteSpace(request.SourceSentence))
        {
            using var enc = conn.CreateCommand();
            enc.Transaction = tx;
            enc.CommandText = """
                INSERT INTO vocab_encounters (
                    vocab_id, source_sentence, translated_sentence, image_filename, rst_profile_name, captured_at_utc
                )
                VALUES ($vid, $src, $trans, $img, $rstProf, $now);
                """;
            enc.Parameters.AddWithValue("$vid", vocabId);
            enc.Parameters.AddWithValue("$src", request.SourceSentence.Trim());
            enc.Parameters.AddWithValue("$trans", request.TranslatedSentence?.Trim() ?? string.Empty);
            enc.Parameters.AddWithValue("$img", request.ImageFilename?.Trim() ?? string.Empty);
            enc.Parameters.AddWithValue("$rstProf", request.RstProfileName?.Trim() ?? string.Empty);
            enc.Parameters.AddWithValue("$now", now);
            enc.ExecuteNonQuery();
        }

        // Automatically ensure one primary flashcard exists for Learning words (UNIQUE(vocab_id))
        if (request.Status == VocabStatus.Learning)
        {
            using var cardIns = conn.CreateCommand();
            cardIns.Transaction = tx;
            cardIns.CommandText = """
                INSERT OR IGNORE INTO cards (
                    vocab_id, state, due_utc, stability, difficulty,
                    elapsed_days, scheduled_days, reps, lapses, last_review_utc
                )
                VALUES ($vid, 0, $now, 0, 0, 0, 0, 0, 0, NULL);
                """;
            cardIns.Parameters.AddWithValue("$vid", vocabId);
            cardIns.Parameters.AddWithValue("$now", now);
            cardIns.ExecuteNonQuery();
        }

        tx.Commit();
        return GetById(vocabId)!;
    }

    public VocabItemRecord SetStatus(
        string languageCode,
        string lemma,
        VocabStatus status,
        string surface = "",
        string reading = "",
        string partOfSpeech = "")
    {
        string lang = TokenizerRegistry.NormalizeLanguageCode(languageCode, lemma);
        string normLemma = NormalizeLemma(lang, lemma);
        string now = DateTimeOffset.UtcNow.ToString("O");

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        long vocabId;
        using (var find = conn.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = "SELECT id FROM vocab_items WHERE language_code = $lang AND lemma = $lemma;";
            find.Parameters.AddWithValue("$lang", lang);
            find.Parameters.AddWithValue("$lemma", normLemma);
            object? existing = find.ExecuteScalar();
            if (existing != null && existing != DBNull.Value)
            {
                vocabId = Convert.ToInt64(existing, CultureInfo.InvariantCulture);
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE vocab_items SET status = $status, updated_at_utc = $now WHERE id = $id;";
                upd.Parameters.AddWithValue("$status", (int)status);
                upd.Parameters.AddWithValue("$now", now);
                upd.Parameters.AddWithValue("$id", vocabId);
                upd.ExecuteNonQuery();
            }
            else
            {
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO vocab_items (
                        language_code, surface, lemma, reading, part_of_speech,
                        meaning_short, example_source, example_translation, image_filename,
                        story_profile_id, notes, status, encounter_count, context_meaning,
                        ai_explanation, ai_provider, rst_profile_name, created_at_utc, updated_at_utc
                    )
                    VALUES (
                        $lang, $surface, $lemma, $reading, $pos,
                        '', '', '', '',
                        NULL, '', $status, 1, '',
                        '', '', '', $now, $now
                    );
                    SELECT last_insert_rowid();
                    """;
                ins.Parameters.AddWithValue("$lang", lang);
                ins.Parameters.AddWithValue("$surface", string.IsNullOrWhiteSpace(surface) ? normLemma : surface.Trim());
                ins.Parameters.AddWithValue("$lemma", normLemma);
                ins.Parameters.AddWithValue("$reading", reading?.Trim() ?? string.Empty);
                ins.Parameters.AddWithValue("$pos", partOfSpeech?.Trim() ?? string.Empty);
                ins.Parameters.AddWithValue("$status", (int)status);
                ins.Parameters.AddWithValue("$now", now);
                vocabId = (long)ins.ExecuteScalar()!;
            }
        }

        // Automatically ensure one primary flashcard exists for Learning words (UNIQUE(vocab_id))
        if (status == VocabStatus.Learning)
        {
            using var cardIns = conn.CreateCommand();
            cardIns.Transaction = tx;
            cardIns.CommandText = """
                INSERT OR IGNORE INTO cards (
                    vocab_id, state, due_utc, stability, difficulty,
                    elapsed_days, scheduled_days, reps, lapses, last_review_utc
                )
                VALUES ($vid, 0, $now, 0, 0, 0, 0, 0, 0, NULL);
                """;
            cardIns.Parameters.AddWithValue("$vid", vocabId);
            cardIns.Parameters.AddWithValue("$now", now);
            cardIns.ExecuteNonQuery();
        }

        tx.Commit();
        return GetById(vocabId)!;
    }

    public void SaveAiExplanation(string languageCode, string lemma, string explanation, string providerName)
    {
        string lang = TokenizerRegistry.NormalizeLanguageCode(languageCode, lemma);
        string normLemma = NormalizeLemma(lang, lemma);
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE vocab_items
            SET ai_explanation = $exp,
                ai_provider = $prov,
                updated_at_utc = $now
            WHERE language_code = $lang AND lemma = $lemma;
            """;
        cmd.Parameters.AddWithValue("$exp", explanation?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$prov", providerName?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$lang", lang);
        cmd.Parameters.AddWithValue("$lemma", normLemma);
        cmd.ExecuteNonQuery();
    }

    public VocabItemRecord? FindByLanguageAndLemma(string languageCode, string lemma)
    {
        string lang = TokenizerRegistry.NormalizeLanguageCode(languageCode, lemma);
        string normLemma = NormalizeLemma(lang, lemma);
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM vocab_items WHERE language_code = $lang AND lemma = $lemma LIMIT 1;";
        cmd.Parameters.AddWithValue("$lang", lang);
        cmd.Parameters.AddWithValue("$lemma", normLemma);
        object? idObj = cmd.ExecuteScalar();
        return idObj == null || idObj == DBNull.Value
            ? null
            : GetById(Convert.ToInt64(idObj, CultureInfo.InvariantCulture));
    }

    public Dictionary<string, VocabStatus> GetStatusesForLemmas(string languageCode, IEnumerable<string> lemmas)
    {
        string lang = TokenizerRegistry.NormalizeLanguageCode(languageCode);
        var normalized = lemmas
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => NormalizeLemma(lang, l))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new Dictionary<string, VocabStatus>(StringComparer.OrdinalIgnoreCase);
        if (normalized.Count == 0)
            return result;

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        var paramNames = new List<string>(normalized.Count);
        for (int i = 0; i < normalized.Count; i++)
        {
            string p = $"$l{i}";
            paramNames.Add(p);
            cmd.Parameters.AddWithValue(p, normalized[i]);
        }

        cmd.CommandText = $"SELECT lemma, status FROM vocab_items WHERE language_code = $lang AND lemma IN ({string.Join(",", paramNames)});";
        cmd.Parameters.AddWithValue("$lang", lang);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result[reader.GetString(0)] = (VocabStatus)reader.GetInt32(1);
        }

        return result;
    }

    public int CountAll(string? languageCode = null)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        if (string.IsNullOrWhiteSpace(languageCode))
        {
            cmd.CommandText = "SELECT COUNT(*) FROM vocab_items;";
        }
        else
        {
            cmd.CommandText = "SELECT COUNT(*) FROM vocab_items WHERE language_code = $lang;";
            cmd.Parameters.AddWithValue("$lang", TokenizerRegistry.NormalizeLanguageCode(languageCode));
        }

        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public IReadOnlyList<VocabItemRecord> SearchVocab(
        string? searchQuery = null,
        string? languageCode = null,
        VocabStatus? status = null,
        string? rstProfileName = null,
        int limit = 500)
    {
        var ids = new List<long>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();

        var where = new List<string>();
        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            where.Add("(lemma LIKE $q OR surface LIKE $q OR reading LIKE $q OR meaning_short LIKE $q OR context_meaning LIKE $q OR notes LIKE $q)");
            cmd.Parameters.AddWithValue("$q", "%" + searchQuery.Trim() + "%");
        }
        if (!string.IsNullOrWhiteSpace(languageCode))
        {
            where.Add("language_code = $lang");
            cmd.Parameters.AddWithValue("$lang", TokenizerRegistry.NormalizeLanguageCode(languageCode));
        }
        if (status.HasValue)
        {
            where.Add("status = $status");
            cmd.Parameters.AddWithValue("$status", (int)status.Value);
        }
        if (!string.IsNullOrWhiteSpace(rstProfileName))
        {
            where.Add("rst_profile_name = $prof");
            cmd.Parameters.AddWithValue("$prof", rstProfileName.Trim());
        }

        string whereSql = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : string.Empty;
        cmd.CommandText = $"SELECT id FROM vocab_items {whereSql} ORDER BY updated_at_utc DESC, id DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
                ids.Add(r.GetInt64(0));
        }

        return ids.Select(id => GetById(id)!).Where(v => v != null).ToList();
    }

    public IReadOnlyList<string> GetDistinctProfileNames()
    {
        var names = new List<string>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT rst_profile_name FROM vocab_items WHERE rst_profile_name <> '' ORDER BY rst_profile_name ASC;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            names.Add(r.GetString(0));
        return names;
    }

    public VocabItemRecord? UpdateVocabDetails(long vocabId, string meaningShort, string contextMeaning, string notes, VocabStatus status)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE vocab_items
            SET meaning_short = $meaning,
                context_meaning = $ctx,
                notes = $notes,
                status = $status,
                updated_at_utc = $now
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$meaning", meaningShort?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$ctx", contextMeaning?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$notes", notes?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$status", (int)status);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$id", vocabId);
        cmd.ExecuteNonQuery();
        return GetById(vocabId);
    }

    public bool DeleteVocab(long vocabId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM vocab_items WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", vocabId);
        return cmd.ExecuteNonQuery() > 0;
    }

    public VocabItemRecord? GetById(long id)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, language_code, surface, lemma, reading, part_of_speech,
                   meaning_short, context_meaning, ai_explanation, ai_provider,
                   example_source, example_translation, image_filename,
                   story_profile_id, rst_profile_name, status, encounter_count,
                   notes, created_at_utc, updated_at_utc
            FROM vocab_items
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);

        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return null;

        DateTimeOffset created = DateTimeOffset.Parse(r.GetString(18), CultureInfo.InvariantCulture);
        string updatedRaw = r.GetString(19);
        DateTimeOffset updated = string.IsNullOrWhiteSpace(updatedRaw)
            ? created
            : DateTimeOffset.Parse(updatedRaw, CultureInfo.InvariantCulture);

        var encounters = ReadEncounters(conn, id);
        return new VocabItemRecord(
            Id: r.GetInt64(0),
            LanguageCode: r.GetString(1),
            Surface: r.GetString(2),
            Lemma: r.GetString(3),
            Reading: r.GetString(4),
            PartOfSpeech: r.GetString(5),
            MeaningShort: r.GetString(6),
            ContextMeaning: r.GetString(7),
            AiExplanation: r.GetString(8),
            AiProvider: r.GetString(9),
            ExampleSource: r.GetString(10),
            ExampleTranslation: r.GetString(11),
            ImageFilename: r.GetString(12),
            StoryProfileId: r.IsDBNull(13) ? null : r.GetInt64(13),
            RstProfileName: r.GetString(14),
            Status: (VocabStatus)r.GetInt32(15),
            EncounterCount: r.GetInt32(16),
            Notes: r.GetString(17),
            CreatedAtUtc: created,
            UpdatedAtUtc: updated,
            Encounters: encounters);
    }

    private static IReadOnlyList<VocabEncounterRecord> ReadEncounters(SqliteConnection conn, long vocabId)
    {
        var list = new List<VocabEncounterRecord>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, vocab_id, source_sentence, translated_sentence, image_filename, rst_profile_name, captured_at_utc
            FROM vocab_encounters
            WHERE vocab_id = $vid
            ORDER BY id ASC;
            """;
        cmd.Parameters.AddWithValue("$vid", vocabId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new VocabEncounterRecord(
                Id: r.GetInt64(0),
                VocabId: r.GetInt64(1),
                SourceSentence: r.GetString(2),
                TranslatedSentence: r.GetString(3),
                ImageFilename: r.GetString(4),
                RstProfileName: r.GetString(5),
                CapturedAtUtc: DateTimeOffset.Parse(r.GetString(6), CultureInfo.InvariantCulture)));
        }

        return list;
    }

    private static string NormalizeLemma(string languageCode, string lemma)
    {
        string trimmed = lemma.Trim();
        return languageCode == "en" ? trimmed.ToLowerInvariant() : trimmed;
    }
}
