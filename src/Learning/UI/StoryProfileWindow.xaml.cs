using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RSTGameTranslation.Learning.Bridge;
using RSTGameTranslation.Learning.Core.Context;
using RSTGameTranslation.Learning.Core.Models;
using MessageBox = System.Windows.MessageBox;

namespace RSTGameTranslation.Learning.UI;

/// <summary>
/// Manages per-story pronoun rules (directed A->B), characters, editable genre presets,
/// proper-noun glossary, block speaker assignments ("Unknown/Narration" supported),
/// non-destructive translation version history, and instant Fix & Re-translate workflows.
/// </summary>
public partial class StoryProfileWindow : Window
{
    private StoryContextBundle? _bundle;
    private long? _editingCharacterId;

    private sealed record SpeakerChoice(long? CharacterId, string DisplayName);

    private sealed record RelationshipRow(
        long Id,
        long SpeakerId,
        long ListenerId,
        string SpeakerName,
        string ListenerName,
        string SelfPronoun,
        string AddressPronoun,
        string ToneNote);

    private sealed record DialogueBlockRow(
        DialogueBlockRecord Record,
        string SpeakerDisplay,
        string SourceText,
        string LatestTranslation,
        string VersionBadge);

    private sealed record VersionRow(string Header, string TranslatedText);

    public StoryProfileWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += OnClosed;

