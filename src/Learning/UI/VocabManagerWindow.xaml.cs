using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RSTGameTranslation.Learning.Bridge;
using RSTGameTranslation.Learning.Core.Tokenization;
using RSTGameTranslation.Learning.Core.Vocab;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;

namespace RSTGameTranslation.Learning.UI;

/// <summary>
/// Vocabulary manager opened via Ctrl+Alt+V: search, filter by story/language/status,
/// edit meaning/notes, replay audio via RST's configured TTS, delete with confirmation,
/// and export to RFC-4180 CSV or Anki-importable TSV.
/// </summary>
public partial class VocabManagerWindow : Window
{
    private List<VocabItemRecord> _currentItems = new();
    private VocabItemRecord? _selectedItem;
    private bool _isLoadingFilters;

    private sealed record VocabRow(
        VocabItemRecord Record,
        string LanguageCode,
        string Lemma,
        string Reading,
        string MeaningShort,
        string StatusText,
        int EncounterCount,
        string RstProfileName);

    public VocabManagerWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            LearningBridge.Instance.Initialize();
            ReloadProfilesAndList();
        };
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void ReloadProfilesAndList()
    {
        _isLoadingFilters = true;
        try
        {
            var profiles = new List<string> { "(Tất cả)" };
            profiles.AddRange(LearningBridge.Instance.Vocab.GetDistinctProfileNames());
            string? previous = ProfileFilterCombo.SelectedItem as string;
            ProfileFilterCombo.ItemsSource = profiles;
            ProfileFilterCombo.SelectedItem = previous != null && profiles.Contains(previous) ? previous : "(Tất cả)";
        }
        finally
        {
            _isLoadingFilters = false;
        }

        ReloadList();
    }

    private void ReloadList()
    {
        if (!IsLoaded || _isLoadingFilters)
            return;

        string? lang = (LanguageFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        string? statusTag = (StatusFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        VocabStatus? status = int.TryParse(statusTag, out int sVal) ? (VocabStatus)sVal : null;
        string? profile = ProfileFilterCombo.SelectedItem as string;
        if (profile == "(Tất cả)") profile = null;

        _currentItems = LearningBridge.Instance.Vocab
            .SearchVocab(SearchBox.Text, lang, status, profile)
            .ToList();

        VocabDataGrid.ItemsSource = _currentItems.Select(v => new VocabRow(
            v,
            v.LanguageCode.ToUpperInvariant(),
            v.Lemma,
            v.Reading,
            v.MeaningShort,
            FormatStatus(v.Status),
            v.EncounterCount,
            string.IsNullOrWhiteSpace(v.RstProfileName) ? "default" : v.RstProfileName)).ToList();

        FooterStatusText.Text = $"Hiển thị {_currentItems.Count} từ vựng.";
    }

    private void FilterChanged(object sender, EventArgs e) => ReloadList();

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => ReloadProfilesAndList();

    private void VocabDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VocabDataGrid.SelectedItem is not VocabRow row)
        {
            _selectedItem = null;
            DetailPanel.IsEnabled = false;
            return;
        }

        _selectedItem = row.Record;
        DetailPanel.IsEnabled = true;

        DetailWordHeader.Text = string.IsNullOrWhiteSpace(_selectedItem.Reading)
            ? _selectedItem.Lemma
            : $"{_selectedItem.Lemma}  [{_selectedItem.Reading}]";
        DetailWordMeta.Text =
            $"Ngôn ngữ: {_selectedItem.LanguageCode.ToUpperInvariant()} | Dạng gặp: {_selectedItem.Surface} | " +
            $"Gặp {_selectedItem.EncounterCount} lần | Hồ sơ: {(string.IsNullOrWhiteSpace(_selectedItem.RstProfileName) ? "default" : _selectedItem.RstProfileName)}";

        EditMeaningBox.Text = _selectedItem.MeaningShort;
        EditContextMeaningBox.Text = _selectedItem.ContextMeaning;
        EditNotesBox.Text = _selectedItem.Notes;

        foreach (ComboBoxItem item in EditStatusCombo.Items)
        {
            if (item.Tag?.ToString() == ((int)_selectedItem.Status).ToString())
            {
                EditStatusCombo.SelectedItem = item;
                break;
            }
        }

        var sb = new StringBuilder();
        if (_selectedItem.Encounters.Count == 0 && !string.IsNullOrWhiteSpace(_selectedItem.ExampleSource))
        {
            sb.AppendLine($"• {_selectedItem.ExampleSource}");
            if (!string.IsNullOrWhiteSpace(_selectedItem.ExampleTranslation))
                sb.AppendLine($"  → {_selectedItem.ExampleTranslation}");
        }
        else
        {
            foreach (var enc in _selectedItem.Encounters)
            {
                sb.AppendLine($"• [{enc.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}] {enc.SourceSentence}");
                if (!string.IsNullOrWhiteSpace(enc.TranslatedSentence))
                    sb.AppendLine($"  → {enc.TranslatedSentence}");
            }
        }
        EncountersListText.Text = sb.Length > 0 ? sb.ToString().TrimEnd() : "(Chưa có câu ngữ cảnh)";
    }

    private void SaveEditButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null)
            return;

        string? statusTag = (EditStatusCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        VocabStatus newStatus = int.TryParse(statusTag, out int sVal) ? (VocabStatus)sVal : _selectedItem.Status;

        LearningBridge.Instance.Vocab.UpdateVocabDetails(
            _selectedItem.Id,
            EditMeaningBox.Text,
            EditContextMeaningBox.Text,
            EditNotesBox.Text,
            newStatus);

        if (newStatus == VocabStatus.Learning)
        {
            LearningBridge.Instance.Flashcards.EnsureCardForVocab(_selectedItem.Id);
        }

        ReloadList();
        FooterStatusText.Text = $"Đã lưu thay đổi cho '{_selectedItem.Lemma}'.";
    }

    private void DeleteWordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null)
            return;

        var confirm = MessageBox.Show(
            $"Bạn chắc chắn muốn xoá từ '{_selectedItem.Lemma}' (kèm thẻ ôn tập và lịch sử gặp)?",
            "Xác nhận xoá từ vựng",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        LearningBridge.Instance.Vocab.DeleteVocab(_selectedItem.Id);
        _selectedItem = null;
        DetailPanel.IsEnabled = false;
        ReloadProfilesAndList();
        FooterStatusText.Text = "Đã xoá từ vựng.";
    }

    private async void SpeakWordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null)
            return;

        await SpeakViaConfiguredTtsAsync(_selectedItem.Lemma);
    }

    private async void SpeakSentenceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null)
            return;

        string sentence = _selectedItem.Encounters.Count > 0
            ? _selectedItem.Encounters[^1].SourceSentence
            : _selectedItem.ExampleSource;
        if (string.IsNullOrWhiteSpace(sentence))
            sentence = _selectedItem.Lemma;

        await SpeakViaConfiguredTtsAsync(sentence);
    }

    private async Task SpeakViaConfiguredTtsAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        try
        {
            string ttsService = ConfigManager.Instance.GetTtsService();
            bool ok = ttsService switch
            {
                "ElevenLabs" => await ElevenLabsService.Instance.SpeakText(text),
                "Google Cloud TTS" => await GoogleTTSService.Instance.SpeakText(text),
                "Supertonic" => await SupertonicTTSService.Instance.SpeakText(text),
                _ => await WindowsTTSService.Instance.SpeakText(text)
            };

            FooterStatusText.Text = ok
                ? $"Đã phát âm qua {ttsService}."
                : $"Không phát âm được qua {ttsService} (kiểm tra cấu hình TTS trong Settings).";
        }
        catch (Exception ex)
        {
            LearningBridge.Instance.Logger.Error("vocab_tts_failed", ex.GetType().Name);
            FooterStatusText.Text = "Lỗi phát âm TTS.";
        }
    }

    private void ExportCsvButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentItems.Count == 0)
        {
            MessageBox.Show("Không có từ vựng nào trong bộ lọc hiện tại để xuất.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Xuất danh sách từ vựng ra CSV",
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"rst_vocab_{DateTime.Now:yyyyMMdd}.csv"
        };

        if (dlg.ShowDialog(this) != true)
            return;

        using var writer = new StreamWriter(dlg.FileName, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        VocabExporter.ExportCsv(_currentItems, writer);
        LearningBridge.Instance.Logger.Info("vocab_export_csv", itemCount: _currentItems.Count);
        FooterStatusText.Text = $"Đã xuất {_currentItems.Count} từ ra CSV.";
    }

    private void ExportAnkiButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentItems.Count == 0)
        {
            MessageBox.Show("Không có từ vựng nào trong bộ lọc hiện tại để xuất.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Xuất từ vựng cho Anki (.tsv)",
            Filter = "Anki TSV files (*.tsv)|*.tsv|Text files (*.txt)|*.txt",
            FileName = $"rst_anki_{DateTime.Now:yyyyMMdd}.tsv"
        };

        if (dlg.ShowDialog(this) != true)
            return;

        using var writer = new StreamWriter(dlg.FileName, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        VocabExporter.ExportAnkiTsv(_currentItems, writer);
        LearningBridge.Instance.Logger.Info("vocab_export_anki", itemCount: _currentItems.Count);
        FooterStatusText.Text = $"Đã xuất {_currentItems.Count} thẻ Anki (.tsv).";

        MessageBox.Show(
            $"Đã xuất thành công {_currentItems.Count} thẻ.\n\n{VocabExporter.AnkiImportGuideVi}",
            "Xuất Anki thành công",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private static string FormatStatus(VocabStatus status) => status switch
    {
        VocabStatus.Learning => "Đang học",
        VocabStatus.Known => "Đã biết",
        VocabStatus.Ignored => "Bỏ qua",
        _ => "Chưa biết"
    };
}
