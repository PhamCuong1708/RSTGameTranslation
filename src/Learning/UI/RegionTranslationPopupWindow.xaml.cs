using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RSTGameTranslation.Learning.Bridge;
using RSTGameTranslation.Learning.Core.Dictionary;
using RSTGameTranslation.Learning.Core.Models;
using RSTGameTranslation.Learning.Core.RegionTranslate;
using RSTGameTranslation.Learning.Core.Tokenization;
using RSTGameTranslation.Learning.Core.Vocab;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace RSTGameTranslation.Learning.UI;

/// <summary>
/// Compact non-obscuring side popup shown next to the user's dragged region.
/// Supports single and multi-bubble comic regions: renders numbered bubble cards
/// in reading order, clickable color-coded tokens per bubble, offline dictionary
/// inspector, one-click Save (+ Cloze card + exact bubble crop), manual merge/split
/// with explicit on-demand re-translate (1 request), and closes on Esc or clicking outside.
/// </summary>
public partial class RegionTranslationPopupWindow : Window
{
    private static readonly SolidColorBrush UnknownBg = new(Color.FromRgb(0xDC, 0xEE, 0xFF));
    private static readonly SolidColorBrush UnknownBorder = new(Color.FromRgb(0x3B, 0x82, 0xF6));
    private static readonly SolidColorBrush UnknownFg = new(Color.FromRgb(0x1D, 0x4E, 0xD8));

    private static readonly SolidColorBrush LearningBg = new(Color.FromRgb(0xFE, 0xF3, 0xC7));
    private static readonly SolidColorBrush LearningBorder = new(Color.FromRgb(0xD9, 0x77, 0x06));
    private static readonly SolidColorBrush LearningFg = new(Color.FromRgb(0xB4, 0x53, 0x09));

    private static readonly SolidColorBrush BadgeBg = new(Color.FromRgb(0x25, 0x63, 0xEB));
    private static readonly SolidColorBrush TitleBadgeBg = new(Color.FromRgb(0x7C, 0x3A, 0xED));

    private readonly string _ocrEngine;
    private readonly string _sourceLanguageRaw;
    private readonly string _languageCode;
    private readonly byte[]? _croppedRegionPng;
    private readonly string _activeProfileName;

    private RegionTranslationResult _result;
    private List<TranslatedBubble> _bubbles;
    private int _splitPickerBubbleIndex = -1;
    private bool _hasPendingGroupingEdit;

    private int _selectedBubbleIndex = -1;
    private TokenInfo? _selectedToken;
    private DictionaryLookupResult? _selectedLookup;
    private bool _suppressDeactivateClose;

    public RegionTranslationPopupWindow(
        Rect selectionDipRect,
        string ocrEngine,
        string sourceLanguage,
        RegionTranslationResult result,
        byte[]? croppedRegionPng,
        string activeProfileName)
    {
        InitializeComponent();

        _ocrEngine = ocrEngine;
        _sourceLanguageRaw = sourceLanguage;
        _result = result;
        _croppedRegionPng = croppedRegionPng;
        _activeProfileName = activeProfileName ?? string.Empty;
        _languageCode = TokenizerRegistry.NormalizeLanguageCode(sourceLanguage, result.SourceText);
        _bubbles = BuildInitialBubbleList(result);

        // Position beside the selected region so original text is NEVER obscured
        var workArea = SystemParameters.WorkArea;
        double estHeight = Math.Min(540, Math.Max(280, 170 + _bubbles.Count * 115));
        var placed = RegionPopupPlacer.ComputeSidePopupRect(
            new RectD(selectionDipRect.X, selectionDipRect.Y, selectionDipRect.Width, selectionDipRect.Height),
            popupWidth: Width,
            popupHeight: estHeight,
            workArea: new RectD(workArea.X, workArea.Y, workArea.Width, workArea.Height));
        Left = placed.X;
        Top = placed.Y;

        RenderAll();
    }

