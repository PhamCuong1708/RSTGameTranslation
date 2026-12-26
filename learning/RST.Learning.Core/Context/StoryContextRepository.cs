using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RSTGameTranslation.Learning.Core.Storage;

namespace RSTGameTranslation.Learning.Core.Context;

/// <summary>
/// SQLite repository for story pronoun/glossary profiles, directed A->B relationships,
/// editable genre presets, speaker assignments, and non-destructive versioned translations.
/// Every profile mutation atomically bumps story_profiles.version for cache invalidation.
/// </summary>
public sealed class StoryContextRepository
{
    public const string DefaultRstProfileName = "default";
    private readonly LearningDbContext _db;

    public StoryContextRepository(LearningDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public StoryProfile GetOrCreateProfileForRstProfile(
        string? rstProfileName,
        string sourceLanguage = "ja",
        string targetLanguage = "vi")
    {
        string key = NormalizeRstProfileName(rstProfileName);
        using var conn = _db.OpenConnection();

        StoryProfile? existing = ReadProfileByRstName(conn, key);
        if (existing != null)
            return existing;

        string now = DateTimeOffset.UtcNow.ToString("O");
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO story_profiles (
                rst_profile_name, title, source_language, target_language,
                synopsis, default_tone, genre_preset, honorific_rules, version, updated_at_utc
            )
            VALUES ($rst, $title, $src, $tgt, '', '', '', '', 1, $now);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$rst", key);
        cmd.Parameters.AddWithValue("$title", key == DefaultRstProfileName ? "Default Story Profile" : key);
        cmd.Parameters.AddWithValue("$src", string.IsNullOrWhiteSpace(sourceLanguage) ? "ja" : sourceLanguage.Trim());
        cmd.Parameters.AddWithValue("$tgt", string.IsNullOrWhiteSpace(targetLanguage) ? "vi" : targetLanguage.Trim());
        cmd.Parameters.AddWithValue("$now", now);

        long id = (long)cmd.ExecuteScalar()!;
        return ReadProfileById(conn, id)!;
    }

    public StoryContextBundle? GetBundleByProfileId(long profileId)
    {
        using var conn = _db.OpenConnection();
        StoryProfile? profile = ReadProfileById(conn, profileId);
        if (profile == null)
            return null;

        return new StoryContextBundle(
            profile,
            ReadCharacters(conn, profileId),
            ReadRelationships(conn, profileId),
            ReadGlossaryTerms(conn, profileId));
    }

    public StoryContextBundle GetOrCreateBundleForRstProfile(
        string? rstProfileName,
        string sourceLanguage = "ja",
        string targetLanguage = "vi")
    {
        StoryProfile profile = GetOrCreateProfileForRstProfile(rstProfileName, sourceLanguage, targetLanguage);
        return GetBundleByProfileId(profile.Id)!;
    }

    public StoryProfile UpdateProfile(
        long profileId,
        string title,
        string synopsis,
        string defaultTone,
        string genrePreset,
        string honorificRules)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        string now = DateTimeOffset.UtcNow.ToString("O");

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE story_profiles
            SET title = $title,
                synopsis = $synopsis,
                default_tone = $tone,
                genre_preset = $preset,
                honorific_rules = $honorifics,
                version = version + 1,
                updated_at_utc = $now
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$title", title?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$synopsis", synopsis?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$tone", defaultTone?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$preset", genrePreset?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$honorifics", honorificRules?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Parameters.AddWithValue("$id", profileId);
        cmd.ExecuteNonQuery();

        tx.Commit();
        return ReadProfileById(conn, profileId)
            ?? throw new InvalidOperationException($"Story profile {profileId} not found.");
    }

    public StoryProfile ApplyGenrePreset(long profileId, string presetId)
    {
        GenrePresetDefinition preset = GenrePresets.TryGet(presetId)
            ?? throw new ArgumentException($"Unknown genre preset: {presetId}", nameof(presetId));

        using var conn = _db.OpenConnection();
        StoryProfile current = ReadProfileById(conn, profileId)
            ?? throw new InvalidOperationException($"Story profile {profileId} not found.");

        return UpdateProfile(
            profileId,
            title: current.Title,
            synopsis: current.Synopsis,
            defaultTone: preset.DefaultTone,
            genrePreset: preset.Id,
            honorificRules: preset.HonorificRules);
    }

