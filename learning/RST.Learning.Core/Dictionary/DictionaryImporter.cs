using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using RSTGameTranslation.Learning.Core.Logging;

namespace RSTGameTranslation.Learning.Core.Dictionary;

/// <summary>
/// Imports JMdict, KANJIDIC2, Open English WordNet, and English–Vietnamese (FreeDict TEI/TSV)
/// into local indexed SQLite databases inside %AppData%\RSTGameTranslation\learning\dicts\.
/// Never downloads automatically; downloads occur strictly on explicit user action.
/// </summary>
public sealed class DictionaryImporter
{
    private static readonly HttpClient SharedHttpClient = new() { Timeout = TimeSpan.FromMinutes(5) };

    private readonly string _dictsDirectory;
    private readonly SafeOperationalLogger? _logger;

    public DictionaryImporter(string dictsDirectory, SafeOperationalLogger? logger = null)
    {
        _dictsDirectory = dictsDirectory ?? throw new ArgumentNullException(nameof(dictsDirectory));
        _logger = logger;
    }

    public string JapaneseDbPath => Path.Combine(_dictsDirectory, DictionaryCatalog.JapaneseDbFileName);
    public string EnglishDbPath => Path.Combine(_dictsDirectory, DictionaryCatalog.EnglishDbFileName);

