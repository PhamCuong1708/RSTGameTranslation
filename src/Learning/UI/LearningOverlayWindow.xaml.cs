using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RSTGameTranslation.Learning.Bridge;
using RSTGameTranslation.Learning.Core.Context;
using RSTGameTranslation.Learning.Core.Dictionary;
using RSTGameTranslation.Learning.Core.Models;
using RSTGameTranslation.Learning.Core.Tokenization;
using RSTGameTranslation.Learning.Core.Vocab;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace RSTGameTranslation.Learning.UI;

/// <summary>
/// Interactive Learning Mode window opened with Ctrl+Alt+H and dismissed locally via Esc.
/// Freezes the latest LearningSnapshot, renders clickable color-coded tokens, performs
/// 100% offline dictionary lookup, and only invokes AI explanation on explicit button click.
/// </summary>
public partial class LearningOverlayWindow : Window
{
    private static readonly SolidColorBrush UnknownBg = new(Color.FromRgb(0xDC, 0xEE, 0xFF));
    private static readonly SolidColorBrush UnknownBorder = new(Color.FromRgb(0x3B, 0x82, 0xF6));
    private static readonly SolidColorBrush UnknownFg = new(Color.FromRgb(0x1D, 0x4E, 0xD8));

    private static readonly SolidColorBrush LearningBg = new(Color.FromRgb(0xFE, 0xF3, 0xC7));
    private static readonly SolidColorBrush LearningBorder = new(Color.FromRgb(0xD9, 0x77, 0x06));
    private static readonly SolidColorBrush LearningFg = new(Color.FromRgb(0xB4, 0x53, 0x09));

    private readonly LearningSnapshot? _snapshot;
    private readonly string _languageCode;
    private readonly List<(SnapshotTextBlock Block, IReadOnlyList<TokenInfo> Tokens)> _tokenizedBlocks = new();

    private SnapshotTextBlock? _selectedBlock;
    private TokenInfo? _selectedToken;
    private DictionaryLookupResult? _selectedLookup;