    public CharacterProfile UpsertCharacter(
        long profileId,
        long? characterId,
        string originalName,
        string canonicalName,
        IEnumerable<string>? aliases,
        string gender,
        string ageGroup,
        string defaultSelfPronoun,
        string speechStyle,
        string notes)
    {
        if (string.IsNullOrWhiteSpace(canonicalName))
            throw new ArgumentException("Canonical name is required.", nameof(canonicalName));

        string aliasesJson = JsonSerializer.Serialize(
            (aliases ?? Array.Empty<string>())
                .Select(a => a.Trim())
                .Where(a => a.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray());

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        long id;

        if (characterId.HasValue && characterId.Value > 0)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE characters
                SET original_name = $orig,
                    canonical_name = $canon,
                    aliases_json = $aliases,
                    gender = $gender,
                    age_group = $age,
                    default_self_pronoun = $self,
                    speech_style = $style,
                    notes = $notes
                WHERE id = $id AND profile_id = $profileId;
                """;
            cmd.Parameters.AddWithValue("$orig", originalName?.Trim() ?? string.Empty);
            cmd.Parameters.AddWithValue("$canon", canonicalName.Trim());
            cmd.Parameters.AddWithValue("$aliases", aliasesJson);
            cmd.Parameters.AddWithValue("$gender", gender?.Trim() ?? string.Empty);
            cmd.Parameters.AddWithValue("$age", ageGroup?.Trim() ?? string.Empty);
            cmd.Parameters.AddWithValue("$self", defaultSelfPronoun?.Trim() ?? string.Empty);
            cmd.Parameters.AddWithValue("$style", speechStyle?.Trim() ?? string.Empty);
            cmd.Parameters.AddWithValue("$notes", notes?.Trim() ?? string.Empty);
            cmd.Parameters.AddWithValue("$id", characterId.Value);
            cmd.Parameters.AddWithValue("$profileId", profileId);
            cmd.ExecuteNonQuery();
            id = characterId.Value;
        }
        else
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO characters (
                    profile_id, original_name, canonical_name, aliases_json,
                    gender, age_group, default_self_pronoun, speech_style, notes
                )
                VALUES ($profileId, $orig, $canon, $aliases, $gender, $age, $self, $style, $notes);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$profileId", profileId);
            cmd.Parameters.AddWithValue("$orig", originalName?.Trim() ?? string.Empty);
            cmd.Parameters.AddWithValue("$canon", canonicalName.Trim());
            cmd.Parameters.AddWithValue("$aliases", aliasesJson);
            cmd.Parameters.AddWithValue("$gender", gender?.Trim() ?? string.Empty);
            cmd.Parameters.AddWithValue("$age", ageGroup?.Trim() ?? string.Empty);
            cmd.Parameters.AddWithValue("$self", defaultSelfPronoun?.Trim() ?? string.Empty);
            cmd.Parameters.AddWithValue("$style", speechStyle?.Trim() ?? string.Empty);
            cmd.Parameters.AddWithValue("$notes", notes?.Trim() ?? string.Empty);
            id = (long)cmd.ExecuteScalar()!;
        }

        BumpProfileVersionUnsafe(conn, tx, profileId);
        tx.Commit();

        return ReadCharacters(conn, profileId).First(c => c.Id == id);
    }

    public bool DeleteCharacter(long profileId, long characterId)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM characters WHERE id = $id AND profile_id = $profileId;";
        cmd.Parameters.AddWithValue("$id", characterId);
        cmd.Parameters.AddWithValue("$profileId", profileId);
        int affected = cmd.ExecuteNonQuery();
        if (affected > 0)
        {
            BumpProfileVersionUnsafe(conn, tx, profileId);
        }

        tx.Commit();
        return affected > 0;
    }

    public CharacterRelationship UpsertRelationship(
        long profileId,
        long speakerId,
        long listenerId,
        string selfPronoun,
        string addressPronoun,
        string toneNote = "")
    {
        if (speakerId == listenerId)
            throw new ArgumentException("Speaker and listener must be different characters.");
        if (string.IsNullOrWhiteSpace(selfPronoun) && string.IsNullOrWhiteSpace(addressPronoun))
            throw new ArgumentException("At least one pronoun (self or address) must be specified.");

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO relationships (profile_id, speaker_id, listener_id, self_pronoun, address_pronoun, tone_note)
            VALUES ($profileId, $speakerId, $listenerId, $self, $address, $tone)
            ON CONFLICT(profile_id, speaker_id, listener_id) DO UPDATE SET
                self_pronoun = excluded.self_pronoun,
                address_pronoun = excluded.address_pronoun,
                tone_note = excluded.tone_note;
            """;
        cmd.Parameters.AddWithValue("$profileId", profileId);
        cmd.Parameters.AddWithValue("$speakerId", speakerId);
        cmd.Parameters.AddWithValue("$listenerId", listenerId);
        cmd.Parameters.AddWithValue("$self", selfPronoun?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$address", addressPronoun?.Trim() ?? string.Empty);
        cmd.Parameters.AddWithValue("$tone", toneNote?.Trim() ?? string.Empty);
        cmd.ExecuteNonQuery();

        BumpProfileVersionUnsafe(conn, tx, profileId);
        tx.Commit();

        return ReadRelationships(conn, profileId)
            .First(r => r.SpeakerId == speakerId && r.ListenerId == listenerId);
    }

    public bool DeleteRelationship(long profileId, long relationshipId)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM relationships WHERE id = $id AND profile_id = $profileId;";
        cmd.Parameters.AddWithValue("$id", relationshipId);
        cmd.Parameters.AddWithValue("$profileId", profileId);
        int affected = cmd.ExecuteNonQuery();
        if (affected > 0)
        {
            BumpProfileVersionUnsafe(conn, tx, profileId);
        }

        tx.Commit();
        return affected > 0;
    }

    public GlossaryTerm UpsertGlossaryTerm(
        long profileId,
        string sourceTerm,
        string targetTerm,
        string category = "Name",
        bool caseSensitive = false,
        string notes = "")
    {
        if (string.IsNullOrWhiteSpace(sourceTerm))
            throw new ArgumentException("Source term is required.", nameof(sourceTerm));
        if (string.IsNullOrWhiteSpace(targetTerm))
            throw new ArgumentException("Target term is required.", nameof(targetTerm));

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO glossary_terms (profile_id, source_term, target_term, category, case_sensitive, notes)
            VALUES ($profileId, $src, $tgt, $cat, $cs, $notes)
            ON CONFLICT(profile_id, source_term) DO UPDATE SET
                target_term = excluded.target_term,
                category = excluded.category,
                case_sensitive = excluded.case_sensitive,
                notes = excluded.notes;
            """;
        cmd.Parameters.AddWithValue("$profileId", profileId);
        cmd.Parameters.AddWithValue("$src", sourceTerm.Trim());
        cmd.Parameters.AddWithValue("$tgt", targetTerm.Trim());
        cmd.Parameters.AddWithValue("$cat", string.IsNullOrWhiteSpace(category) ? "Name" : category.Trim());
        cmd.Parameters.AddWithValue("$cs", caseSensitive ? 1 : 0);
        cmd.Parameters.AddWithValue("$notes", notes?.Trim() ?? string.Empty);
        cmd.ExecuteNonQuery();

        BumpProfileVersionUnsafe(conn, tx, profileId);
        tx.Commit();

        return ReadGlossaryTerms(conn, profileId)
            .First(g => string.Equals(g.SourceTerm, sourceTerm.Trim(), StringComparison.Ordinal));
    }

    public bool DeleteGlossaryTerm(long profileId, long glossaryTermId)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM glossary_terms WHERE id = $id AND profile_id = $profileId;";
        cmd.Parameters.AddWithValue("$id", glossaryTermId);
        cmd.Parameters.AddWithValue("$profileId", profileId);
        int affected = cmd.ExecuteNonQuery();
        if (affected > 0)
        {
            BumpProfileVersionUnsafe(conn, tx, profileId);
        }

        tx.Commit();
        return affected > 0;
    }

    /// <summary>
    /// Records a dialogue block and appends a new non-destructive translation version.
    /// Existing versions are never overwritten so the user can always inspect prior translations.
    /// </summary>
    public DialogueBlockRecord RecordDialogueTranslation(
        string sessionId,
        long profileId,
        string blockKey,
        string sourceText,
        string translatedText,
        int profileVersion,
        string translationService,
        string translationModel,
        long? speakerCharacterId = null,
        long? listenerCharacterId = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            throw new ArgumentException("Session ID is required.", nameof(sessionId));
        if (string.IsNullOrWhiteSpace(blockKey))
            throw new ArgumentException("Block key is required.", nameof(blockKey));

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        string now = DateTimeOffset.UtcNow.ToString("O");

        long blockId;
        using (var find = conn.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = "SELECT id FROM dialogue_blocks WHERE session_id = $sid AND block_key = $key;";
            find.Parameters.AddWithValue("$sid", sessionId);
            find.Parameters.AddWithValue("$key", blockKey);
            object? found = find.ExecuteScalar();
            if (found != null && found != DBNull.Value)
            {
                blockId = Convert.ToInt64(found, CultureInfo.InvariantCulture);
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE dialogue_blocks
                    SET source_text = $src,
                        updated_at_utc = $now
                    WHERE id = $id;
                    """;
                upd.Parameters.AddWithValue("$src", sourceText ?? string.Empty);
                upd.Parameters.AddWithValue("$now", now);
                upd.Parameters.AddWithValue("$id", blockId);
                upd.ExecuteNonQuery();
            }
            else
            {
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO dialogue_blocks (
                        session_id, profile_id, block_key, source_text,
                        speaker_character_id, listener_character_id, created_at_utc, updated_at_utc
                    )
                    VALUES ($sid, $pid, $key, $src, $spk, $lst, $now, $now);
                    SELECT last_insert_rowid();
                    """;
                ins.Parameters.AddWithValue("$sid", sessionId);
                ins.Parameters.AddWithValue("$pid", profileId);
                ins.Parameters.AddWithValue("$key", blockKey);
                ins.Parameters.AddWithValue("$src", sourceText ?? string.Empty);
                ins.Parameters.AddWithValue("$spk", speakerCharacterId.HasValue ? speakerCharacterId.Value : DBNull.Value);
                ins.Parameters.AddWithValue("$lst", listenerCharacterId.HasValue ? listenerCharacterId.Value : DBNull.Value);
                ins.Parameters.AddWithValue("$now", now);
                blockId = (long)ins.ExecuteScalar()!;
            }
        }

        int nextVersion;
        using (var maxVer = conn.CreateCommand())
        {
            maxVer.Transaction = tx;
            maxVer.CommandText = "SELECT COALESCE(MAX(version_number), 0) + 1 FROM translation_versions WHERE dialogue_block_id = $bid;";
            maxVer.Parameters.AddWithValue("$bid", blockId);
            nextVersion = Convert.ToInt32(maxVer.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        using (var insVer = conn.CreateCommand())
        {
            insVer.Transaction = tx;
            insVer.CommandText = """
                INSERT INTO translation_versions (
                    dialogue_block_id, version_number, translated_text, profile_version,
                    translation_service, translation_model, created_at_utc
                )
                VALUES ($bid, $ver, $text, $pver, $svc, $model, $now);
                """;
            insVer.Parameters.AddWithValue("$bid", blockId);
            insVer.Parameters.AddWithValue("$ver", nextVersion);
            insVer.Parameters.AddWithValue("$text", translatedText ?? string.Empty);
            insVer.Parameters.AddWithValue("$pver", profileVersion);
            insVer.Parameters.AddWithValue("$svc", translationService ?? string.Empty);
            insVer.Parameters.AddWithValue("$model", translationModel ?? string.Empty);
            insVer.Parameters.AddWithValue("$now", now);
            insVer.ExecuteNonQuery();
        }

        tx.Commit();
        return GetDialogueBlockById(blockId)!;
    }

    /// <summary>
    /// Assigns a speaker (and optional listener) to a dialogue block.
    /// Passing null for speakerCharacterId marks the block as "Unknown / Narration".
    /// </summary>
    public void AssignSpeaker(long dialogueBlockId, long? speakerCharacterId, long? listenerCharacterId = null)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE dialogue_blocks
            SET speaker_character_id = $spk,
                listener_character_id = $lst,
                updated_at_utc = $now
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$spk", speakerCharacterId.HasValue ? speakerCharacterId.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$lst", listenerCharacterId.HasValue ? listenerCharacterId.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$id", dialogueBlockId);
        cmd.ExecuteNonQuery();
    }

    public DialogueBlockRecord? GetDialogueBlockById(long dialogueBlockId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, session_id, profile_id, block_key, source_text,
                   speaker_character_id, listener_character_id, created_at_utc, updated_at_utc
            FROM dialogue_blocks
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", dialogueBlockId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;

        var block = ReadDialogueBlockHeader(reader);
        return block with { Versions = ReadVersionsForBlock(conn, block.Id) };
    }

    public IReadOnlyList<DialogueBlockRecord> GetSessionDialogueBlocks(string sessionId, long profileId)
    {
        using var conn = _db.OpenConnection();
        var headers = new List<DialogueBlockRecord>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT id, session_id, profile_id, block_key, source_text,
                       speaker_character_id, listener_character_id, created_at_utc, updated_at_utc
                FROM dialogue_blocks
                WHERE session_id = $sid AND profile_id = $pid
                ORDER BY id ASC;
                """;
            cmd.Parameters.AddWithValue("$sid", sessionId);
            cmd.Parameters.AddWithValue("$pid", profileId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                headers.Add(ReadDialogueBlockHeader(reader));
            }
        }

        return headers
            .Select(h => h with { Versions = ReadVersionsForBlock(conn, h.Id) })
            .ToList();
    }