    public void EnsureJapaneseSchema()
    {
        Directory.CreateDirectory(_dictsDirectory);
        using var conn = OpenWriteConnection(JapaneseDbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS jmdict_entries (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                headword TEXT NOT NULL,
                reading TEXT NOT NULL DEFAULT '',
                pos TEXT NOT NULL DEFAULT '',
                gloss_en TEXT NOT NULL DEFAULT '',
                is_common INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS idx_jmdict_headword ON jmdict_entries(headword);
            CREATE INDEX IF NOT EXISTS idx_jmdict_reading ON jmdict_entries(reading);

            CREATE TABLE IF NOT EXISTS kanjidic_entries (
                literal TEXT PRIMARY KEY,
                onyomi TEXT NOT NULL DEFAULT '',
                kunyomi TEXT NOT NULL DEFAULT '',
                meanings_en TEXT NOT NULL DEFAULT '',
                jlpt INTEGER NULL,
                grade INTEGER NULL,
                stroke_count INTEGER NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public void EnsureEnglishSchema()
    {
        Directory.CreateDirectory(_dictsDirectory);
        using var conn = OpenWriteConnection(EnglishDbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS wordnet_entries (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                lemma TEXT NOT NULL,
                pos TEXT NOT NULL DEFAULT '',
                definition_en TEXT NOT NULL DEFAULT '',
                examples TEXT NOT NULL DEFAULT ''
            );
            CREATE INDEX IF NOT EXISTS idx_wordnet_lemma ON wordnet_entries(lemma);

            CREATE TABLE IF NOT EXISTS envi_entries (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                lemma TEXT NOT NULL,
                pos TEXT NOT NULL DEFAULT '',
                meaning_vi TEXT NOT NULL DEFAULT '',
                phonetic TEXT NOT NULL DEFAULT ''
            );
            CREATE INDEX IF NOT EXISTS idx_envi_lemma ON envi_entries(lemma);
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Imports JMdict XML (raw or GZip stream) into jmdict_kanjidic.db.
    /// </summary>
    public int ImportJmDictXml(Stream xmlOrGzipStream, bool isGzip = false, bool replaceExisting = true)
    {
        EnsureJapaneseSchema();
        using Stream stream = isGzip ? new GZipStream(xmlOrGzipStream, CompressionMode.Decompress, leaveOpen: true) : xmlOrGzipStream;

        using var conn = OpenWriteConnection(JapaneseDbPath);
        using var tx = conn.BeginTransaction();

        if (replaceExisting)
        {
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM jmdict_entries;";
            del.ExecuteNonQuery();
        }

        using var insert = conn.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO jmdict_entries (headword, reading, pos, gloss_en, is_common)
            VALUES ($hw, $rd, $pos, $gloss, $common);
            """;
        var pHw = insert.Parameters.Add("$hw", SqliteType.Text);
        var pRd = insert.Parameters.Add("$rd", SqliteType.Text);
        var pPos = insert.Parameters.Add("$pos", SqliteType.Text);
        var pGloss = insert.Parameters.Add("$gloss", SqliteType.Text);
        var pCommon = insert.Parameters.Add("$common", SqliteType.Integer);

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            IgnoreComments = true,
            IgnoreWhitespace = true
        };

        int count = 0;
        using var reader = XmlReader.Create(stream, settings);
        while (reader.ReadToFollowing("entry"))
        {
            if (XNode.ReadFrom(reader) is not XElement entry)
                continue;

            var kebs = entry.Descendants("keb").Select(e => e.Value.Trim()).Where(v => v.Length > 0).ToList();
            var rebs = entry.Descendants("reb").Select(e => e.Value.Trim()).Where(v => v.Length > 0).ToList();
            var poses = entry.Descendants("pos").Select(e => e.Value.Trim()).Where(v => v.Length > 0).Distinct().ToList();
            bool isCommon = entry.Descendants("ke_pri").Any() || entry.Descendants("re_pri").Any();

            var glosses = entry.Descendants("gloss")
                .Where(g =>
                {
                    string? lang = g.Attribute(XNamespace.Xml + "lang")?.Value;
                    return string.IsNullOrEmpty(lang) || lang.Equals("eng", StringComparison.OrdinalIgnoreCase);
                })
                .Select(g => g.Value.Trim())
                .Where(v => v.Length > 0)
                .ToList();

            if (glosses.Count == 0)
                continue;

            string primaryReading = rebs.FirstOrDefault() ?? string.Empty;
            string posJoined = string.Join(", ", poses.Take(3));
            string glossJoined = string.Join("; ", glosses.Take(6));

            var headwords = kebs.Count > 0 ? kebs : rebs;
            foreach (string hw in headwords.Where(h => !string.IsNullOrEmpty(h)).Distinct(StringComparer.Ordinal))
            {
                pHw.Value = hw;
                pRd.Value = primaryReading;
                pPos.Value = posJoined;
                pGloss.Value = glossJoined;
                pCommon.Value = isCommon ? 1 : 0;
                insert.ExecuteNonQuery();
                count++;
            }
        }

        tx.Commit();
        _logger?.Info("dict_import_completed", engine: DictionaryCatalog.JmDictId, itemCount: count);
        return count;
    }

    /// <summary>
    /// Imports KANJIDIC2 XML (raw or GZip stream) into jmdict_kanjidic.db.
    /// </summary>
    public int ImportKanjiDic2Xml(Stream xmlOrGzipStream, bool isGzip = false, bool replaceExisting = true)
    {
        EnsureJapaneseSchema();
        using Stream stream = isGzip ? new GZipStream(xmlOrGzipStream, CompressionMode.Decompress, leaveOpen: true) : xmlOrGzipStream;

        using var conn = OpenWriteConnection(JapaneseDbPath);
        using var tx = conn.BeginTransaction();

        if (replaceExisting)
        {
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM kanjidic_entries;";
            del.ExecuteNonQuery();
        }

        using var insert = conn.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT OR REPLACE INTO kanjidic_entries (literal, onyomi, kunyomi, meanings_en, jlpt, grade, stroke_count)
            VALUES ($lit, $on, $kun, $mean, $jlpt, $grade, $stroke);
            """;
        var pLit = insert.Parameters.Add("$lit", SqliteType.Text);
        var pOn = insert.Parameters.Add("$on", SqliteType.Text);
        var pKun = insert.Parameters.Add("$kun", SqliteType.Text);
        var pMean = insert.Parameters.Add("$mean", SqliteType.Text);
        var pJlpt = insert.Parameters.Add("$jlpt", SqliteType.Integer);
        var pGrade = insert.Parameters.Add("$grade", SqliteType.Integer);
        var pStroke = insert.Parameters.Add("$stroke", SqliteType.Integer);

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            IgnoreComments = true,
            IgnoreWhitespace = true
        };

        int count = 0;
        using var reader = XmlReader.Create(stream, settings);
        while (reader.ReadToFollowing("character"))
        {
            if (XNode.ReadFrom(reader) is not XElement ch)
                continue;

            string literal = ch.Element("literal")?.Value.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(literal))
                continue;

            var ons = ch.Descendants("reading")
                .Where(r => r.Attribute("r_type")?.Value == "ja_on")
                .Select(r => r.Value.Trim())
                .Where(v => v.Length > 0)
                .ToList();
            var kuns = ch.Descendants("reading")
                .Where(r => r.Attribute("r_type")?.Value == "ja_kun")
                .Select(r => r.Value.Trim())
                .Where(v => v.Length > 0)
                .ToList();
            var meanings = ch.Descendants("meaning")
                .Where(m => string.IsNullOrEmpty(m.Attribute("m_lang")?.Value))
                .Select(m => m.Value.Trim())
                .Where(v => v.Length > 0)
                .ToList();

            int? jlpt = int.TryParse(ch.Descendants("jlpt").FirstOrDefault()?.Value.Trim(), out int j) ? j : null;
            int? grade = int.TryParse(ch.Descendants("grade").FirstOrDefault()?.Value.Trim(), out int g) ? g : null;
            int? strokeCount = int.TryParse(ch.Descendants("stroke_count").FirstOrDefault()?.Value.Trim(), out int sc) ? sc : null;

            pLit.Value = literal;
            pOn.Value = string.Join("、", ons);
            pKun.Value = string.Join("、", kuns);
            pMean.Value = string.Join("; ", meanings.Take(6));
            pJlpt.Value = jlpt.HasValue ? jlpt.Value : DBNull.Value;
            pGrade.Value = grade.HasValue ? grade.Value : DBNull.Value;
            pStroke.Value = strokeCount.HasValue ? strokeCount.Value : DBNull.Value;
            insert.ExecuteNonQuery();
            count++;
        }

        tx.Commit();
        _logger?.Info("dict_import_completed", engine: DictionaryCatalog.KanjiDic2Id, itemCount: count);
        return count;
    }

    /// <summary>
    /// Imports English WordNet entries from TSV lines: lemma\tpos\tdefinition_en[\texamples].
    /// </summary>
    public int ImportWordNetTsv(Stream tsvStream, bool replaceExisting = true)
    {
        EnsureEnglishSchema();
        using var conn = OpenWriteConnection(EnglishDbPath);
        using var tx = conn.BeginTransaction();

        if (replaceExisting)
        {
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM wordnet_entries;";
            del.ExecuteNonQuery();
        }

        using var insert = conn.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO wordnet_entries (lemma, pos, definition_en, examples)
            VALUES ($lemma, $pos, $def, $ex);
            """;
        var pLemma = insert.Parameters.Add("$lemma", SqliteType.Text);
        var pPos = insert.Parameters.Add("$pos", SqliteType.Text);
        var pDef = insert.Parameters.Add("$def", SqliteType.Text);
        var pEx = insert.Parameters.Add("$ex", SqliteType.Text);

        int count = 0;
        using var sr = new StreamReader(tsvStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        while (sr.ReadLine() is string line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
                continue;

            string[] parts = line.Split('\t');
            if (parts.Length < 3)
                continue;

            string lemma = parts[0].Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(lemma))
                continue;

            pLemma.Value = lemma;
            pPos.Value = parts[1].Trim();
            pDef.Value = parts[2].Trim();
            pEx.Value = parts.Length >= 4 ? parts[3].Trim() : string.Empty;
            insert.ExecuteNonQuery();
            count++;
        }

        tx.Commit();
        _logger?.Info("dict_import_completed", engine: DictionaryCatalog.OpenEnglishWordNetId, itemCount: count);
        return count;
    }

    /// <summary>
    /// Imports Open English WordNet LMF XML (raw or GZip) into english_dict.db.
    /// </summary>
    public int ImportOpenEnglishWordNetXml(Stream xmlOrGzipStream, bool isGzip = false, bool replaceExisting = true)
    {
        EnsureEnglishSchema();
        using Stream stream = isGzip ? new GZipStream(xmlOrGzipStream, CompressionMode.Decompress, leaveOpen: true) : xmlOrGzipStream;

        var synsetDefs = new Dictionary<string, (string Def, string Example)>(StringComparer.Ordinal);
        var lexicalEntries = new List<(string Lemma, string Pos, List<string> Synsets)>();

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            IgnoreComments = true,
            IgnoreWhitespace = true
        };

        using (var reader = XmlReader.Create(stream, settings))
        {
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                    continue;

                if (reader.Name == "LexicalEntry")
                {
                    string lemma = string.Empty;
                    string pos = string.Empty;
                    var synsets = new List<string>();
                    using XmlReader sub = reader.ReadSubtree();
                    while (sub.Read())
                    {
                        if (sub.NodeType != XmlNodeType.Element)
                            continue;
                        if (sub.Name == "Lemma")
                        {
                            lemma = (sub.GetAttribute("writtenForm") ?? string.Empty).Trim().ToLowerInvariant();
                            pos = (sub.GetAttribute("partOfSpeech") ?? string.Empty).Trim();
                        }
                        else if (sub.Name == "Sense")
                        {
                            string? syn = sub.GetAttribute("synset");
                            if (!string.IsNullOrEmpty(syn))
                                synsets.Add(syn);
                        }
                    }

                    if (!string.IsNullOrEmpty(lemma) && synsets.Count > 0)
                        lexicalEntries.Add((lemma, pos, synsets));
                }
                else if (reader.Name == "Synset")
                {
                    string id = reader.GetAttribute("id") ?? string.Empty;
                    string def = string.Empty;
                    string ex = string.Empty;
                    using XmlReader sub = reader.ReadSubtree();
                    while (sub.Read())
                    {
                        if (sub.NodeType != XmlNodeType.Element)
                            continue;
                        if (sub.Name == "Definition" && string.IsNullOrEmpty(def))
                            def = sub.ReadElementContentAsString().Trim();
                        else if (sub.Name == "Example" && string.IsNullOrEmpty(ex))
                            ex = sub.ReadElementContentAsString().Trim();
                    }

                    if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(def))
                        synsetDefs[id] = (def, ex);
                }
            }
        }

        using var conn = OpenWriteConnection(EnglishDbPath);
        using var tx = conn.BeginTransaction();
        if (replaceExisting)
        {
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM wordnet_entries;";
            del.ExecuteNonQuery();
        }

        using var insert = conn.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO wordnet_entries (lemma, pos, definition_en, examples)
            VALUES ($lemma, $pos, $def, $ex);
            """;
        var pLemma = insert.Parameters.Add("$lemma", SqliteType.Text);
        var pPos = insert.Parameters.Add("$pos", SqliteType.Text);
        var pDef = insert.Parameters.Add("$def", SqliteType.Text);
        var pEx = insert.Parameters.Add("$ex", SqliteType.Text);

        int count = 0;
        foreach (var (lemma, pos, synsets) in lexicalEntries)
        {
            foreach (string syn in synsets.Take(4))
            {
                if (!synsetDefs.TryGetValue(syn, out var info))
                    continue;

                pLemma.Value = lemma;
                pPos.Value = pos;
                pDef.Value = info.Def;
                pEx.Value = info.Example;
                insert.ExecuteNonQuery();
                count++;
            }
        }

        tx.Commit();
        _logger?.Info("dict_import_completed", engine: DictionaryCatalog.OpenEnglishWordNetId, itemCount: count);
        return count;
    }

    /// <summary>
    /// Imports English–Vietnamese entries from TSV lines: lemma\tpos\tmeaning_vi[\tphonetic].
    /// </summary>
    public int ImportEnViTsv(Stream tsvStream, bool replaceExisting = true)
    {
        EnsureEnglishSchema();
        using var conn = OpenWriteConnection(EnglishDbPath);
        using var tx = conn.BeginTransaction();

        if (replaceExisting)
        {
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM envi_entries;";
            del.ExecuteNonQuery();
        }

        using var insert = conn.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO envi_entries (lemma, pos, meaning_vi, phonetic)
            VALUES ($lemma, $pos, $meaning, $phon);
            """;
        var pLemma = insert.Parameters.Add("$lemma", SqliteType.Text);
        var pPos = insert.Parameters.Add("$pos", SqliteType.Text);
        var pMeaning = insert.Parameters.Add("$meaning", SqliteType.Text);
        var pPhon = insert.Parameters.Add("$phon", SqliteType.Text);

        int count = 0;
        using var sr = new StreamReader(tsvStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        while (sr.ReadLine() is string line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
                continue;

            string[] parts = line.Split('\t');
            if (parts.Length < 3)
                continue;

            string lemma = parts[0].Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(lemma))
                continue;

            pLemma.Value = lemma;
            pPos.Value = parts[1].Trim();
            pMeaning.Value = parts[2].Trim();
            pPhon.Value = parts.Length >= 4 ? parts[3].Trim() : string.Empty;
            insert.ExecuteNonQuery();
            count++;
        }

        tx.Commit();
        _logger?.Info("dict_import_completed", engine: DictionaryCatalog.FreeDictEnViId, itemCount: count);
        return count;
    }

    /// <summary>
    /// Imports FreeDict English–Vietnamese TEI XML into english_dict.db.
    /// </summary>
    public int ImportEnViTeiXml(Stream xmlStream, bool replaceExisting = true)
    {
        EnsureEnglishSchema();
        using var conn = OpenWriteConnection(EnglishDbPath);
        using var tx = conn.BeginTransaction();

        if (replaceExisting)
        {
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM envi_entries;";
            del.ExecuteNonQuery();
        }

        using var insert = conn.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO envi_entries (lemma, pos, meaning_vi, phonetic)
            VALUES ($lemma, $pos, $meaning, $phon);
            """;
        var pLemma = insert.Parameters.Add("$lemma", SqliteType.Text);
        var pPos = insert.Parameters.Add("$pos", SqliteType.Text);
        var pMeaning = insert.Parameters.Add("$meaning", SqliteType.Text);
        var pPhon = insert.Parameters.Add("$phon", SqliteType.Text);

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            IgnoreComments = true,
            IgnoreWhitespace = true
        };

        int count = 0;
        using var reader = XmlReader.Create(xmlStream, settings);
        while (reader.ReadToFollowing("entry"))
        {
            string lemma = string.Empty;
            string pos = string.Empty;
            string phonetic = string.Empty;
            var translations = new List<string>();

            using XmlReader sub = reader.ReadSubtree();
            while (sub.Read())
            {
                if (sub.NodeType != XmlNodeType.Element)
                    continue;

                switch (sub.Name)
                {
                    case "orth" when string.IsNullOrEmpty(lemma):
                        lemma = sub.ReadElementContentAsString().Trim().ToLowerInvariant();
                        break;
                    case "pron" when string.IsNullOrEmpty(phonetic):
                        phonetic = sub.ReadElementContentAsString().Trim();
                        break;
                    case "pos" when string.IsNullOrEmpty(pos):
                        pos = sub.ReadElementContentAsString().Trim();
                        break;
                    case "quote":
                        string q = sub.ReadElementContentAsString().Trim();
                        if (!string.IsNullOrEmpty(q))
                            translations.Add(q);
                        break;
                }
            }

            if (string.IsNullOrEmpty(lemma) || translations.Count == 0)
                continue;

            pLemma.Value = lemma;
            pPos.Value = pos;
            pMeaning.Value = string.Join("; ", translations.Take(6));
            pPhon.Value = phonetic;
            insert.ExecuteNonQuery();
            count++;
        }

        tx.Commit();
        _logger?.Info("dict_import_completed", engine: DictionaryCatalog.FreeDictEnViId, itemCount: count);
        return count;
    }

    /// <summary>
    /// User-initiated one-time download, automatic extraction (.gz / .zip / .tar.xz),
    /// and SQLite import of any supported dictionary pack (including FreeDict En-Vi .tar.xz).
    /// </summary>
    public async Task<int> DownloadAndImportPackAsync(
        string packId,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        DictionaryPackInfo pack = DictionaryCatalog.TryGet(packId)
            ?? throw new ArgumentException($"Unknown dictionary pack: {packId}", nameof(packId));

        string tempDir = Path.Combine(Path.GetTempPath(), $"rst_dict_{pack.Id}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string urlPath = new Uri(pack.DownloadUrl).AbsolutePath;
            string fileName = Path.GetFileName(urlPath);
            if (string.IsNullOrWhiteSpace(fileName))
                fileName = $"{pack.Id}.dat";

            string downloadedFile = Path.Combine(tempDir, fileName);
            progress?.Report($"Đang tải {pack.DisplayName} (~{pack.EstimatedDownloadMb:0.#} MB)...");

            using (var response = await SharedHttpClient.GetAsync(pack.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                await using Stream netStream = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using FileStream fs = File.Create(downloadedFile);
                await netStream.CopyToAsync(fs, cancellationToken);
            }

            progress?.Report($"Đang giải nén & nạp SQLite: {pack.DisplayName}...");
            return await Task.Run(() => ImportLocalFileOrArchive(pack.Id, downloadedFile, cancellationToken), cancellationToken);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
            catch { }
        }
    }

    /// <summary>
    /// Imports a local dictionary file or archive (.xml, .tei, .tsv, .txt, .gz, .zip, .tar.xz, .tar.gz)
    /// into the target offline SQLite database.
    /// </summary>
    public int ImportLocalFileOrArchive(string packId, string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new FileNotFoundException("Không tìm thấy file từ điển.", filePath);

        string lower = filePath.ToLowerInvariant();
        if (lower.EndsWith(".tar.xz", StringComparison.Ordinal) ||
            lower.EndsWith(".tar.gz", StringComparison.Ordinal) ||
            lower.EndsWith(".tgz", StringComparison.Ordinal) ||
            lower.EndsWith(".txz", StringComparison.Ordinal) ||
            lower.EndsWith(".zip", StringComparison.Ordinal))
        {
            string extractDir = Path.Combine(Path.GetTempPath(), $"rst_dict_ext_{Guid.NewGuid():N}");
            Directory.CreateDirectory(extractDir);
            try
            {
                if (lower.EndsWith(".zip", StringComparison.Ordinal))
                {
                    System.IO.Compression.ZipFile.ExtractToDirectory(filePath, extractDir, overwriteFiles: true);
                }
                else
                {
                    ExtractTarArchiveWithSystemTar(filePath, extractDir);
                }

                cancellationToken.ThrowIfCancellationRequested();
                string? payloadFile = FindExtractedDictionaryFile(extractDir);
                if (payloadFile == null)
                    throw new InvalidDataException("Không tìm thấy file dữ liệu từ điển (.tei / .xml / .tsv) sau khi giải nén.");

                return ImportSingleDataFile(packId, payloadFile);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(extractDir))
                        Directory.Delete(extractDir, recursive: true);
                }
                catch { }
            }
        }

        return ImportSingleDataFile(packId, filePath);
    }

    private int ImportSingleDataFile(string packId, string filePath)
    {
        using var fs = File.OpenRead(filePath);
        bool isGz = filePath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);
        bool isTsv = filePath.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase) ||
                     filePath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

        return packId switch
        {
            DictionaryCatalog.JmDictId => ImportJmDictXml(fs, isGzip: isGz),
            DictionaryCatalog.KanjiDic2Id => ImportKanjiDic2Xml(fs, isGzip: isGz),
            DictionaryCatalog.OpenEnglishWordNetId => isTsv
                ? ImportWordNetTsv(fs)
                : ImportOpenEnglishWordNetXml(fs, isGzip: isGz),
            DictionaryCatalog.FreeDictEnViId => isTsv
                ? ImportEnViTsv(fs)
                : ImportEnViTeiXml(fs),
            _ => throw new ArgumentException($"Unsupported dictionary pack: {packId}", nameof(packId))
        };
    }