    private static List<TranslatedBubble> BuildInitialBubbleList(RegionTranslationResult result)
    {
        if (result.Bubbles != null && result.Bubbles.Count > 0)
            return result.Bubbles.ToList();

        if (!string.IsNullOrWhiteSpace(result.SourceText))
        {
            var single = new SpeechBubble(
                1,
                new[] { new OcrLineBox(result.SourceText, 0, 0, 100, 20) },
                result.SourceText,
                new RectD(0, 0, 100, 20));
            return new List<TranslatedBubble> { new TranslatedBubble(1, single, result.TranslatedText) };
        }

        return new List<TranslatedBubble>();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (!_suppressDeactivateClose && IsLoaded)
        {
            Close();
        }
    }

    private void RenderAll()
    {
        string cacheTag = _result.FromCache ? " [Cache - 0 API]" : string.Empty;
        string modelTag = string.IsNullOrWhiteSpace(_result.EffectiveModel) ? string.Empty : $" ({_result.EffectiveModel})";
        int dialogueCount = _bubbles.Count(b => b.Bubble.Kind != BubbleKind.TitleOrSfx);
        string countTag = dialogueCount > 1 ? $" • {dialogueCount} bong bóng" : string.Empty;
        EngineHeaderText.Text = $"OCR: {_ocrEngine} | Dịch: {_result.EffectiveProvider}{modelTag}{cacheTag}{countTag}";

        if (!string.IsNullOrWhiteSpace(_result.WarningMessage))
        {
            WarningBannerText.Text = _result.WarningMessage;
            WarningBanner.Visibility = Visibility.Visible;
        }
        else
        {
            WarningBanner.Visibility = Visibility.Collapsed;
        }

        RetranslateBanner.Visibility = _hasPendingGroupingEdit ? Visibility.Visible : Visibility.Collapsed;

        if (_result.MultiBubbleParseFallback && !string.IsNullOrWhiteSpace(_result.TranslatedText))
        {
            CombinedFallbackText.Text = _result.TranslatedText;
            CombinedFallbackBorder.Visibility = Visibility.Visible;
        }
        else
        {
            CombinedFallbackBorder.Visibility = Visibility.Collapsed;
        }

        RebuildBubbleCards();
    }