    public IReadOnlyList<DialoguePairContext> GetRecentDialoguePairs(string sessionId, long profileId, int maxCount = 6)
    {
        if (maxCount <= 0)
            return Array.Empty<DialoguePairContext>();

        StoryContextBundle? bundle = GetBundleByProfileId(profileId);
        var charMap = bundle?.Characters.ToDictionary(c => c.Id, c => c.CanonicalName)
            ?? new Dictionary<long, string>();

        var blocks = GetSessionDialogueBlocks(sessionId, profileId);
        return blocks
            .Where(b => !string.IsNullOrWhiteSpace(b.SourceText) && !string.IsNullOrWhiteSpace(b.LatestTranslation))
            .TakeLast(maxCount)
            .Select(b => new DialoguePairContext(
                SpeakerLabel: b.SpeakerCharacterId.HasValue && charMap.TryGetValue(b.SpeakerCharacterId.Value, out string? name)
                    ? name
                    : "Unknown/Narration",
                SourceText: b.SourceText,
                TranslatedText: b.LatestTranslation))
            .ToList();
    }

    private static string NormalizeRstProfileName(string? rstProfileName) =>
        string.IsNullOrWhiteSpace(rstProfileName) ? DefaultRstProfileName : rstProfileName.Trim();

    private static void BumpProfileVersionUnsafe(SqliteConnection conn, SqliteTransaction tx, long profileId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE story_profiles
            SET version = version + 1,
                updated_at_utc = $now
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$id", profileId);
        cmd.ExecuteNonQuery();
    }