    private static void ExtractTarArchiveWithSystemTar(string archivePath, string destDir)
    {
        string tarExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
        if (!File.Exists(tarExe))
            tarExe = "tar";

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = tarExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        psi.ArgumentList.Add("-xf");
        psi.ArgumentList.Add(archivePath);
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(destDir);

        using var proc = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException("Không khởi chạy được công cụ giải nén tar.exe của Windows.");
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(120_000);

        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"Giải nén thất bại (tar exit {proc.ExitCode}): {stderr.Trim()}");
        }
    }

    private static string? FindExtractedDictionaryFile(string rootDir)
    {
        string[] preferredExts = { ".tei", ".xml", ".tsv", ".txt" };
        var files = Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories).ToList();
        foreach (string ext in preferredExts)
        {
            // Prefer largest file matching extension (avoids tiny README.txt / COPYING.txt)
            var match = files
                .Where(f => f.EndsWith(ext, StringComparison.OrdinalIgnoreCase) &&
                            !Path.GetFileName(f).StartsWith("README", StringComparison.OrdinalIgnoreCase) &&
                            !Path.GetFileName(f).StartsWith("COPYING", StringComparison.OrdinalIgnoreCase) &&
                            !Path.GetFileName(f).StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => new FileInfo(f).Length)
                .FirstOrDefault();
            if (match != null)
                return match;
        }
        return null;
    }

    private static SqliteConnection OpenWriteConnection(string dbPath)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString());
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;";
        pragma.ExecuteNonQuery();
        return conn;
    }
}
