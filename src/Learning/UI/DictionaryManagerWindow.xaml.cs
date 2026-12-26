using System;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using RSTGameTranslation.Learning.Bridge;
using RSTGameTranslation.Learning.Core.Dictionary;
using MessageBox = System.Windows.MessageBox;

namespace RSTGameTranslation.Learning.UI;

public partial class DictionaryManagerWindow : Window
{
    private sealed record PackRow(
        DictionaryPackInfo Pack,
        string DisplayName,
        string StatusText,
        string SizeText,
        string LicenseName,
        string AttributionText);

    public DictionaryManagerWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => RefreshPacks();
    }

    private void RefreshPacks()
    {
        var statuses = LearningBridge.Instance.Dictionary.GetInstalledPackStatuses();
        PacksDataGrid.ItemsSource = statuses.Select(s => new PackRow(
            s.Pack,
            s.Pack.DisplayName,
            s.IsInstalled ? $"Đã cài ({s.EntryCount:N0} mục)" : "Chưa cài",
            $"~{s.Pack.EstimatedDownloadMb:0.#} MB / ~{s.Pack.EstimatedDiskMb:0.#} MB",
            s.Pack.LicenseName,
            s.Pack.AttributionText)).ToList();
    }

    private async void DownloadPackButton_Click(object sender, RoutedEventArgs e)
    {
        if (PacksDataGrid.SelectedItem is not PackRow row)
        {
            MessageBox.Show("Vui lòng chọn một gói từ điển trước.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var pack = row.Pack;
        if (pack.Id == DictionaryCatalog.FreeDictEnViId)
        {
            MessageBox.Show(
                $"Gói '{pack.DisplayName}' (~{pack.EstimatedDownloadMb:0.#} MB, {pack.LicenseName}) dùng định dạng nén .tar.xz hoặc TSV/TEI XML.\n\n" +
                $"Vui lòng tải từ:\n{pack.DownloadUrl}\n\nGiải nén rồi bấm 'Nhập từ file cục bộ (XML / .gz / TSV)...' để nạp vào SQLite offline.",
                "Hướng dẫn nạp gói Anh–Việt",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"Xác nhận tải và nạp gói từ điển offline:\n\n" +
            $"• Gói: {pack.DisplayName}\n" +
            $"• Dung lượng tải: ~{pack.EstimatedDownloadMb:0.#} MB (sau khi nạp SQLite: ~{pack.EstimatedDiskMb:0.#} MB)\n" +
            $"• Nguồn: {pack.DownloadUrl}\n" +
            $"• Giấy phép: {pack.LicenseName}\n" +
            $"• Ghi công: {pack.AttributionText}\n\n" +
            "Chỉ tải 1 lần và lưu cục bộ trong %AppData%.",
            "Xác nhận tải Từ điển Offline",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        DownloadPackButton.IsEnabled = false;
        ImportLocalFileButton.IsEnabled = false;
        StatusText.Text = $"Đang tải và nạp '{pack.DisplayName}' (~{pack.EstimatedDownloadMb:0.#} MB)...";

        try
        {
            int imported = await LearningBridge.Instance.DictionaryImporter.DownloadAndImportPackAsync(pack.Id);
            RefreshPacks();
            StatusText.Text = $"Hoàn tất! Đã nạp {imported:N0} mục cho '{pack.DisplayName}'.";
        }
        catch (Exception ex)
        {
            LearningBridge.Instance.Logger.Error("dict_download_failed", ex.GetType().Name, engine: pack.Id);
            StatusText.Text = $"Lỗi tải/nạp gói '{pack.DisplayName}': {ex.Message}";
        }
        finally
        {
            DownloadPackButton.IsEnabled = true;
            ImportLocalFileButton.IsEnabled = true;
        }
    }

    private void ImportLocalFileButton_Click(object sender, RoutedEventArgs e)
    {
        if (PacksDataGrid.SelectedItem is not PackRow row)
        {
            MessageBox.Show("Vui lòng chọn gói từ điển tương ứng trước khi nhập file.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"Chọn file từ điển cho {row.DisplayName}",
            Filter = "Dictionary files (*.xml;*.gz;*.tei;*.tsv;*.txt)|*.xml;*.gz;*.tei;*.tsv;*.txt|All files (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) != true)
            return;

        try
        {
            using var fs = File.OpenRead(dlg.FileName);
            bool isGz = dlg.FileName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);
            bool isTsv = dlg.FileName.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase) ||
                         dlg.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

            var importer = LearningBridge.Instance.DictionaryImporter;
            int imported = row.Pack.Id switch
            {
                DictionaryCatalog.JmDictId => importer.ImportJmDictXml(fs, isGzip: isGz),
                DictionaryCatalog.KanjiDic2Id => importer.ImportKanjiDic2Xml(fs, isGzip: isGz),
                DictionaryCatalog.OpenEnglishWordNetId => isTsv
                    ? importer.ImportWordNetTsv(fs)
                    : importer.ImportOpenEnglishWordNetXml(fs, isGzip: isGz),
                DictionaryCatalog.FreeDictEnViId => isTsv
                    ? importer.ImportEnViTsv(fs)
                    : importer.ImportEnViTeiXml(fs),
                _ => 0
            };

            RefreshPacks();
            StatusText.Text = $"Đã nạp {imported:N0} mục từ file cục bộ cho '{row.DisplayName}'.";
        }
        catch (Exception ex)
        {
            LearningBridge.Instance.Logger.Error("dict_import_local_failed", ex.GetType().Name, engine: row.Pack.Id);
            StatusText.Text = $"Lỗi nhập file: {ex.Message}";
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshPacks();
    }
}