    private void RebuildBubbleCards()
    {
        BubblesStackPanel.Children.Clear();

        if (_bubbles.Count == 0)
        {
            BubblesStackPanel.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(_result.WarningMessage)
                    ? "(Không nhận diện được chữ trong vùng chọn)"
                    : _result.WarningMessage,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 8)
            });
            return;
        }

        var tokenizer = LearningBridge.Instance.Tokenizers.Resolve(_languageCode, _result.SourceText);
        var perBubbleTokens = new List<IReadOnlyList<TokenInfo>>(_bubbles.Count);
        var allLemmas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in _bubbles)
        {
            var tokens = tokenizer.Tokenize(item.Bubble.Text);
            perBubbleTokens.Add(tokens);
            foreach (var t in tokens)
            {
                if (t.IsContentWord)
                    allLemmas.Add(t.Lemma);
            }
        }

        var statuses = LearningBridge.Instance.Vocab.GetStatusesForLemmas(_languageCode, allLemmas.ToList());
        var textBrush = (System.Windows.Media.Brush)FindResource("TextBrush");
        var surface2Brush = (System.Windows.Media.Brush)FindResource("Surface2Brush");
        var borderBrush = (System.Windows.Media.Brush)FindResource("BorderBrush");
        var mutedBrush = (System.Windows.Media.Brush)FindResource("MutedBrush");

        for (int i = 0; i < _bubbles.Count; i++)
        {
            int bubbleIdx = i;
            var item = _bubbles[i];
            var tokens = perBubbleTokens[i];

            var card = new Border
            {
                Background = surface2Brush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 7, 9, 7),
                Margin = new Thickness(0, 0, 0, 7)
            };

            var stack = new StackPanel();

            bool isTitleOrSfx = item.Bubble.Kind == BubbleKind.TitleOrSfx;
            bool showHeaderRow = _bubbles.Count > 1 || item.Bubble.Lines.Count >= 2 || isTitleOrSfx;
            if (showHeaderRow)
            {
                var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };

                var actionPanel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                DockPanel.SetDock(actionPanel, Dock.Right);

                if (isTitleOrSfx && _bubbles.Count > 1)
                {
                    var dismissBtn = new System.Windows.Controls.Button
                    {
                        Content = "Bỏ qua",
                        FontSize = 10.5,
                        Padding = new Thickness(6, 1, 6, 1),
                        Margin = new Thickness(4, 0, 0, 0),
                        ToolTip = "Ẩn mục Tiêu đề / SFX này khỏi popup (0 request)"
                    };
                    dismissBtn.Click += (_, _) => DismissBubble(bubbleIdx);
                    actionPanel.Children.Add(dismissBtn);
                }

                if (bubbleIdx < _bubbles.Count - 1)
                {
                    var mergeBtn = new System.Windows.Controls.Button
                    {
                        Content = "Gộp ↓",
                        FontSize = 10.5,
                        Padding = new Thickness(6, 1, 6, 1),
                        Margin = new Thickness(4, 0, 0, 0),
                        ToolTip = $"Gộp bong bóng [{bubbleIdx + 1}] và [{bubbleIdx + 2}] thành một"
                    };
                    mergeBtn.Click += (_, _) => MergeWithNext(bubbleIdx);
                    actionPanel.Children.Add(mergeBtn);
                }

                if (item.Bubble.Lines.Count >= 2)
                {
                    var splitBtn = new System.Windows.Controls.Button
                    {
                        Content = _splitPickerBubbleIndex == bubbleIdx ? "Huỷ tách" : "Tách ✂",
                        FontSize = 10.5,
                        Padding = new Thickness(6, 1, 6, 1),
                        Margin = new Thickness(4, 0, 0, 0),
                        ToolTip = "Tách bong bóng này tại một dòng cụ thể"
                    };
                    splitBtn.Click += (_, _) => ToggleSplitPicker(bubbleIdx);
                    actionPanel.Children.Add(splitBtn);
                }

                headerDock.Children.Add(actionPanel);

                if (_bubbles.Count > 1 || isTitleOrSfx)
                {
                    int displayNum = item.Bubble.Index > 0 ? item.Bubble.Index : (bubbleIdx + 1);
                    string badgeText = isTitleOrSfx
                        ? "Tiêu đề / SFX"
                        : $"[{displayNum}]";

                    var badge = new Border
                    {
                        Background = isTitleOrSfx ? TitleBadgeBg : BadgeBg,
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(6, 1, 6, 1),
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                        Child = new TextBlock
                        {
                            Text = badgeText,
                            Foreground = Brushes.White,
                            FontSize = 11,
                            FontWeight = FontWeights.Bold
                        }
                    };
                    headerDock.Children.Add(badge);
                }

                stack.Children.Add(headerDock);
            }

            // Inline line-split selector (shown ONLY when user clicks "Tách ✂" on this bubble)
            if (_splitPickerBubbleIndex == bubbleIdx && item.Bubble.Lines.Count >= 2)
            {
                var splitBox = new Border
                {
                    Background = (System.Windows.Media.Brush)FindResource("BgBrush"),
                    BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 4, 6, 4),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var splitStack = new StackPanel();
                splitStack.Children.Add(new TextBlock
                {
                    Text = "Chọn dòng bắt đầu bong bóng mới:",
                    FontSize = 10.5,
                    Foreground = mutedBrush,
                    Margin = new Thickness(0, 0, 0, 3)
                });

                for (int lineIdx = 1; lineIdx < item.Bubble.Lines.Count; lineIdx++)
                {
                    int capturedLineIdx = lineIdx;
                    string preview = item.Bubble.Lines[lineIdx].Text;
                    if (preview.Length > 42)
                        preview = preview[..42] + "…";

                    var lineBtn = new System.Windows.Controls.Button
                    {
                        Content = $"✂ Tách trước dòng {lineIdx + 1}: \"{preview}\"",
                        HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
                        FontSize = 11,
                        Padding = new Thickness(6, 2, 6, 2),
                        Margin = new Thickness(0, 2, 0, 0)
                    };
                    lineBtn.Click += (_, _) => SplitBubbleAt(bubbleIdx, capturedLineIdx);
                    splitStack.Children.Add(lineBtn);
                }

                splitBox.Child = splitStack;
                stack.Children.Add(splitBox);
            }

            // Per-bubble Vietnamese translation (hidden inside card only if multi-bubble parse fell back to combined box above)
            if (!_result.MultiBubbleParseFallback)
            {
                string transText = string.IsNullOrWhiteSpace(item.TranslatedText)
                    ? (_hasPendingGroupingEdit ? "(Chưa dịch lại — bấm 'Dịch lại (1 request)' ở trên)" : "(Không có bản dịch)")
                    : item.TranslatedText;

                stack.Children.Add(new TextBlock
                {
                    Text = transText,
                    FontSize = 14.5,
                    FontWeight = string.IsNullOrWhiteSpace(item.TranslatedText) ? FontWeights.Normal : FontWeights.SemiBold,
                    Foreground = string.IsNullOrWhiteSpace(item.TranslatedText) ? mutedBrush : textBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 6)
                });
            }

            // Clickable color-coded source tokens for THIS bubble only
            var wrap = new WrapPanel();
            foreach (var token in tokens)
            {
                if (!token.IsContentWord)
                {
                    wrap.Children.Add(new TextBlock
                    {
                        Text = token.Surface,
                        VerticalAlignment = VerticalAlignment.Center,
                        FontSize = 13.5,
                        Margin = new Thickness(1, 2, 2, 2)
                    });
                    continue;
                }

                string key = _languageCode == "en" ? token.Lemma.ToLowerInvariant() : token.Lemma;
                VocabStatus status = statuses.TryGetValue(key, out var s) ? s : VocabStatus.Unknown;

                var chip = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 2, 5, 2),
                    Margin = new Thickness(0, 2, 4, 2),
                    Cursor = Cursors.Hand,
                    BorderThickness = new Thickness(1)
                };
                var label = new TextBlock { Text = token.Surface, FontSize = 13.5 };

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
                    default:
                        chip.Background = Brushes.Transparent;
                        chip.BorderBrush = Brushes.Transparent;
                        label.Foreground = textBrush;
                        break;
                }

                chip.Child = label;
                chip.MouseLeftButtonUp += (_, _) => InspectToken(bubbleIdx, token);
                wrap.Children.Add(chip);
            }

            stack.Children.Add(wrap);
            card.Child = stack;
            BubblesStackPanel.Children.Add(card);
        }
    }

    private void DismissBubble(int bubbleIndex)
    {
        if (bubbleIndex < 0 || bubbleIndex >= _bubbles.Count)
            return;

        _bubbles.RemoveAt(bubbleIndex);
        for (int i = 0; i < _bubbles.Count; i++)
        {
            _bubbles[i] = _bubbles[i] with { Index = i + 1, Bubble = _bubbles[i].Bubble with { Index = i + 1 } };
        }

        _splitPickerBubbleIndex = -1;
        _selectedBubbleIndex = -1;
        _selectedToken = null;
        WordInspectorBorder.Visibility = Visibility.Collapsed;
        RenderAll();
    }

    private void MergeWithNext(int firstIndex)
    {
        var currentBubbles = _bubbles.Select(b => b.Bubble).ToList();
        var merged = SpeechBubbleGrouper.MergeAdjacent(currentBubbles, firstIndex, _sourceLanguageRaw);
        ApplyManualGroupingEdit(merged);
    }

    private void ToggleSplitPicker(int bubbleIndex)
    {
        _splitPickerBubbleIndex = _splitPickerBubbleIndex == bubbleIndex ? -1 : bubbleIndex;
        RebuildBubbleCards();
    }

    private void SplitBubbleAt(int bubbleIndex, int lineIndex)
    {
        var currentBubbles = _bubbles.Select(b => b.Bubble).ToList();
        var split = SpeechBubbleGrouper.SplitBubbleAtLine(currentBubbles, bubbleIndex, lineIndex, _sourceLanguageRaw);
        _splitPickerBubbleIndex = -1;
        ApplyManualGroupingEdit(split);
    }

    private void ApplyManualGroupingEdit(IReadOnlyList<SpeechBubble> updatedBubbles)
    {
        _bubbles = updatedBubbles.Select((b, idx) => new TranslatedBubble(idx + 1, b, string.Empty)).ToList();
        _hasPendingGroupingEdit = true;
        _selectedBubbleIndex = -1;
        _selectedToken = null;
        WordInspectorBorder.Visibility = Visibility.Collapsed;
        RetranslateHintText.Text = $"Đã chỉnh thành {_bubbles.Count} bong bóng (0 request). Bấm để dịch lại.";
        RenderAll();
    }

    private async void RetranslateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bubbles.Count == 0)
            return;

        _suppressDeactivateClose = true;
        RetranslateButton.IsEnabled = false;
        RetranslateButton.Content = "Đang dịch...";
        try
        {
            var editedBubbles = _bubbles.Select(b => b.Bubble).ToList();
            var newResult = await LearningBridge.Instance.RetranslateBubblesAsync(editedBubbles, _sourceLanguageRaw);
            _result = newResult;
            _bubbles = BuildInitialBubbleList(newResult);
            _hasPendingGroupingEdit = false;
            _splitPickerBubbleIndex = -1;
            RenderAll();
            FooterHintText.Text = newResult.FromCache
                ? "Đã tải từ cache (0 request) • Esc hoặc bấm ra ngoài để đóng"
                : "Đã dịch lại theo cách gom mới (1 request) • Esc hoặc bấm ra ngoài để đóng";
        }
        catch (Exception ex)
        {
            LearningBridge.Instance.Logger.Error("region_retranslate_failed", ex.GetType().Name);
            FooterHintText.Text = "Lỗi khi dịch lại — vui lòng kiểm tra kết nối/provider.";
        }
        finally
        {
            RetranslateButton.IsEnabled = true;
            RetranslateButton.Content = "Dịch lại (1 request)";
            _suppressDeactivateClose = false;
        }
    }

    private void InspectToken(int bubbleIndex, TokenInfo token)
    {
        _selectedBubbleIndex = bubbleIndex;
        _selectedToken = token;
        var bridge = LearningBridge.Instance;
        _selectedLookup = bridge.Dictionary.Lookup(_languageCode, token.Lemma, token.Surface);
        var existing = bridge.Vocab.FindByLanguageAndLemma(_languageCode, token.Lemma);

        SelectedWordTitle.Text = string.Equals(token.Surface, token.Lemma, StringComparison.Ordinal)
            ? token.Surface
            : $"{token.Surface} → {token.Lemma}";

        var meta = new List<string> { $"Lemma: {token.Lemma}" };
        if (_bubbles.Count > 1)
            meta.Add($"Bong bóng [{bubbleIndex + 1}]");
        if (!string.IsNullOrWhiteSpace(token.Reading))
            meta.Add($"Đọc: {token.Reading}");
        if (existing != null)
            meta.Add($"Đã gặp {existing.EncounterCount} lần");
        SelectedWordMeta.Text = string.Join(" | ", meta);

        if (!_selectedLookup.IsDictionaryInstalled)
        {
            SelectedWordMeaning.Text = "Chưa cài từ điển offline (mở Ctrl+Alt+H → Từ điển Offline để nạp 1 lần).";
        }
        else if (_selectedLookup.Entries.Count == 0)
        {
            SelectedWordMeaning.Text = $"Không tìm thấy '{token.Lemma}' trong từ điển offline.";
        }
        else
        {
            var sb = new StringBuilder();
            foreach (var entry in _selectedLookup.Entries.Take(4))
            {
                sb.AppendLine($"• [{entry.SourcePack}] {entry.MeaningPrimary}");
            }
            SelectedWordMeaning.Text = sb.ToString().TrimEnd();
        }

        WordInspectorBorder.Visibility = Visibility.Visible;
    }

    private void SaveWordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedToken == null || _selectedBubbleIndex < 0 || _selectedBubbleIndex >= _bubbles.Count)
            return;

        _suppressDeactivateClose = true;
        try
        {
            var bridge = LearningBridge.Instance;
            var targetBubble = _bubbles[_selectedBubbleIndex];
            string sourceSentence = targetBubble.Bubble.Text;
            string translatedSentence = !string.IsNullOrWhiteSpace(targetBubble.TranslatedText)
                ? targetBubble.TranslatedText
                : _result.TranslatedText;

            string cropFile = SaveBubbleCrop(_croppedRegionPng, targetBubble.Bubble.Bounds, _bubbles.Count > 1, bridge.Paths.MediaDirectory);
            string shortMeaning = _selectedLookup?.Entries.FirstOrDefault()?.MeaningPrimary ?? string.Empty;
            long? storyProfileId = null;
            try { storyProfileId = bridge.GetActiveStoryBundle().Profile.Id; } catch { }

            var saved = bridge.Vocab.SaveOrIncrementEncounter(new SaveVocabRequest(
                LanguageCode: _languageCode,
                Surface: _selectedToken.Surface,
                Lemma: _selectedToken.Lemma,
                Reading: _selectedToken.Reading,
                PartOfSpeech: _selectedToken.PartOfSpeech,
                MeaningShort: shortMeaning,
                SourceSentence: sourceSentence,
                TranslatedSentence: translatedSentence,
                ImageFilename: cropFile,
                StoryProfileId: storyProfileId,
                RstProfileName: _activeProfileName,
                Status: VocabStatus.Learning));

            bridge.Logger.Info("region_vocab_saved", engine: _languageCode, itemCount: saved.EncounterCount);
            RebuildBubbleCards();
            InspectToken(_selectedBubbleIndex, _selectedToken);
            FooterHintText.Text = _bubbles.Count > 1
                ? $"Đã lưu '{saved.Lemma}' từ bong bóng [{_selectedBubbleIndex + 1}] + ảnh cắt + thẻ Cloze (gặp {saved.EncounterCount} lần)."
                : $"Đã lưu '{saved.Lemma}' kèm ngữ cảnh + thẻ Cloze (gặp {saved.EncounterCount} lần).";
        }
        finally
        {
            _suppressDeactivateClose = false;
        }
    }

    private void MarkKnownButton_Click(object sender, RoutedEventArgs e) => SetTokenStatus(VocabStatus.Known);
    private void MarkIgnoredButton_Click(object sender, RoutedEventArgs e) => SetTokenStatus(VocabStatus.Ignored);

    private void SetTokenStatus(VocabStatus status)
    {
        if (_selectedToken == null)
            return;

        LearningBridge.Instance.Vocab.SetStatus(
            _languageCode,
            _selectedToken.Lemma,
            status,
            _selectedToken.Surface,
            _selectedToken.Reading,
            _selectedToken.PartOfSpeech);

        RebuildBubbleCards();
        if (_selectedBubbleIndex >= 0 && _selectedBubbleIndex < _bubbles.Count)
            InspectToken(_selectedBubbleIndex, _selectedToken);
        FooterHintText.Text = $"Đã đánh dấu '{_selectedToken.Lemma}'.";
    }

    private static string SaveBubbleCrop(byte[]? regionPngBytes, RectD bubbleBounds, bool cropToBubble, string mediaDir)
    {
        if (regionPngBytes == null || regionPngBytes.Length == 0 || string.IsNullOrWhiteSpace(mediaDir))
            return string.Empty;

        try
        {
            Directory.CreateDirectory(mediaDir);
            string fileName = $"region_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}.png";
            string destPath = Path.Combine(mediaDir, fileName);

            if (cropToBubble && bubbleBounds.Width > 4 && bubbleBounds.Height > 4)
            {
                using var ms = new MemoryStream(regionPngBytes);
                using var fullBmp = new Bitmap(ms);
                const int pad = 10;
                int x = Math.Max(0, (int)Math.Floor(bubbleBounds.X) - pad);
                int y = Math.Max(0, (int)Math.Floor(bubbleBounds.Y) - pad);
                int right = Math.Min(fullBmp.Width, (int)Math.Ceiling(bubbleBounds.X + bubbleBounds.Width) + pad);
                int bottom = Math.Min(fullBmp.Height, (int)Math.Ceiling(bubbleBounds.Y + bubbleBounds.Height) + pad);
                int w = Math.Max(1, right - x);
                int h = Math.Max(1, bottom - y);

                if (w < fullBmp.Width || h < fullBmp.Height)
                {
                    using var cropped = fullBmp.Clone(new Rectangle(x, y, w, h), fullBmp.PixelFormat);
                    cropped.Save(destPath, ImageFormat.Png);
                    return fileName;
                }
            }

            File.WriteAllBytes(destPath, regionPngBytes);
            return fileName;
        }
        catch
        {
            return string.Empty;
        }
    }
}
