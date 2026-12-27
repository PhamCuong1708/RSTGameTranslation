using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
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

    private void SetBusy(bool busy)
    {
        DownloadAllButton.IsEnabled = !busy;
        DownloadPackButton.IsEnabled = !busy;
        ImportLocalFileButton.IsEnabled = !busy;
        InstallProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void DownloadAllButton_Click(object sender, RoutedEventArgs e)
    {
        var statuses = LearningBridge.Instance.Dictionary.GetInstalledPackStatuses();
        var pending = statuses.Where(s => !s.IsInstalled).Select(s => s.Pack).ToList();
        if (pending.Count == 0)
        {
            pending = DictionaryCatalog.AllPacks.ToList();
        }

        double totalDownloadMb = pending.Sum(p => p.EstimatedDownloadMb);
        double totalDiskMb = pending.Sum(p => p.EstimatedDiskMb);
        string packList = string.Join("\n", pending.Select(p => $"• {p.DisplayName} (~{p.EstimatedDownloadMb:0.#} MB, {p.LicenseName})"));

        var confirm = MessageBox.Show(
            $"Xác nhận tải, tự giải nén và nạp {pending.Count} gói từ điển offline:\n\n" +
            $"{packList}\n\n" +
            $"Tổng dung lượng tải: ~{totalDownloadMb:0.#} MB (trên đĩa: ~{totalDiskMb:0.#} MB).\n" +
            "Chỉ tải 1 lần, lưu cục bộ tại %AppData%, tra cứu hoàn toàn offline ngay sau khi nạp xong.",
            "Cài đặt Từ điển Offline",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        SetBusy(true);
        InstallProgressBar.IsIndeterminate = false;
        InstallProgressBar.Value = 0;

        int succeeded = 0;
        var failed = new List<string>();

        try
        {
            for (int i = 0; i < pending.Count; i++)
            {
                var pack = pending[i];
                int stepIdx = i + 1;
                InstallProgressBar.Value = (i * 100.0) / pending.Count;
                var progress = new Progress<string>(msg => StatusText.Text = $"[{stepIdx}/{pending.Count}] {msg}");

                try
                {
                    int imported = await LearningBridge.Instance.DictionaryImporter.DownloadAndImportPackAsync(pack.Id, progress);
                    succeeded++;
                    RefreshPacks();
                    StatusText.Text = $"[{stepIdx}/{pending.Count}] Đã nạp {imported:N0} mục cho {pack.DisplayName}.";
                }
                catch (Exception ex)
                {
                    LearningBridge.Instance.Logger.Error("dict_download_failed", ex.GetType().Name, engine: pack.Id);
                    failed.Add($"{pack.DisplayName}: {ex.Message}");
                    StatusText.Text = $"[{stepIdx}/{pending.Count}] Lỗi {pack.DisplayName}: {ex.Message}";
                }
            }

            InstallProgressBar.Value = 100;
            RefreshPacks();

            if (failed.Count == 0)
            {
                StatusText.Text = $"Hoàn tất! Đã cài xong {succeeded}/{pending.Count} gói từ điển offline — dùng ngay không cần khởi động lại app.";
            }
            else
            {
                StatusText.Text = $"Xong {succeeded}/{pending.Count} gói. Lỗi {failed.Count} gói (có thể bấm lại để thử lại): " + string.Join(" | ", failed);
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void DownloadPackButton_Click(object sender, RoutedEventArgs e)
    {
        if (PacksDataGrid.SelectedItem is not PackRow row)
        {
            MessageBox.Show("Vui lòng chọn một gói từ điển trước.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var pack = row.Pack;
        var confirm = MessageBox.Show(
            $"Xác nhận tải, tự giải nén và nạp gói từ điển offline:\n\n" +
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

        SetBusy(true);
        InstallProgressBar.IsIndeterminate = true;
        var progress = new Progress<string>(msg => StatusText.Text = msg);

        try
        {
            int imported = await LearningBridge.Instance.DictionaryImporter.DownloadAndImportPackAsync(pack.Id, progress);
            RefreshPacks();
            StatusText.Text = $"Hoàn tất! Đã nạp {imported:N0} mục cho '{pack.DisplayName}' — tra cứu offline ngay lập tức.";
        }
        catch (Exception ex)
        {
            LearningBridge.Instance.Logger.Error("dict_download_failed", ex.GetType().Name, engine: pack.Id);
            StatusText.Text = $"Lỗi tải/nạp '{pack.DisplayName}' (kiểm tra mạng rồi bấm thử lại): {ex.Message}";
        }
        finally
        {
            InstallProgressBar.IsIndeterminate = false;
            SetBusy(false);
        }
    }

    private async void ImportLocalFileButton_Click(object sender, RoutedEventArgs e)
    {
        if (PacksDataGrid.SelectedItem is not PackRow row)
        {
            MessageBox.Show("Vui lòng chọn gói từ điển tương ứng trước khi nhập file.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"Chọn file từ điển cho {row.DisplayName}",
            Filter = "Dictionary files (*.xml;*.gz;*.tar.xz;*.zip;*.tei;*.tsv;*.txt)|*.xml;*.gz;*.tar.xz;*.zip;*.tei;*.tsv;*.txt|All files (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) != true)
            return;

        SetBusy(true);
        InstallProgressBar.IsIndeterminate = true;
        StatusText.Text = $"Đang giải nén & nạp file cục bộ cho '{row.DisplayName}'...";

        try
        {
            int imported = await Task.Run(() =>
                LearningBridge.Instance.DictionaryImporter.ImportLocalFileOrArchive(row.Pack.Id, dlg.FileName));
            RefreshPacks();
            StatusText.Text = $"Đã nạp {imported:N0} mục từ file cục bộ cho '{row.DisplayName}'.";
        }
        catch (Exception ex)
        {
            LearningBridge.Instance.Logger.Error("dict_import_local_failed", ex.GetType().Name, engine: row.Pack.Id);
            StatusText.Text = $"Lỗi nhập file: {ex.Message}";
        }
        finally
        {
            InstallProgressBar.IsIndeterminate = false;
            SetBusy(false);
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshPacks();
    }
}
