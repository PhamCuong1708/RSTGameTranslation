using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RSTGameTranslation.Learning.Core.SRS;

namespace RSTGameTranslation.Learning.Core.Vocab;

/// <summary>
/// Exports saved vocabulary to RFC-4180 CSV and Anki-importable TSV (with Cloze front,
/// reading, meaning, context sentence, translation, and story/language tags).
/// </summary>
public static class VocabExporter
{
    public const string AnkiImportGuideVi =
        "Cách nhập vào Anki: Mở Anki → File → Import → chọn file .tsv vừa xuất → " +
        "chọn kiểu thẻ Basic hoặc Cloze → giữ nguyên dấu phân cách Tab (đã khai báo #separator:tab) → " +
        "kiểm tra thứ tự cột: 1. Mặt trước (Cloze), 2. Từ gốc, 3. Cách đọc, 4. Nghĩa, 5. Câu gốc, 6. Bản dịch, 7. Tags → bấm Import.";

    public static void ExportCsv(IEnumerable<VocabItemRecord> items, TextWriter writer)
    {
        writer.WriteLine("Language,Lemma,Surface,Reading,PartOfSpeech,Status,EncounterCount,Meaning,ContextMeaning,SourceSentence,TranslatedSentence,StoryProfile,Notes");
        foreach (var item in items)
        {
            string sentence = item.Encounters.Count > 0 ? item.Encounters[^1].SourceSentence : item.ExampleSource;
            string translation = item.Encounters.Count > 0 ? item.Encounters[^1].TranslatedSentence : item.ExampleTranslation;

            writer.WriteLine(string.Join(",",
                CsvEscape(item.LanguageCode),
                CsvEscape(item.Lemma),
                CsvEscape(item.Surface),
                CsvEscape(item.Reading),
                CsvEscape(item.PartOfSpeech),
                CsvEscape(item.Status.ToString()),
                item.EncounterCount.ToString(),
                CsvEscape(item.MeaningShort),
                CsvEscape(item.ContextMeaning),
                CsvEscape(sentence),
                CsvEscape(translation),
                CsvEscape(item.RstProfileName),
                CsvEscape(item.Notes)));
        }
    }

    public static void ExportAnkiTsv(IEnumerable<VocabItemRecord> items, TextWriter writer)
    {
        writer.WriteLine("#separator:tab");
        writer.WriteLine("#html:false");
        writer.WriteLine("#tags column:7");

        foreach (var item in items)
        {
            string sentence = item.Encounters.Count > 0 ? item.Encounters[^1].SourceSentence : item.ExampleSource;
            string translation = item.Encounters.Count > 0 ? item.Encounters[^1].TranslatedSentence : item.ExampleTranslation;
            string ankiCloze = ClozeCardBuilder.BuildAnkiCloze(sentence, item.Surface, item.Lemma, item.LanguageCode);
            string meaning = !string.IsNullOrWhiteSpace(item.ContextMeaning)
                ? $"{item.ContextMeaning} | {item.MeaningShort}".Trim(' ', '|')
                : item.MeaningShort;

            string safeProfile = string.IsNullOrWhiteSpace(item.RstProfileName)
                ? "default"
                : item.RstProfileName.Replace(' ', '_');
            string tags = $"rst {item.LanguageCode} {safeProfile}";

            writer.WriteLine(string.Join("\t",
                TsvEscape(ankiCloze),
                TsvEscape(item.Lemma),
                TsvEscape(item.Reading),
                TsvEscape(meaning),
                TsvEscape(sentence),
                TsvEscape(translation),
                TsvEscape(tags)));
        }
    }

    public static string CsvEscape(string? value)
    {
        string s = value ?? string.Empty;
        if (s.Contains('"') || s.Contains(',') || s.Contains('\n') || s.Contains('\r'))
        {
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        return s;
    }

    public static string TsvEscape(string? value) =>
        (value ?? string.Empty).Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");
}
