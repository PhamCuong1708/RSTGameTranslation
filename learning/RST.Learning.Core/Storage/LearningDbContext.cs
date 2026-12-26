using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace RSTGameTranslation.Learning.Core.Storage;

/// <summary>
/// Manages local SQLite connections and idempotent schema initialization/migrations
/// for vocabulary items, FSRS-5 flashcards, story pronoun/glossary profiles,
/// versioned dialogue translations, and daily AI usage tracking.
/// </summary>
public sealed class LearningDbContext
{
    public const int CurrentSchemaVersion = 4;
    private readonly string _connectionString;

    public string DatabasePath { get; }

    public LearningDbContext(string databasePath)
    {
        DatabasePath = databasePath ?? throw new ArgumentNullException(nameof(databasePath));
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        };
        _connectionString = builder.ToString();
    }

    public SqliteConnection OpenConnection()
    {
        string? dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var conn = new SqliteConnection(_connectionString);
        conn.Open();

        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();

        return conn;
    }

    public void InitializeSchema()
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version INTEGER PRIMARY KEY,
                applied_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS story_profiles (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                rst_profile_name TEXT NOT NULL UNIQUE,
                title TEXT NOT NULL,
                source_language TEXT NOT NULL DEFAULT 'ja',
                target_language TEXT NOT NULL DEFAULT 'vi',
                synopsis TEXT NOT NULL DEFAULT '',
                default_tone TEXT NOT NULL DEFAULT '',
                genre_preset TEXT NOT NULL DEFAULT '',
                honorific_rules TEXT NOT NULL DEFAULT '',
                version INTEGER NOT NULL DEFAULT 1,
                updated_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS characters (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                profile_id INTEGER NOT NULL,
                original_name TEXT NOT NULL DEFAULT '',
                canonical_name TEXT NOT NULL,
                aliases_json TEXT NOT NULL DEFAULT '[]',
                gender TEXT NOT NULL DEFAULT '',
                age_group TEXT NOT NULL DEFAULT '',
                default_self_pronoun TEXT NOT NULL DEFAULT '',
                speech_style TEXT NOT NULL DEFAULT '',
                notes TEXT NOT NULL DEFAULT '',
                FOREIGN KEY (profile_id) REFERENCES story_profiles(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS relationships (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                profile_id INTEGER NOT NULL,
                speaker_id INTEGER NOT NULL,
                listener_id INTEGER NOT NULL,
                self_pronoun TEXT NOT NULL,
                address_pronoun TEXT NOT NULL,
                tone_note TEXT NOT NULL DEFAULT '',
                UNIQUE (profile_id, speaker_id, listener_id),
                FOREIGN KEY (profile_id) REFERENCES story_profiles(id) ON DELETE CASCADE,
                FOREIGN KEY (speaker_id) REFERENCES characters(id) ON DELETE CASCADE,
                FOREIGN KEY (listener_id) REFERENCES characters(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS glossary_terms (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                profile_id INTEGER NOT NULL,
                source_term TEXT NOT NULL,
                target_term TEXT NOT NULL,
                category TEXT NOT NULL DEFAULT 'Name',
                case_sensitive INTEGER NOT NULL DEFAULT 0,
                notes TEXT NOT NULL DEFAULT '',
                UNIQUE (profile_id, source_term),
                FOREIGN KEY (profile_id) REFERENCES story_profiles(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS dialogue_blocks (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                session_id TEXT NOT NULL,
                profile_id INTEGER NOT NULL,
                block_key TEXT NOT NULL,
                source_text TEXT NOT NULL,
                speaker_character_id INTEGER NULL,
                listener_character_id INTEGER NULL,
                created_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL,
                UNIQUE (session_id, block_key),
                FOREIGN KEY (profile_id) REFERENCES story_profiles(id) ON DELETE CASCADE,
                FOREIGN KEY (speaker_character_id) REFERENCES characters(id) ON DELETE SET NULL,
                FOREIGN KEY (listener_character_id) REFERENCES characters(id) ON DELETE SET NULL
            );

            CREATE INDEX IF NOT EXISTS idx_dialogue_blocks_session ON dialogue_blocks(session_id, id);

            CREATE TABLE IF NOT EXISTS translation_versions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                dialogue_block_id INTEGER NOT NULL,
                version_number INTEGER NOT NULL,
                translated_text TEXT NOT NULL,
                profile_version INTEGER NOT NULL,
                translation_service TEXT NOT NULL DEFAULT '',
                translation_model TEXT NOT NULL DEFAULT '',
                created_at_utc TEXT NOT NULL,
                UNIQUE (dialogue_block_id, version_number),
                FOREIGN KEY (dialogue_block_id) REFERENCES dialogue_blocks(id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS idx_translation_versions_block ON translation_versions(dialogue_block_id, version_number);

            CREATE TABLE IF NOT EXISTS vocab_items (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                language_code TEXT NOT NULL,
                surface TEXT NOT NULL,
                lemma TEXT NOT NULL,
                reading TEXT NOT NULL DEFAULT '',
                part_of_speech TEXT NOT NULL DEFAULT '',
                meaning_short TEXT NOT NULL DEFAULT '',
                example_source TEXT NOT NULL DEFAULT '',
                example_translation TEXT NOT NULL DEFAULT '',
                image_filename TEXT NOT NULL DEFAULT '',
                story_profile_id INTEGER NULL,
                notes TEXT NOT NULL DEFAULT '',
                status INTEGER NOT NULL DEFAULT 1,
                encounter_count INTEGER NOT NULL DEFAULT 1,
                context_meaning TEXT NOT NULL DEFAULT '',
                ai_explanation TEXT NOT NULL DEFAULT '',
                ai_provider TEXT NOT NULL DEFAULT '',
                rst_profile_name TEXT NOT NULL DEFAULT '',
                created_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL DEFAULT '',
                FOREIGN KEY (story_profile_id) REFERENCES story_profiles(id) ON DELETE SET NULL
            );

            CREATE UNIQUE INDEX IF NOT EXISTS idx_vocab_unique_lang_lemma ON vocab_items(language_code, lemma);

            CREATE TABLE IF NOT EXISTS vocab_encounters (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                vocab_id INTEGER NOT NULL,
                source_sentence TEXT NOT NULL,
                translated_sentence TEXT NOT NULL DEFAULT '',
                image_filename TEXT NOT NULL DEFAULT '',
                rst_profile_name TEXT NOT NULL DEFAULT '',
                captured_at_utc TEXT NOT NULL,
                FOREIGN KEY (vocab_id) REFERENCES vocab_items(id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS idx_vocab_encounters_vocab ON vocab_encounters(vocab_id, id);

            CREATE TABLE IF NOT EXISTS cards (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                vocab_id INTEGER NOT NULL UNIQUE,
                state INTEGER NOT NULL DEFAULT 0,
                due_utc TEXT NOT NULL,
                stability REAL NOT NULL DEFAULT 0,
                difficulty REAL NOT NULL DEFAULT 0,
                elapsed_days INTEGER NOT NULL DEFAULT 0,
                scheduled_days INTEGER NOT NULL DEFAULT 0,
                reps INTEGER NOT NULL DEFAULT 0,
                lapses INTEGER NOT NULL DEFAULT 0,
                last_review_utc TEXT NULL,
                FOREIGN KEY (vocab_id) REFERENCES vocab_items(id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS idx_cards_due ON cards(due_utc);

            CREATE TABLE IF NOT EXISTS review_logs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                card_id INTEGER NOT NULL,
                rating INTEGER NOT NULL,
                reviewed_at_utc TEXT NOT NULL,
                elapsed_days INTEGER NOT NULL,
                scheduled_days INTEGER NOT NULL,
                state_before INTEGER NOT NULL DEFAULT 0,
                stability_before REAL NOT NULL DEFAULT 0,
                difficulty_before REAL NOT NULL DEFAULT 0,
                stability_after REAL NOT NULL DEFAULT 0,
                difficulty_after REAL NOT NULL DEFAULT 0,
                FOREIGN KEY (card_id) REFERENCES cards(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS ai_usage_daily (
                usage_date_utc TEXT NOT NULL,
                provider_id TEXT NOT NULL,
                request_count INTEGER NOT NULL DEFAULT 0,
                input_tokens INTEGER NOT NULL DEFAULT 0,
                output_tokens INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (usage_date_utc, provider_id)
            );
            """;
        cmd.ExecuteNonQuery();

        // Safe additive column migrations for v1/v2 databases upgraded to v3
        EnsureColumnExists(conn, tx, "story_profiles", "genre_preset", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, tx, "story_profiles", "honorific_rules", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, tx, "characters", "original_name", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, tx, "characters", "age_group", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, tx, "vocab_items", "status", "INTEGER NOT NULL DEFAULT 1");
        EnsureColumnExists(conn, tx, "vocab_items", "encounter_count", "INTEGER NOT NULL DEFAULT 1");
        EnsureColumnExists(conn, tx, "vocab_items", "context_meaning", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, tx, "vocab_items", "ai_explanation", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, tx, "vocab_items", "ai_provider", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, tx, "vocab_items", "rst_profile_name", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, tx, "vocab_items", "updated_at_utc", "TEXT NOT NULL DEFAULT ''");
        EnsureColumnExists(conn, tx, "review_logs", "state_before", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, tx, "review_logs", "stability_before", "REAL NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, tx, "review_logs", "difficulty_before", "REAL NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, tx, "review_logs", "stability_after", "REAL NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, tx, "review_logs", "difficulty_after", "REAL NOT NULL DEFAULT 0");

        using var mark = conn.CreateCommand();
        mark.Transaction = tx;
        mark.CommandText = """
            INSERT OR IGNORE INTO schema_migrations (version, applied_at_utc)
            VALUES ($version, $appliedAt);
            """;
        mark.Parameters.AddWithValue("$version", CurrentSchemaVersion);
        mark.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));
        mark.ExecuteNonQuery();

        tx.Commit();
    }

    private static void EnsureColumnExists(
        SqliteConnection conn,
        SqliteTransaction tx,
        string tableName,
        string columnName,
        string columnDefinition)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var pragma = conn.CreateCommand())
        {
            pragma.Transaction = tx;
            pragma.CommandText = $"PRAGMA table_info({tableName});";
            using var reader = pragma.ExecuteReader();
            while (reader.Read())
            {
                existing.Add(reader.GetString(1));
            }
        }

        if (!existing.Contains(columnName))
        {
            using var alter = conn.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition};";
            alter.ExecuteNonQuery();
        }
    }
}