    private static StoryProfile? ReadProfileByRstName(SqliteConnection conn, string rstProfileName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, rst_profile_name, title, source_language, target_language,
                   synopsis, default_tone, genre_preset, honorific_rules, version, updated_at_utc
            FROM story_profiles
            WHERE rst_profile_name = $rst;
            """;
        cmd.Parameters.AddWithValue("$rst", rstProfileName);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapProfile(reader) : null;
    }

    private static StoryProfile? ReadProfileById(SqliteConnection conn, long id)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, rst_profile_name, title, source_language, target_language,
                   synopsis, default_tone, genre_preset, honorific_rules, version, updated_at_utc
            FROM story_profiles
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapProfile(reader) : null;
    }

    private static StoryProfile MapProfile(SqliteDataReader r) => new(
        Id: r.GetInt64(0),
        RstProfileName: r.GetString(1),
        Title: r.GetString(2),
        SourceLanguage: r.GetString(3),
        TargetLanguage: r.GetString(4),
        Synopsis: r.GetString(5),
        DefaultTone: r.GetString(6),
        GenrePreset: r.GetString(7),
        HonorificRules: r.GetString(8),
        Version: r.GetInt32(9),
        UpdatedAtUtc: DateTimeOffset.Parse(r.GetString(10), CultureInfo.InvariantCulture));

    private static IReadOnlyList<CharacterProfile> ReadCharacters(SqliteConnection conn, long profileId)
    {
        var list = new List<CharacterProfile>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, profile_id, original_name, canonical_name, aliases_json,
                   gender, age_group, default_self_pronoun, speech_style, notes
            FROM characters
            WHERE profile_id = $pid
            ORDER BY id ASC;
            """;
        cmd.Parameters.AddWithValue("$pid", profileId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string[] aliases = Array.Empty<string>();
            try
            {
                aliases = JsonSerializer.Deserialize<string[]>(r.GetString(4)) ?? Array.Empty<string>();
            }
            catch { }

            list.Add(new CharacterProfile(
                Id: r.GetInt64(0),
                ProfileId: r.GetInt64(1),
                OriginalName: r.GetString(2),
                CanonicalName: r.GetString(3),
                Aliases: aliases,
                Gender: r.GetString(5),
                AgeGroup: r.GetString(6),
                DefaultSelfPronoun: r.GetString(7),
                SpeechStyle: r.GetString(8),
                Notes: r.GetString(9)));
        }

        return list;
    }

