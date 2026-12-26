using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace RSTGameTranslation.Learning.Core.Dictionary;

/// <summary>
/// Strictly offline SQLite dictionary lookup service for Japanese (JMdict + KANJIDIC2)
/// and English (FreeDict EN-VI + Open English WordNet). Makes zero network calls.
/// </summary>
public sealed class OfflineDictionaryService
{
    private readonly string _dictsDirectory;

    public OfflineDictionaryService(string dictsDirectory)
    {
        _dictsDirectory = dictsDirectory ?? throw new ArgumentNullException(nameof(dictsDirectory));
    }

    public string JapaneseDbPath => Path.Combine(_dictsDirectory, DictionaryCatalog.JapaneseDbFileName);
    public string EnglishDbPath => Path.Combine(_dictsDirectory, DictionaryCatalog.EnglishDbFileName);

    public IReadOnlyList<DictionaryPackStatus> GetInstalledPackStatuses()
    {
        var statuses = new List<DictionaryPackStatus>();
        foreach (var pack in DictionaryCatalog.AllPacks)
        {
            int count = pack.Id switch
            {
                DictionaryCatalog.JmDictId => CountTableRows(JapaneseDbPath, "jmdict_entries"),
                DictionaryCatalog.KanjiDic2Id => CountTableRows(JapaneseDbPath, "kanjidic_entries"),
                DictionaryCatalog.OpenEnglishWordNetId => CountTableRows(EnglishDbPath, "wordnet_entries"),
                DictionaryCatalog.FreeDictEnViId => CountTableRows(EnglishDbPath, "envi_entries"),
                _ => 0
            };
            statuses.Add(new DictionaryPackStatus(pack, IsInstalled: count > 0, EntryCount: count));
        }

        return statuses;
    }

    public DictionaryLookupResult Lookup(string languageCode, string lemma, string? surface = null)
    {
        string normalizedLang = languageCode.Trim().ToLowerInvariant();
        if (normalizedLang.StartsWith("ja", StringComparison.Ordinal))
            return LookupJapanese(lemma, surface);

        return LookupEnglish(lemma, surface);
    }

