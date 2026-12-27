using System;
using System.IO;
using System.Text;
using RSTGameTranslation.Learning.Core.Dictionary;
using Xunit;

namespace RSTGameTranslation.Learning.Core.Tests;

public sealed class DictionaryImportFixTests : IDisposable
{
    private readonly string _tempDir;

    public DictionaryImportFixTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"rst-dict-fix-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void JmDictImport_ParsesInlineDtdEntitiesLikeUnc_WithoutExternalResolver()
    {
        string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE JMdict [
              <!ENTITY unc "unclassified">
              <!ENTITY n "noun (common) (futsuumeishi)">
            ]>
            <JMdict>
              <entry>
                <k_ele><keb>生徒会</keb><ke_pri>news1</ke_pri></k_ele>
                <r_ele><reb>せいとかい</reb></r_ele>
                <sense>
                  <pos>&n;</pos>
                  <pos>&unc;</pos>
                  <gloss>student council</gloss>
                </sense>
              </entry>
            </JMdict>
            """;

        var importer = new DictionaryImporter(_tempDir);
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        int count = importer.ImportJmDictXml(ms, isGzip: false);

        Assert.Equal(1, count);
        var svc = new OfflineDictionaryService(_tempDir);
        var lookup = svc.Lookup("ja", "生徒会", "生徒会");
        Assert.True(lookup.IsDictionaryInstalled);
        Assert.Contains(lookup.Entries, e => e.MeaningPrimary.Contains("student council", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void KanjiDic2Import_ParsesInlineDtdWithBracketComment_Cleanly()
    {
        string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE kanjidic2 [
              <!-- At the end of the explanation there is a tag with the format [N]. -->
              <!ELEMENT kanjidic2 (header,character*)>
            ]>
            <kanjidic2>
              <header><file_version>4</file_version></header>
              <character>
                <literal>学</literal>
                <misc><grade>1</grade><stroke_count>8</stroke_count><jlpt>4</jlpt></misc>
                <reading_meaning>
                  <rmgroup>
                    <reading r_type="ja_on">ガク</reading>
                    <reading r_type="ja_kun">まな.ぶ</reading>
                    <meaning>study</meaning>
                    <meaning>learning</meaning>
                  </rmgroup>
                </reading_meaning>
              </character>
            </kanjidic2>
            """;

        var importer = new DictionaryImporter(_tempDir);
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        int count = importer.ImportKanjiDic2Xml(ms, isGzip: false);

        Assert.Equal(1, count);
        var svc = new OfflineDictionaryService(_tempDir);
        var lookup = svc.Lookup("ja", "学", "学");
        Assert.True(lookup.IsDictionaryInstalled);
        Assert.Contains(lookup.KanjiBreakdown, k => k.Literal == "学" && k.MeaningsEn.Contains("study", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FvdpEnViImport_ParsesAtHeadwordFormat_AndPreservesExistingWordNet()
    {
        var importer = new DictionaryImporter(_tempDir);

        // 1) Pre-populate WordNet
        string wnTsv = "president\tnoun\tthe chief officer of an organization\n";
        using (var wnMs = new MemoryStream(Encoding.UTF8.GetBytes(wnTsv)))
        {
            Assert.Equal(1, importer.ImportWordNetTsv(wnMs));
        }

        // 2) Import FVDP En-Vi text (anhviet109K format)
        string fvdp = """
            @president /'prezidənt/
            *  danh từ
            - chủ tịch, hội trưởng, tổng thống
            =student council president+ hội trưởng hội học sinh

            @lascivious /lə'siviəs/
            *  tính từ
            - dâm đãng, nhục dục
            """;

        string txtPath = Path.Combine(_tempDir, "anhviet_sample.txt");
        File.WriteAllText(txtPath, fvdp, Encoding.UTF8);

        int enviCount = importer.ImportLocalFileOrArchive(DictionaryCatalog.FreeDictEnViId, txtPath);
        Assert.Equal(2, enviCount);

        var svc = new OfflineDictionaryService(_tempDir);
        var lookup = svc.Lookup("en", "president", "PRESIDENT");
        Assert.True(lookup.IsDictionaryInstalled);
        // Both En-Vi AND preserved WordNet entries are present
        Assert.Contains(lookup.Entries, e => e.MeaningPrimary.Contains("hội trưởng", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(lookup.Entries, e => e.MeaningPrimary.Contains("chief officer", StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }
}