    private static IReadOnlyList<CharacterRelationship> ReadRelationships(SqliteConnection conn, long profileId)
    {
        var list = new List<CharacterRelationship>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, profile_id, speaker_id, listener_id, self_pronoun, address_pronoun, tone_note
            FROM relationships
            WHERE profile_id = $pid
            ORDER BY id ASC;
            """;
        cmd.Parameters.AddWithValue("$pid", profileId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new CharacterRelationship(
                Id: r.GetInt64(0),
                ProfileId: r.GetInt64(1),
                SpeakerId: r.GetInt64(2),
                ListenerId: r.GetInt64(3),
                SelfPronoun: r.GetString(4),
                AddressPronoun: r.GetString(5),
                ToneNote: r.GetString(6)));
        }

        return list;
    }

    private static IReadOnlyList<GlossaryTerm> ReadGlossaryTerms(SqliteConnection conn, long profileId)
    {
        var list = new List<GlossaryTerm>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, profile_id, source_term, target_term, category, case_sensitive, notes
            FROM glossary_terms
            WHERE profile_id = $pid
            ORDER BY id ASC;
            """;
        cmd.Parameters.AddWithValue("$pid", profileId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new GlossaryTerm(
                Id: r.GetInt64(0),
                ProfileId: r.GetInt64(1),
                SourceTerm: r.GetString(2),
                TargetTerm: r.GetString(3),
                Category: r.GetString(4),
                CaseSensitive: r.GetInt32(5) != 0,
                Notes: r.GetString(6)));
        }