        GenrePresetComboBox.ItemsSource = GenrePresets.All;
        GenrePresetComboBox.DisplayMemberPath = nameof(GenrePresetDefinition.DisplayName);
        GenrePresetComboBox.SelectedIndex = 0;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ConfigManager.Instance.ProfilesChanged += OnRstProfilesChanged;
        LearningBridge.Instance.SnapshotUpdated += OnSnapshotUpdated;
        ReloadAll();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        ConfigManager.Instance.ProfilesChanged -= OnRstProfilesChanged;
        LearningBridge.Instance.SnapshotUpdated -= OnSnapshotUpdated;
    }

    private void OnRstProfilesChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(ReloadAll);
    }

    private void OnSnapshotUpdated(object? sender, LearningSnapshot snapshot)
    {
        Dispatcher.BeginInvoke(RefreshDialogueTab);
    }

    private void ReloadAll()
    {
        var bridge = LearningBridge.Instance;
        bridge.Initialize();
        _bundle = bridge.GetActiveStoryBundle();

        var p = _bundle.Profile;
        ActiveProfileSubtitleText.Text = $"Liên kết RST Game Profile: {p.RstProfileName} | Phiên bản hồ sơ: v{p.Version}";
        TitleTextBox.Text = p.Title;
        SynopsisTextBox.Text = p.Synopsis;
        DefaultToneTextBox.Text = p.DefaultTone;
        HonorificRulesTextBox.Text = p.HonorificRules;

        var matchingPreset = GenrePresets.All.FirstOrDefault(g =>
            string.Equals(g.Id, p.GenrePreset, StringComparison.OrdinalIgnoreCase));
        if (matchingPreset != null)
        {
            GenrePresetComboBox.SelectedItem = matchingPreset;
        }

        // Group B warning
        string currentService = ConfigManager.Instance.GetCurrentTranslationService();
        if (!ProviderCapabilityCatalog.SupportsPronounConsistency(currentService))
        {
            GroupBWarningText.Text =
                $"Cảnh báo: Bộ dịch hiện tại ({currentService}) thuộc Nhóm B (không hỗ trợ ngữ cảnh/system prompt) — " +
                "hồ sơ xưng hô và tên riêng sẽ KHÔNG được áp dụng. Hãy chuyển sang Gemini, Groq, ChatGPT, Mistral, Ollama, LM Studio hoặc Custom API.";
            GroupBWarningBanner.Visibility = Visibility.Visible;
        }
        else
        {
            GroupBWarningBanner.Visibility = Visibility.Collapsed;
        }

        // Characters
        CharactersDataGrid.ItemsSource = _bundle.Characters;
        RelSpeakerComboBox.ItemsSource = _bundle.Characters;
        RelListenerComboBox.ItemsSource = _bundle.Characters;

        // Relationships
        var charNames = _bundle.Characters.ToDictionary(c => c.Id, c => c.CanonicalName);
        RelationshipsDataGrid.ItemsSource = _bundle.Relationships
            .Select(r => new RelationshipRow(
                r.Id,
                r.SpeakerId,
                r.ListenerId,
                charNames.GetValueOrDefault(r.SpeakerId, $"#{r.SpeakerId}"),
                charNames.GetValueOrDefault(r.ListenerId, $"#{r.ListenerId}"),
                r.SelfPronoun,
                r.AddressPronoun,
                r.ToneNote))
            .ToList();

        // Glossary
        GlossaryDataGrid.ItemsSource = _bundle.GlossaryTerms;

        // Speaker dropdown choices (including "Unknown / Narration")
        var speakerChoices = new List<SpeakerChoice>
        {
            new(null, "Không rõ / Dẫn truyện")
        };
        speakerChoices.AddRange(_bundle.Characters.Select(c => new SpeakerChoice(c.Id, c.CanonicalName)));
        BlockSpeakerComboBox.ItemsSource = speakerChoices;
        BlockSpeakerComboBox.SelectedIndex = 0;

        var listenerChoices = new List<SpeakerChoice>
        {
            new(null, "(Không chỉ định)")
        };
        listenerChoices.AddRange(_bundle.Characters.Select(c => new SpeakerChoice(c.Id, c.CanonicalName)));
        BlockListenerComboBox.ItemsSource = listenerChoices;
        BlockListenerComboBox.SelectedIndex = 0;

        RefreshDialogueTab();
    }

    private void RefreshDialogueTab()
    {
        if (_bundle == null)
            return;

        var bridge = LearningBridge.Instance;
        var blocks = bridge.StoryContext.GetSessionDialogueBlocks(bridge.CurrentSessionId, _bundle.Profile.Id);
        var charNames = _bundle.Characters.ToDictionary(c => c.Id, c => c.CanonicalName);

        var rows = blocks.Select(b => new DialogueBlockRow(
            b,
            b.SpeakerCharacterId.HasValue && charNames.TryGetValue(b.SpeakerCharacterId.Value, out string? name)
                ? name
                : "Không rõ / Dẫn truyện",
            b.SourceText,
            b.LatestTranslation,
            $"v{b.LatestVersionNumber} ({b.Versions.Count})")).ToList();

        DialogueBlocksDataGrid.ItemsSource = rows;

        // Update cost estimates for current frame and full session
        string currentService = ConfigManager.Instance.GetCurrentTranslationService();
        string basePrompt = ConfigManager.Instance.GetLlmPrompt();
        var currentFrameBlocks = GetCurrentFrameDialogueBlocks(blocks);

        var frameEst = bridge.Retranslation.EstimateCost(currentService, _bundle.Profile.Id, bridge.CurrentSessionId, basePrompt, currentFrameBlocks);
        var sessionEst = bridge.Retranslation.EstimateCost(currentService, _bundle.Profile.Id, bridge.CurrentSessionId, basePrompt, blocks);

        RetranslateEstimateText.Text =
            $"Ước tính trước khi chạy ({currentService}): " +
            $"Khung hình hiện tại = {frameEst.BlockCount} khối (~{frameEst.EstimatedRequests} lượt gọi, ~{frameEst.EstimatedInputTokens:N0} token) | " +
            $"Cả buổi = {sessionEst.BlockCount} khối (~{sessionEst.EstimatedRequests} lượt gọi, ~{sessionEst.EstimatedInputTokens:N0} token).";
    }

    private static List<DialogueBlockRecord> GetCurrentFrameDialogueBlocks(IReadOnlyList<DialogueBlockRecord> sessionBlocks)
    {
        var snap = LearningBridge.Instance.GetLatestSnapshot();
        if (snap == null || snap.Blocks.Count == 0)
            return new List<DialogueBlockRecord>();

        var keys = new HashSet<string>(
            snap.Blocks.Select(b => LearningBridge.BuildSessionBlockKey(b.SourceText)),
            StringComparer.Ordinal);

        return sessionBlocks.Where(b => keys.Contains(b.BlockKey)).ToList();
    }

    private void ApplyPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bundle == null || GenrePresetComboBox.SelectedItem is not GenrePresetDefinition preset)
            return;

        LearningBridge.Instance.StoryContext.ApplyGenrePreset(_bundle.Profile.Id, preset.Id);
        ReloadAll();
        FooterStatusText.Text = $"Đã áp dụng preset '{preset.DisplayName}' (bạn vẫn có thể chỉnh sửa tự do).";
    }

    private void SaveProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bundle == null)
            return;

        string presetId = (GenrePresetComboBox.SelectedItem as GenrePresetDefinition)?.Id ?? _bundle.Profile.GenrePreset;
        var updated = LearningBridge.Instance.StoryContext.UpdateProfile(
            _bundle.Profile.Id,
            TitleTextBox.Text,
            SynopsisTextBox.Text,
            DefaultToneTextBox.Text,
            presetId,
            HonorificRulesTextBox.Text);

        ReloadAll();
        FooterStatusText.Text = $"Đã lưu hồ sơ (v{updated.Version}). Cache dịch cũ sẽ tự động vô hiệu.";
    }

    private void CharactersDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CharactersDataGrid.SelectedItem is not CharacterProfile c)
            return;

        _editingCharacterId = c.Id;
        CharOriginalNameBox.Text = c.OriginalName;
        CharCanonicalNameBox.Text = c.CanonicalName;
        CharGenderBox.Text = c.Gender;
        CharAgeGroupBox.Text = c.AgeGroup;
        CharSelfPronounBox.Text = c.DefaultSelfPronoun;
        CharSpeechStyleBox.Text = c.SpeechStyle;
        CharAliasesBox.Text = string.Join(", ", c.Aliases);
        CharNotesBox.Text = c.Notes;
    }

    private void ClearCharacterFormButton_Click(object sender, RoutedEventArgs e)
    {
        _editingCharacterId = null;
        CharactersDataGrid.SelectedItem = null;
        CharOriginalNameBox.Text = string.Empty;
        CharCanonicalNameBox.Text = string.Empty;
        CharGenderBox.Text = string.Empty;
        CharAgeGroupBox.Text = string.Empty;
        CharSelfPronounBox.Text = string.Empty;
        CharSpeechStyleBox.Text = string.Empty;
        CharAliasesBox.Text = string.Empty;
        CharNotesBox.Text = string.Empty;
    }

    private void SaveCharacterButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bundle == null)
            return;

        if (string.IsNullOrWhiteSpace(CharCanonicalNameBox.Text))
        {
            MessageBox.Show("Vui lòng nhập Tên dịch chuẩn của nhân vật.", "Thiếu thông tin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string[] aliases = CharAliasesBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries);
        LearningBridge.Instance.StoryContext.UpsertCharacter(
            _bundle.Profile.Id,
            _editingCharacterId,
            CharOriginalNameBox.Text,
            CharCanonicalNameBox.Text,
            aliases,
            CharGenderBox.Text,
            CharAgeGroupBox.Text,
            CharSelfPronounBox.Text,
            CharSpeechStyleBox.Text,
            CharNotesBox.Text);

        ClearCharacterFormButton_Click(sender, e);
        ReloadAll();
        FooterStatusText.Text = "Đã lưu nhân vật & tăng phiên bản hồ sơ.";
    }

    private void DeleteCharacterButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bundle == null || CharactersDataGrid.SelectedItem is not CharacterProfile c)
            return;

        LearningBridge.Instance.StoryContext.DeleteCharacter(_bundle.Profile.Id, c.Id);
        ClearCharacterFormButton_Click(sender, e);
        ReloadAll();
        FooterStatusText.Text = "Đã xoá nhân vật.";
    }

    private void RelationshipsDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_bundle == null || RelationshipsDataGrid.SelectedItem is not RelationshipRow row)
            return;

        RelSpeakerComboBox.SelectedItem = _bundle.Characters.FirstOrDefault(c => c.Id == row.SpeakerId);
        RelListenerComboBox.SelectedItem = _bundle.Characters.FirstOrDefault(c => c.Id == row.ListenerId);
        RelSelfPronounBox.Text = row.SelfPronoun;
        RelAddressPronounBox.Text = row.AddressPronoun;
        RelToneNoteBox.Text = row.ToneNote;
    }

    private void SaveRelationshipButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bundle == null)
            return;

        if (RelSpeakerComboBox.SelectedItem is not CharacterProfile spk ||
            RelListenerComboBox.SelectedItem is not CharacterProfile lst)
        {
            MessageBox.Show("Vui lòng chọn cả Người nói (A) và Người nghe (B).", "Thiếu thông tin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (spk.Id == lst.Id)
        {
            MessageBox.Show("Người nói (A) và Người nghe (B) phải khác nhau.", "Không hợp lệ", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        LearningBridge.Instance.StoryContext.UpsertRelationship(
            _bundle.Profile.Id,
            spk.Id,
            lst.Id,
            RelSelfPronounBox.Text,
            RelAddressPronounBox.Text,
            RelToneNoteBox.Text);

        ReloadAll();
        FooterStatusText.Text = $"Đã lưu quan hệ {spk.CanonicalName} → {lst.CanonicalName} (tăng version hồ sơ).";
    }

    private void DeleteRelationshipButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bundle == null || RelationshipsDataGrid.SelectedItem is not RelationshipRow row)
            return;

        LearningBridge.Instance.StoryContext.DeleteRelationship(_bundle.Profile.Id, row.Id);
        ReloadAll();
        FooterStatusText.Text = "Đã xoá quan hệ xưng hô.";
    }

    private void SaveGlossaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bundle == null)
            return;

        if (string.IsNullOrWhiteSpace(GlossarySourceBox.Text) || string.IsNullOrWhiteSpace(GlossaryTargetBox.Text))
        {
            MessageBox.Show("Vui lòng nhập cả Từ gốc và Bản dịch chuẩn.", "Thiếu thông tin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string category = (GlossaryCategoryComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Name";
        LearningBridge.Instance.StoryContext.UpsertGlossaryTerm(
            _bundle.Profile.Id,
            GlossarySourceBox.Text,
            GlossaryTargetBox.Text,
            category,
            caseSensitive: false,
            notes: GlossaryNotesBox.Text);

        GlossarySourceBox.Text = string.Empty;
        GlossaryTargetBox.Text = string.Empty;
        GlossaryNotesBox.Text = string.Empty;
        ReloadAll();
        FooterStatusText.Text = "Đã lưu thuật ngữ/tên riêng.";
    }

    private void DeleteGlossaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bundle == null || GlossaryDataGrid.SelectedItem is not GlossaryTerm term)
            return;

        LearningBridge.Instance.StoryContext.DeleteGlossaryTerm(_bundle.Profile.Id, term.Id);
        ReloadAll();
        FooterStatusText.Text = "Đã xoá thuật ngữ.";
    }

    private void DialogueBlocksDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DialogueBlocksDataGrid.SelectedItem is not DialogueBlockRow row)
        {
            VersionHistoryListBox.ItemsSource = null;
            return;
        }

        VersionHistoryListBox.ItemsSource = row.Record.Versions
            .OrderByDescending(v => v.VersionNumber)
            .Select(v => new VersionRow(
                $"v{v.VersionNumber} | Hồ sơ v{v.ProfileVersion} | {v.TranslationService} | {v.CreatedAtUtc.ToLocalTime():HH:mm:ss}",
                v.TranslatedText))
            .ToList();

        if (BlockSpeakerComboBox.ItemsSource is IEnumerable<SpeakerChoice> speakers)
        {
            BlockSpeakerComboBox.SelectedItem = speakers.FirstOrDefault(s => s.CharacterId == row.Record.SpeakerCharacterId)
                ?? speakers.FirstOrDefault();
        }

        if (BlockListenerComboBox.ItemsSource is IEnumerable<SpeakerChoice> listeners)
        {
            BlockListenerComboBox.SelectedItem = listeners.FirstOrDefault(s => s.CharacterId == row.Record.ListenerCharacterId)
                ?? listeners.FirstOrDefault();
        }
    }

    private void AssignSpeakerButton_Click(object sender, RoutedEventArgs e)
    {
        if (DialogueBlocksDataGrid.SelectedItem is not DialogueBlockRow row)
            return;

        long? spkId = (BlockSpeakerComboBox.SelectedItem as SpeakerChoice)?.CharacterId;
        long? lstId = (BlockListenerComboBox.SelectedItem as SpeakerChoice)?.CharacterId;

        LearningBridge.Instance.StoryContext.AssignSpeaker(row.Record.Id, spkId, lstId);
        RefreshDialogueTab();
        FooterStatusText.Text = "Đã cập nhật người nói cho khối thoại.";
    }

    private async void RetranslateCurrentFrameButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bundle == null)
            return;

        var bridge = LearningBridge.Instance;
        var allBlocks = bridge.StoryContext.GetSessionDialogueBlocks(bridge.CurrentSessionId, _bundle.Profile.Id);
        var frameBlocks = GetCurrentFrameDialogueBlocks(allBlocks);

        if (frameBlocks.Count == 0)
        {
            // Fallback: re-trigger live overlay translation directly if snapshot exists in Logic
            Logic.Instance.RetryCurrentTranslation();
            FooterStatusText.Text = "Đã gửi yêu cầu dịch lại khung hình hiện tại.";
            return;
        }

        await ExecuteRetranslationAsync(frameBlocks, updateLiveOverlay: true);
    }

    private async void RetranslateSessionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bundle == null)
            return;

        var bridge = LearningBridge.Instance;
        var allBlocks = bridge.StoryContext.GetSessionDialogueBlocks(bridge.CurrentSessionId, _bundle.Profile.Id);
        if (allBlocks.Count == 0)
        {
            MessageBox.Show("Chưa có khối thoại nào trong buổi để dịch lại.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await ExecuteRetranslationAsync(allBlocks, updateLiveOverlay: true);
    }

    private async Task ExecuteRetranslationAsync(IReadOnlyList<DialogueBlockRecord> blocks, bool updateLiveOverlay)
    {
        if (_bundle == null)
            return;

        var bridge = LearningBridge.Instance;
        string serviceName = ConfigManager.Instance.GetCurrentTranslationService();
        string modelName = ConfigManager.Instance.GetCurrentTranslationModel();
        string sourceLang = LanguageCatalog.GetEnglishName(ConfigManager.Instance.GetSourceLanguage());
        string targetLang = LanguageCatalog.GetEnglishName(ConfigManager.Instance.GetTargetLanguage());
        string basePrompt = ConfigManager.Instance.GetLlmPrompt()
            .Replace("source_language", sourceLang)
            .Replace("target_language", targetLang);

        var estimate = bridge.Retranslation.EstimateCost(serviceName, _bundle.Profile.Id, bridge.CurrentSessionId, basePrompt, blocks);

        string warningLine = ProviderCapabilityCatalog.SupportsPronounConsistency(serviceName)
            ? string.Empty
            : $"\n\nCẢNH BÁO: '{serviceName}' KHÔNG hỗ trợ ngữ cảnh — kết quả dịch lại sẽ không đảm bảo nhất quán xưng hô!";

        var confirm = MessageBox.Show(
            $"Xác nhận dịch lại {estimate.BlockCount} khối?\n" +
            $"• Engine: {serviceName} {(string.IsNullOrEmpty(modelName) ? "" : $"({modelName})")}\n" +
            $"• Ước tính: ~{estimate.EstimatedRequests} lượt gọi AI, ~{estimate.EstimatedInputTokens:N0} token đầu vào\n" +
            $"• Bản dịch cũ vẫn được giữ nguyên trong lịch sử phiên bản.{warningLine}",
            "Xác nhận Dịch lại",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        RetranslateCurrentFrameButton.IsEnabled = false;
        RetranslateSessionButton.IsEnabled = false;
        FooterStatusText.Text = $"Đang dịch lại {blocks.Count} khối...";

        try
        {
            // TranslationServiceFactory already wraps metered cloud providers in BudgetGuardedTranslationService
            ITranslationService service = TranslationServiceFactory.CreateService(serviceName);
            var result = await bridge.Retranslation.RetranslateBlocksAsync(
                sessionId: bridge.CurrentSessionId,
                profileId: _bundle.Profile.Id,
                translationService: serviceName,
                translationModel: modelName,
                sourceLanguage: sourceLang,
                targetLanguage: targetLang,
                basePrompt: basePrompt,
                blocks: blocks,
                translateRawJsonAsync: (json, prompt) => service.TranslateAsync(json, prompt),
                enforceBudgetHere: false);

            if (result.BlockedByBudget)
            {
                FooterStatusText.Text = "Bị chặn bởi hạn mức AI trong ngày (ApiBudgetGuard).";
                return;
            }

            if (updateLiveOverlay && result.UpdatedBlocks.Count > 0)
            {
                var byKey = result.UpdatedBlocks.ToDictionary(b => b.BlockKey, b => b.LatestTranslation, StringComparer.Ordinal);
                foreach (var obj in Logic.Instance.GetTextObjects())
                {
                    string key = LearningBridge.BuildSessionBlockKey(obj.Text);
                    if (byKey.TryGetValue(key, out string? newTrans))
                    {
                        obj.TextTranslated = newTrans;
                        obj.UpdateUIElement();
                    }
                }
                MonitorWindow.Instance.RefreshOverlays();
            }

            RefreshDialogueTab();
            FooterStatusText.Text = $"Đã dịch lại xong {result.UpdatedBlocks.Count}/{blocks.Count} khối ({result.RequestsSent} lượt gọi). Bản cũ vẫn được lưu.";
        }
        finally
        {
            RetranslateCurrentFrameButton.IsEnabled = true;
            RetranslateSessionButton.IsEnabled = true;
        }
    }

    private void RefreshDialogueButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshDialogueTab();
        FooterStatusText.Text = "Đã tải lại danh sách khối thoại.";
    }
}
