using System;
using System.Collections.Generic;

namespace RSTGameTranslation.Learning.Core.Dictionary;

/// <summary>
/// Metadata, download sources, size estimates, and open licenses/attributions
/// for the 4 supported offline dictionary packs stored in %AppData%\...\dicts\.
/// </summary>
public static class DictionaryCatalog
{
    public const string JmDictId = "jmdict";
    public const string KanjiDic2Id = "kanjidic2";
    public const string OpenEnglishWordNetId = "oewn";
    public const string FreeDictEnViId = "freedict_en_vi";

    public const string JapaneseDbFileName = "jmdict_kanjidic.db";
    public const string EnglishDbFileName = "english_dict.db";

    public static IReadOnlyList<DictionaryPackInfo> AllPacks { get; } = new[]
    {
        new DictionaryPackInfo(
            Id: JmDictId,
            DisplayName: "JMdict (Nhật – Anh)",
            LanguageCode: "ja",
            TargetDbFileName: JapaneseDbFileName,
            DownloadUrl: "http://ftp.edrdg.org/pub/Nihongo/JMdict_e.gz",
            EstimatedDownloadMb: 14.0,
            EstimatedDiskMb: 35.0,
            LicenseName: "CC BY-SA 4.0",
            AttributionText: "JMdict is the property of the Electronic Dictionary Research and Development Group (EDRDG) and used under CC BY-SA 4.0."),

        new DictionaryPackInfo(
            Id: KanjiDic2Id,
            DisplayName: "KANJIDIC2 (Hán tự / Kanji)",
            LanguageCode: "ja",
            TargetDbFileName: JapaneseDbFileName,
            DownloadUrl: "http://www.edrdg.org/kanjidic/kanjidic2.xml.gz",
            EstimatedDownloadMb: 2.0,
            EstimatedDiskMb: 5.0,
            LicenseName: "CC BY-SA 4.0",
            AttributionText: "KANJIDIC2 is the property of the Electronic Dictionary Research and Development Group (EDRDG) and used under CC BY-SA 4.0."),

        new DictionaryPackInfo(
            Id: OpenEnglishWordNetId,
            DisplayName: "Open English WordNet (Anh – Anh)",
            LanguageCode: "en",
            TargetDbFileName: EnglishDbFileName,
            DownloadUrl: "https://en-word.net/static/english-wordnet-2024.xml.gz",
            EstimatedDownloadMb: 12.0,
            EstimatedDiskMb: 22.0,
            LicenseName: "CC BY 4.0",
            AttributionText: "Open English WordNet (OEWN), derived from Princeton WordNet, licensed under CC BY 4.0."),

        new DictionaryPackInfo(
            Id: FreeDictEnViId,
            DisplayName: "Từ điển Anh – Việt (FVDP 109K)",
            LanguageCode: "en",
            TargetDbFileName: EnglishDbFileName,
            DownloadUrl: "https://raw.githubusercontent.com/yenthanh132/avdict-database-sqlite-converter/master/anhviet109K.txt",
            EstimatedDownloadMb: 14.8,
            EstimatedDiskMb: 24.0,
            LicenseName: "GPL-2.0 / GFDL (FVDP)",
            AttributionText: "Free Vietnamese Dictionary Project (FVDP / Hồ Ngọc Đức, anhviet109K, ~109k entries, open-source). Also supports local TEI XML / TSV import.")
    };

    public static DictionaryPackInfo? TryGet(string packId)
    {
        foreach (var pack in AllPacks)
        {
            if (string.Equals(pack.Id, packId, StringComparison.OrdinalIgnoreCase))
                return pack;
        }
        return null;
    }
}