        return list;
    }

    private static DialogueBlockRecord ReadDialogueBlockHeader(SqliteDataReader r) => new(
        Id: r.GetInt64(0),
        SessionId: r.GetString(1),
        ProfileId: r.GetInt64(2),
        BlockKey: r.GetString(3),
        SourceText: r.GetString(4),
        SpeakerCharacterId: r.IsDBNull(5) ? null : r.GetInt64(5),
        ListenerCharacterId: r.IsDBNull(6) ? null : r.GetInt64(6),
        CreatedAtUtc: DateTimeOffset.Parse(r.GetString(7), CultureInfo.InvariantCulture),
        UpdatedAtUtc: DateTimeOffset.Parse(r.GetString(8), CultureInfo.InvariantCulture),
        Versions: Array.Empty<TranslationVersionRecord>());

    private static IReadOnlyList<TranslationVersionRecord> ReadVersionsForBlock(SqliteConnection conn, long blockId)
    {
        var versions = new List<TranslationVersionRecord>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, dialogue_block_id, version_number, translated_text, profile_version,
                   translation_service, translation_model, created_at_utc
            FROM translation_versions
            WHERE dialogue_block_id = $bid
            ORDER BY version_number ASC;
            """;
        cmd.Parameters.AddWithValue("$bid", blockId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            versions.Add(new TranslationVersionRecord(
                Id: r.GetInt64(0),
                DialogueBlockId: r.GetInt64(1),
                VersionNumber: r.GetInt32(2),
                TranslatedText: r.GetString(3),
                ProfileVersion: r.GetInt32(4),
                TranslationService: r.GetString(5),
                TranslationModel: r.GetString(6),
                CreatedAtUtc: DateTimeOffset.Parse(r.GetString(7), CultureInfo.InvariantCulture)));
        }

        return versions;
    }
}