    private DictionaryLookupResult LookupJapanese(string lemma, string? surface)
    {
        if (!File.Exists(JapaneseDbPath))
        {
            return new DictionaryLookupResult(lemma, "ja", IsDictionaryInstalled: false, Array.Empty<DictionaryEntry>(), Array.Empty<KanjiEntry>());
        }

        var entries = new List<DictionaryEntry>();
        var kanji = new List<KanjiEntry>();

        using var conn = OpenReadOnlyConnection(JapaneseDbPath);
        string primaryQuery = (lemma ?? string.Empty).Trim();
        string fallbackQuery = (surface ?? string.Empty).Trim();

        if (TableExists(conn, "jmdict_entries") && !string.IsNullOrEmpty(primaryQuery))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT headword, reading, pos, gloss_en
                FROM jmdict_entries
                WHERE headword = $q1 OR reading = $q1 OR headword = $q2 OR reading = $q2
                ORDER BY is_common DESC, CASE WHEN headword = $q1 THEN 0 ELSE 1 END, id ASC
                LIMIT 8;
                """;
            cmd.Parameters.AddWithValue("$q1", primaryQuery);
            cmd.Parameters.AddWithValue("$q2", string.IsNullOrEmpty(fallbackQuery) ? primaryQuery : fallbackQuery);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                entries.Add(new DictionaryEntry(
                    SourcePack: "JMdict",
                    Headword: r.GetString(0),
                    Reading: r.GetString(1),
                    PartOfSpeech: r.GetString(2),
                    MeaningPrimary: r.GetString(3),
                    MeaningSecondary: string.Empty,
                    IsVietnamese: false));
            }
        }

        // Kanji breakdown for every unique kanji character in lemma/surface
        string combined = primaryQuery + fallbackQuery;
        var uniqueKanji = combined
            .Where(c => c >= '\u4E00' && c <= '\u9FFF')
            .Distinct()
            .Take(8)
            .ToList();

        if (uniqueKanji.Count > 0 && TableExists(conn, "kanjidic_entries"))
        {
            foreach (char ch in uniqueKanji)
            {
                using var kcmd = conn.CreateCommand();
                kcmd.CommandText = """
                    SELECT literal, onyomi, kunyomi, meanings_en, jlpt, grade, stroke_count
                    FROM kanjidic_entries
                    WHERE literal = $lit
                    LIMIT 1;
                    """;
                kcmd.Parameters.AddWithValue("$lit", ch.ToString());
                using var kr = kcmd.ExecuteReader();
                if (kr.Read())
                {
                    kanji.Add(new KanjiEntry(
                        Literal: kr.GetString(0),
                        Onyomi: kr.GetString(1),
                        Kunyomi: kr.GetString(2),
                        MeaningsEn: kr.GetString(3),
                        JlptLevel: kr.IsDBNull(4) ? null : kr.GetInt32(4),
                        Grade: kr.IsDBNull(5) ? null : kr.GetInt32(5),
                        StrokeCount: kr.IsDBNull(6) ? null : kr.GetInt32(6)));
                }
            }
        }

        bool installed = CountTableRows(JapaneseDbPath, "jmdict_entries") > 0 ||
                         CountTableRows(JapaneseDbPath, "kanjidic_entries") > 0;
        return new DictionaryLookupResult(primaryQuery, "ja", installed, entries, kanji);
    }

    private DictionaryLookupResult LookupEnglish(string lemma, string? surface)
    {
        if (!File.Exists(EnglishDbPath))
        {
            return new DictionaryLookupResult(lemma, "en", IsDictionaryInstalled: false, Array.Empty<DictionaryEntry>(), Array.Empty<KanjiEntry>());
        }

        var entries = new List<DictionaryEntry>();
        string q1 = (lemma ?? string.Empty).Trim().ToLowerInvariant();
        string q2 = (surface ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(q2)) q2 = q1;

        using var conn = OpenReadOnlyConnection(EnglishDbPath);

        // 1. English-Vietnamese entries first (preferred for Vietnamese learners)
        if (TableExists(conn, "envi_entries") && !string.IsNullOrEmpty(q1))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT lemma, phonetic, pos, meaning_vi
                FROM envi_entries
                WHERE lemma = $q1 OR lemma = $q2
                ORDER BY CASE WHEN lemma = $q1 THEN 0 ELSE 1 END, id ASC
                LIMIT 6;
                """;
            cmd.Parameters.AddWithValue("$q1", q1);
            cmd.Parameters.AddWithValue("$q2", q2);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                entries.Add(new DictionaryEntry(
                    SourcePack: "Anh–Việt (FreeDict)",
                    Headword: r.GetString(0),
                    Reading: r.GetString(1),
                    PartOfSpeech: r.GetString(2),
                    MeaningPrimary: r.GetString(3),
                    MeaningSecondary: string.Empty,
                    IsVietnamese: true));
            }
        }

        // 2. Open English WordNet definitions
        if (TableExists(conn, "wordnet_entries") && !string.IsNullOrEmpty(q1))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT lemma, pos, definition_en, examples
                FROM wordnet_entries
                WHERE lemma = $q1 OR lemma = $q2
                ORDER BY CASE WHEN lemma = $q1 THEN 0 ELSE 1 END, id ASC
                LIMIT 6;
                """;
            cmd.Parameters.AddWithValue("$q1", q1);
            cmd.Parameters.AddWithValue("$q2", q2);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                entries.Add(new DictionaryEntry(
                    SourcePack: "WordNet (EN–EN)",
                    Headword: r.GetString(0),
                    Reading: string.Empty,
                    PartOfSpeech: r.GetString(1),
                    MeaningPrimary: r.GetString(2),
                    MeaningSecondary: r.GetString(3),
                    IsVietnamese: false));
            }
        }

        bool installed = CountTableRows(EnglishDbPath, "wordnet_entries") > 0 ||
                         CountTableRows(EnglishDbPath, "envi_entries") > 0;
        return new DictionaryLookupResult(q1, "en", installed, entries, Array.Empty<KanjiEntry>());
    }

    private static SqliteConnection OpenReadOnlyConnection(string dbPath)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString());
        conn.Open();
        return conn;
    }

    private static bool TableExists(SqliteConnection conn, string tableName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() != null;
    }

    private static int CountTableRows(string dbPath, string tableName)
    {
        if (!File.Exists(dbPath))
            return 0;

        try
        {
            using var conn = OpenReadOnlyConnection(dbPath);
            if (!TableExists(conn, tableName))
                return 0;

            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM {tableName};";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
        catch
        {
            return 0;
        }
    }
}