    public LearningOverlayWindow(LearningSnapshot? snapshot)
    {
        InitializeComponent();
        _snapshot = snapshot;

        var bridge = LearningBridge.Instance;
        bridge.Initialize();

        string sampleText = snapshot != null && snapshot.Blocks.Count > 0
            ? string.Join(" ", snapshot.Blocks.Select(b => b.SourceText))
            : string.Empty;
        _languageCode = TokenizerRegistry.NormalizeLanguageCode(snapshot?.SourceLanguage, sampleText);

        RenderSnapshot();
        bridge.Logger.Info("learning_overlay_opened", engine: _languageCode, itemCount: snapshot?.Blocks.Count ?? 0);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Esc is handled strictly locally inside Learning Mode so games are never affected.
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void RenderSnapshot()
    {
        if (_snapshot == null || _snapshot.Blocks.Count == 0)
        {
            EmptySnapshotText.Visibility = Visibility.Visible;
            CoverageSummaryText.Text = "Độ phủ từ vựng khung hình: chưa có dữ liệu OCR.";
            return;
        }

        SnapshotMetaText.Text =
            $"Ngôn ngữ: {_languageCode.ToUpperInvariant()} | Khối chữ: {_snapshot.Blocks.Count} | " +
            $"Hồ sơ: {(string.IsNullOrWhiteSpace(_snapshot.ActiveProfileName) ? "default" : _snapshot.ActiveProfileName)} | " +
            $"Chụp lúc: {_snapshot.CapturedAtUtc.ToLocalTime():HH:mm:ss}";

        if (_snapshot.CapturedFramePngBytes is { Length: > 0 } pngBytes)
        {
            try
            {
                using var ms = new MemoryStream(pngBytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                FrozenFrameImage.Source = bmp;
                ScreenshotBorder.Visibility = Visibility.Visible;
            }
            catch
            {
                ScreenshotBorder.Visibility = Visibility.Collapsed;
            }
        }

        var tokenizer = LearningBridge.Instance.Tokenizers.Resolve(_languageCode);
        _tokenizedBlocks.Clear();
        foreach (var block in _snapshot.Blocks)
        {
            var tokens = tokenizer.Tokenize(block.SourceText);
            _tokenizedBlocks.Add((block, tokens));
        }

        RebuildTokenChipsAndCoverage();
    }

    private void RebuildTokenChipsAndCoverage()
    {
        BlocksContainer.Children.Clear();
        var allTokens = _tokenizedBlocks.SelectMany(x => x.Tokens).ToList();
        var contentLemmas = allTokens.Where(t => t.IsContentWord).Select(t => t.Lemma).ToList();
        var statusMap = LearningBridge.Instance.Vocab.GetStatusesForLemmas(_languageCode, contentLemmas);

        var coverage = TokenizerRegistry.CalculateCoverage(allTokens, statusMap);
        CoverageSummaryText.Text =
            $"Độ phủ từ vựng: Đã biết {coverage.KnownCoveragePercent:0.#}% ({coverage.KnownCount}/{coverage.TotalContentTokens}) | " +
            $"Đang học: {coverage.LearningCount} | Chưa biết: {coverage.UnknownCount}" +
            (coverage.IgnoredCount > 0 ? $" | Bỏ qua: {coverage.IgnoredCount}" : string.Empty);

        foreach (var (block, tokens) in _tokenizedBlocks)
        {
            var card = new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("SurfaceBrush"),
                BorderBrush = (System.Windows.Media.Brush)FindResource("BorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 10)
            };

            var stack = new StackPanel();
            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };

            foreach (var token in tokens)
            {
                if (!token.IsContentWord)
                {
                    wrap.Children.Add(new TextBlock
                    {
                        Text = token.Surface,
                        VerticalAlignment = VerticalAlignment.Center,
                        FontSize = 15,
                        Margin = new Thickness(1, 2, 3, 2)
                    });
                    continue;
                }

                string key = _languageCode == "en" ? token.Lemma.ToLowerInvariant() : token.Lemma;
                VocabStatus status = statusMap.TryGetValue(key, out var s) ? s : VocabStatus.Unknown;

                var chip = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 2, 6, 2),
                    Margin = new Thickness(0, 2, 4, 2),
                    Cursor = Cursors.Hand,
                    BorderThickness = new Thickness(1)
                };

                var label = new TextBlock
                {
                    Text = token.Surface,
                    FontSize = 15
                };

                ApplyStatusColors(chip, label, status);
                chip.Child = label;
                chip.MouseLeftButtonUp += (_, _) => SelectToken(block, token);
                wrap.Children.Add(chip);
            }

            stack.Children.Add(wrap);

            if (!string.IsNullOrWhiteSpace(block.TranslatedText))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = block.TranslatedText,
                    FontSize = 13,
                    Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            card.Child = stack;
            BlocksContainer.Children.Add(card);
        }
    }

    private void ApplyStatusColors(Border chip, TextBlock label, VocabStatus status)
    {
        switch (status)
        {
            case VocabStatus.Unknown:
                chip.Background = UnknownBg;
                chip.BorderBrush = UnknownBorder;
                label.Foreground = UnknownFg;
                break;
            case VocabStatus.Learning:
                chip.Background = LearningBg;
                chip.BorderBrush = LearningBorder;
                label.Foreground = LearningFg;
                break;
            default: // Known or Ignored: unhighlighted
                chip.Background = Brushes.Transparent;
                chip.BorderBrush = Brushes.Transparent;
                label.Foreground = (System.Windows.Media.Brush)FindResource("TextBrush");
                break;
        }
    }

    private void SelectToken(SnapshotTextBlock block, TokenInfo token)
    {
        _selectedBlock = block;
        _selectedToken = token;

        var bridge = LearningBridge.Instance;
        _selectedLookup = bridge.Dictionary.Lookup(_languageCode, token.Lemma, token.Surface);
        var existingVocab = bridge.Vocab.FindByLanguageAndLemma(_languageCode, token.Lemma);

        SelectedWordHeader.Text = string.Equals(token.Surface, token.Lemma, StringComparison.Ordinal)
            ? token.Surface
            : $"{token.Surface}  →  {token.Lemma}";

        var metaParts = new List<string> { $"Lemma: {token.Lemma}" };
        if (!string.IsNullOrWhiteSpace(token.Reading))
            metaParts.Add($"Cách đọc: {token.Reading}");
        if (!string.IsNullOrWhiteSpace(token.PartOfSpeech))
            metaParts.Add($"Từ loại: {token.PartOfSpeech}");
        if (existingVocab != null)
            metaParts.Add($"Trạng thái: {FormatStatus(existingVocab.Status)} (gặp {existingVocab.EncounterCount} lần)");
        SelectedWordMeta.Text = string.Join("  |  ", metaParts);

        WordActionPanel.Visibility = Visibility.Visible;
        AiExplainSection.Visibility = Visibility.Visible;

        // Offline dictionary meanings
        if (!_selectedLookup.IsDictionaryInstalled)
        {
            OfflineMeaningText.Text =
                "Chưa cài từ điển offline cho ngôn ngữ này. Bấm 'Từ điển Offline...' ở góc trên để tải/nhập 1 lần.";
        }
        else if (_selectedLookup.Entries.Count == 0)
        {
            OfflineMeaningText.Text = $"Không tìm thấy mục từ '{token.Lemma}' trong từ điển offline đã cài.";
        }
        else
        {
            var sb = new StringBuilder();
            foreach (var entry in _selectedLookup.Entries)
            {
                string readPart = string.IsNullOrWhiteSpace(entry.Reading) ? "" : $" [{entry.Reading}]";
                string posPart = string.IsNullOrWhiteSpace(entry.PartOfSpeech) ? "" : $" ({entry.PartOfSpeech})";
                sb.AppendLine($"• [{entry.SourcePack}] {entry.Headword}{readPart}{posPart}");
                sb.AppendLine($"  {entry.MeaningPrimary}");
                if (!string.IsNullOrWhiteSpace(entry.MeaningSecondary))
                    sb.AppendLine($"  VD: {entry.MeaningSecondary}");
            }
            OfflineMeaningText.Text = sb.ToString().TrimEnd();
        }

        // Kanji breakdown
        if (_selectedLookup.KanjiBreakdown.Count > 0)
        {
            var ksb = new StringBuilder();
            foreach (var k in _selectedLookup.KanjiBreakdown)
            {
                string jlpt = k.JlptLevel.HasValue ? $" | JLPT N{k.JlptLevel}" : "";
                string strokes = k.StrokeCount.HasValue ? $" | {k.StrokeCount} nét" : "";
                ksb.AppendLine($"{k.Literal}{jlpt}{strokes}: {k.MeaningsEn}");
                if (!string.IsNullOrWhiteSpace(k.Onyomi) || !string.IsNullOrWhiteSpace(k.Kunyomi))
                    ksb.AppendLine($"  On: {k.Onyomi}  |  Kun: {k.Kunyomi}");
            }
            KanjiBreakdownText.Text = ksb.ToString().TrimEnd();
            KanjiSection.Visibility = Visibility.Visible;
        }
        else
        {
            KanjiSection.Visibility = Visibility.Collapsed;
        }

        // Saved context meaning / prior encounters
        if (existingVocab != null && (!string.IsNullOrWhiteSpace(existingVocab.ContextMeaning) || existingVocab.Encounters.Count > 0))
        {
            var csb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(existingVocab.ContextMeaning))
                csb.AppendLine($"Nghĩa ngữ cảnh: {existingVocab.ContextMeaning}");
            foreach (var enc in existingVocab.Encounters.TakeLast(3))
            {
                csb.AppendLine($"• {enc.SourceSentence}");
                if (!string.IsNullOrWhiteSpace(enc.TranslatedSentence))
                    csb.AppendLine($"  → {enc.TranslatedSentence}");
            }
            SavedContextText.Text = csb.ToString().TrimEnd();
            SavedContextSection.Visibility = Visibility.Visible;
        }
        else
        {
            SavedContextSection.Visibility = Visibility.Collapsed;
        }

        // Existing AI explanation (if previously requested)
        if (existingVocab != null && !string.IsNullOrWhiteSpace(existingVocab.AiExplanation))
        {
            AiSourceBadgeText.Text = $"[Nguồn: AI - {(string.IsNullOrWhiteSpace(existingVocab.AiProvider) ? "LLM" : existingVocab.AiProvider)}]";
            AiExplanationText.Text = existingVocab.AiExplanation;
            AiExplanationBorder.Visibility = Visibility.Visible;
        }
        else
        {
            AiExplanationBorder.Visibility = Visibility.Collapsed;
        }
    }

    private void SaveLearningButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedToken == null || _selectedBlock == null)
            return;

        var bridge = LearningBridge.Instance;
        string cropFile = MediaCropStore.SaveBlockCrop(
            _snapshot?.CapturedFramePngBytes,
            _selectedBlock.BoundsPixel,
            bridge.Paths.MediaDirectory);

        string shortMeaning = _selectedLookup?.Entries.FirstOrDefault()?.MeaningPrimary ?? string.Empty;
        long? storyProfileId = null;
        try
        {
            storyProfileId = bridge.GetActiveStoryBundle().Profile.Id;
        }
        catch { }

        var saved = bridge.Vocab.SaveOrIncrementEncounter(new SaveVocabRequest(
            LanguageCode: _languageCode,
            Surface: _selectedToken.Surface,
            Lemma: _selectedToken.Lemma,
            Reading: _selectedToken.Reading,
            PartOfSpeech: _selectedToken.PartOfSpeech,
            MeaningShort: shortMeaning,
            SourceSentence: _selectedBlock.SourceText,
            TranslatedSentence: _selectedBlock.TranslatedText,
            ImageFilename: cropFile,
            StoryProfileId: storyProfileId,
            RstProfileName: _snapshot?.ActiveProfileName ?? string.Empty,
            Status: VocabStatus.Learning));

        bridge.Logger.Info("vocab_saved", engine: _languageCode, itemCount: saved.EncounterCount);
        RebuildTokenChipsAndCoverage();
        SelectToken(_selectedBlock, _selectedToken);
        FooterStatusText.Text = $"Đã lưu '{saved.Lemma}' (số lần gặp: {saved.EncounterCount}).";
    }

    private void MarkKnownButton_Click(object sender, RoutedEventArgs e) => UpdateSelectedStatus(VocabStatus.Known);

    private void MarkIgnoredButton_Click(object sender, RoutedEventArgs e) => UpdateSelectedStatus(VocabStatus.Ignored);

    private void UpdateSelectedStatus(VocabStatus status)
    {
        if (_selectedToken == null || _selectedBlock == null)
            return;

        LearningBridge.Instance.Vocab.SetStatus(
            _languageCode,
            _selectedToken.Lemma,
            status,
            _selectedToken.Surface,
            _selectedToken.Reading,
            _selectedToken.PartOfSpeech);

        RebuildTokenChipsAndCoverage();
        SelectToken(_selectedBlock, _selectedToken);
        FooterStatusText.Text = $"Đã đánh dấu '{_selectedToken.Lemma}' là {FormatStatus(status)}.";
    }

    private async void AskAiExplainButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedToken == null || _selectedBlock == null)
            return;

        string serviceName = ConfigManager.Instance.GetCurrentTranslationService();
        if (!ProviderCapabilityCatalog.SupportsPronounConsistency(serviceName))
        {
            AiSourceBadgeText.Text = "[Không khả dụng trên bộ dịch Nhóm B]";
            AiExplanationText.Text = $"Engine '{serviceName}' không hỗ trợ giải thích ngữ cảnh AI. Hãy chọn Gemini, Groq, ChatGPT, Mistral, Ollama, LM Studio hoặc Custom API.";
            AiExplanationBorder.Visibility = Visibility.Visible;
            return;
        }

        AskAiExplainButton.IsEnabled = false;
        FooterStatusText.Text = $"Đang hỏi AI ({serviceName}) giải thích từ trong ngữ cảnh...";

        try
        {
            string prompt =
                "You are a concise language tutor. Explain the target word in the given sentence in Vietnamese (max 4 bullet points: contextual meaning, nuance/grammar role, base form). " +
                "Return ONLY JSON: {\"text_blocks\":[{\"id\":\"explain\",\"text\":\"<Vietnamese explanation>\"}]}.";

            var payload = new
            {
                source_language = _languageCode,
                target_language = "Vietnamese",
                text_blocks = new[]
                {
                    new
                    {
                        id = "explain",
                        text = $"Word: {_selectedToken.Surface} (lemma: {_selectedToken.Lemma})\nSentence: {_selectedBlock.SourceText}\nTranslation: {_selectedBlock.TranslatedText}"
                    }
                }
            };
            string jsonData = JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });

            // Routed through TranslationServiceFactory -> BudgetGuardedTranslationService -> ApiBudgetGuard
            ITranslationService service = TranslationServiceFactory.CreateService(serviceName);
            string? rawResponse = await service.TranslateAsync(jsonData, prompt);

            if (string.IsNullOrEmpty(rawResponse))
            {
                AiSourceBadgeText.Text = $"[Nguồn: AI - {serviceName}]";
                AiExplanationText.Text = "Không nhận được phản hồi AI (có thể đã chạm hạn mức ngày của ApiBudgetGuard hoặc lỗi kết nối).";
                AiExplanationBorder.Visibility = Visibility.Visible;
                FooterStatusText.Text = "Yêu cầu AI không thành công hoặc bị ApiBudgetGuard chặn.";
                return;
            }

            var parsed = RetranslationWorkflow.ParseTranslationsById(rawResponse);
            string explanation = parsed.TryGetValue("explain", out string? text) && !string.IsNullOrWhiteSpace(text)
                ? text.Trim()
                : "Không phân tích được phản hồi giải thích từ AI.";

            AiSourceBadgeText.Text = $"[Nguồn: AI - {serviceName}]";
            AiExplanationText.Text = explanation;
            AiExplanationBorder.Visibility = Visibility.Visible;

            // Persist AI explanation if the word is already in vocab_items
            LearningBridge.Instance.Vocab.SaveAiExplanation(_languageCode, _selectedToken.Lemma, explanation, serviceName);
            LearningBridge.Instance.Logger.Info("ai_word_explained", engine: serviceName);
            FooterStatusText.Text = $"Đã nhận giải thích từ AI ({serviceName}).";
        }
        finally
        {
            AskAiExplainButton.IsEnabled = true;
        }
    }

    private void OpenDictionaryManagerButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new DictionaryManagerWindow { Owner = this };
        dlg.ShowDialog();
        if (_selectedBlock != null && _selectedToken != null)
        {
            SelectToken(_selectedBlock, _selectedToken);
        }
    }

    private static string FormatStatus(VocabStatus status) => status switch
    {
        VocabStatus.Learning => "Đang học",
        VocabStatus.Known => "Đã biết",
        VocabStatus.Ignored => "Bỏ qua",
        _ => "Chưa biết"
    };
}
