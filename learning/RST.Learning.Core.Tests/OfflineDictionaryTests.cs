using System;
using System.IO;
using System.Linq;
using System.Text;
using RSTGameTranslation.Learning.Core.Dictionary;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class OfflineDictionaryTests : IDisposable
{
    private readonly string _tempDir;
    private readonly DictionaryImporter _importer;
    private readonly OfflineDictionaryService _service;

    public OfflineDictionaryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rst-dict-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _importer = new DictionaryImporter(_tempDir);
        _service = new OfflineDictionaryService(_tempDir);
    }

    [Fact]
    public void ImportAndLookup_JapaneseJmDictAndKanjiDic2_ReturnsOfflineMeaningsAndKanji()
    {
        const string sampleJmDict = """
            <JMdict>
              <entry>
                <k_ele><keb>食べる</keb><ke_pri>ichi1</ke_pri></k_ele>
                <r_ele><reb>たべる</reb><re_pri>ichi1</re_pri></r_ele>
                <sense>
                  <pos>Ichidan verb</pos>
                  <gloss>to eat</gloss>
                  <gloss>to live on</gloss>
                </sense>
              </entry>
            </JMdict>
            """;

        const string sampleKanjiDic = """
            <kanjidic2>
              <character>
                <literal>食</literal>
                <misc><grade>2</grade><stroke_count>9</stroke_count><jlpt>4</jlpt></misc>
                <reading_meaning>
                  <rmgroup>
                    <reading r_type="ja_on">ショク</reading>
                    <reading r_type="ja_kun">た.べる</reading>
                    <meaning>eat</meaning>
                    <meaning>food</meaning>
                  </rmgroup>
                </reading_meaning>
              </character>
            </kanjidic2>
            """;

        using var jmStream = new MemoryStream(Encoding.UTF8.GetBytes(sampleJmDict));
        using var kdStream = new MemoryStream(Encoding.UTF8.GetBytes(sampleKanjiDic));

        Assert.Equal(1, _importer.ImportJmDictXml(jmStream));
        Assert.Equal(1, _importer.ImportKanjiDic2Xml(kdStream));

        var result = _service.Lookup("ja", "食べる", "食べ");
        Assert.True(result.IsDictionaryInstalled);
        Assert.Single(result.Entries);
        Assert.Equal("JMdict", result.Entries[0].SourcePack);
        Assert.Equal("たべる", result.Entries[0].Reading);
        Assert.Contains("to eat", result.Entries[0].MeaningPrimary);

        Assert.Single(result.KanjiBreakdown);
        Assert.Equal("食", result.KanjiBreakdown[0].Literal);
        Assert.Equal("ショク", result.KanjiBreakdown[0].Onyomi);
        Assert.Equal(9, result.KanjiBreakdown[0].StrokeCount);
    }

    [Fact]
    public void ImportAndLookup_EnglishWordNetAndEnVi_ReturnsBothVietnameseAndEnglishMeanings()
    {
        const string sampleWordNetTsv = "run\tv\tmove fast by using one's feet\tShe ran home.\n";
        const string sampleEnViTsv = "run\tv\tchạy, vận hành\t/rʌn/\n";

        using var wnStream = new MemoryStream(Encoding.UTF8.GetBytes(sampleWordNetTsv));
        using var evStream = new MemoryStream(Encoding.UTF8.GetBytes(sampleEnViTsv));

        Assert.Equal(1, _importer.ImportWordNetTsv(wnStream));
        Assert.Equal(1, _importer.ImportEnViTsv(evStream));

        var result = _service.Lookup("en", "run", "running");
        Assert.True(result.IsDictionaryInstalled);
        Assert.Equal(2, result.Entries.Count);
        Assert.True(result.Entries[0].IsVietnamese);
        Assert.Contains("chạy", result.Entries[0].MeaningPrimary);
        Assert.False(result.Entries[1].IsVietnamese);
        Assert.Contains("move fast", result.Entries[1].MeaningPrimary);

        // Catalog metadata includes licenses & attribution for all 4 packs
        Assert.Equal(4, DictionaryCatalog.AllPacks.Count);
        Assert.All(DictionaryCatalog.AllPacks, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.LicenseName));
            Assert.False(string.IsNullOrWhiteSpace(p.AttributionText));
            Assert.True(p.EstimatedDownloadMb > 0);
        });
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
