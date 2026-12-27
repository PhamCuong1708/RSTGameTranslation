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
/// - Shows Title/SFX first (unnumbered) if included in the selection, followed by numbered
///   dialogue bubbles [1]..[N] in reading order (default manga Right-to-Left).
/// - Outside Edit Mode: zero merge/split clutter; clean clickable tokens + inline offline lookup.
/// - Inside "Sửa gom" Edit Mode: click 2 cards to merge, or click inline ✂ divider to split,
///   with 1-step Undo and a single bottom "Dịch lại (1 request)" button.
/// - Displays active Story Profile name and a gentle hint if no characters/pronouns are declared yet.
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
    private static readonly SolidColorBrush MergeSelectedBorder = new(Color.FromRgb(0xF5, 0x9E, 0x0B));

    private readonly string _ocrEngine;
    private readonly string _sourceLanguageRaw;
    private readonly string _languageCode;
    private readonly byte[]? _croppedRegionPng;
    private readonly string _activeProfileName;

    private RegionTranslationResult _result;
    private List<TranslatedBubble> _bubbles;
    private List<TranslatedBubble>? _undoSnapshot;
    private bool _isEditMode;
    private int _mergeFirstSelectedIndex = -1;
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

        var workArea = SystemParameters.WorkArea;
        double estHeight = Math.Min(560, Math.Max(280, 175 + _bubbles.Count * 110));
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
            if (_isEditMode)
            {
                _isEditMode = false;
                _mergeFirstSelectedIndex = -1;
                RenderAll();
            }
            else
            {
                Close();
            }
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
        string profileName = string.IsNullOrWhiteSpace(_activeProfileName) ? "Default" : _activeProfileName;
        bool profileHasNoRules = false;
        try
        {
            var bundle = LearningBridge.Instance.GetActiveStoryBundle();
            if (!string.IsNullOrWhiteSpace(bundle.Profile.Title))
                profileName = bundle.Profile.Title;
            else if (!string.IsNullOrWhiteSpace(bundle.Profile.RstProfileName))
                profileName = bundle.Profile.RstProfileName;
            profileHasNoRules = bundle.Characters.Count == 0 && bundle.Relationships.Count == 0;
        }
        catch { }

        string cacheTag = _result.FromCache ? " [Cache]" : string.Empty;
        string modelTag = string.IsNullOrWhiteSpace(_result.EffectiveModel) ? string.Empty : $" ({_result.EffectiveModel})";
        int dialogueCount = _bubbles.Count(b => b.Bubble.Kind != BubbleKind.TitleOrSfx);
        string countTag = dialogueCount > 1 ? $" • {dialogueCount} thoại" : string.Empty;
        EngineHeaderText.Text = $"OCR: {_ocrEngine} | {_result.EffectiveProvider}{modelTag}{cacheTag}{countTag} | Hồ sơ: {profileName}";

        if (profileHasNoRules)
        {
            StoryProfileHintText.Text = $"Hồ sơ \"{profileName}\" chưa khai nhân vật/xưng hô.";
            StoryProfileHintBanner.Visibility = Visibility.Visible;
        }
        else
        {
            StoryProfileHintBanner.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(_result.WarningMessage))
        {
            WarningBannerText.Text = _result.WarningMessage;
            WarningBanner.Visibility = Visibility.Visible;
        }
        else
        {
            WarningBanner.Visibility = Visibility.Collapsed;
        }

        EditModeBanner.Visibility = _isEditMode ? Visibility.Visible : Visibility.Collapsed;
        UndoGroupingButton.IsEnabled = _undoSnapshot != null;
        EditModeHintText.Text = _mergeFirstSelectedIndex >= 0
            ? $"Đang chọn thẻ #{_mergeFirstSelectedIndex + 1} — bấm thẻ khác để gộp (hoặc bấm lại để bỏ chọn)."
            : "Bấm 2 thẻ để gộp, hoặc bấm ✂ giữa các dòng để tách.";

        RetranslateButton.Visibility = _hasPendingGroupingEdit ? Visibility.Visible : Visibility.Collapsed;

        bool canEditGrouping = _bubbles.Count > 1 || _bubbles.Any(b => b.Bubble.Lines.Count >= 2);
        EditGroupingToggleButton.Visibility = canEditGrouping ? Visibility.Visible : Visibility.Collapsed;
        EditGroupingToggleButton.Content = _isEditMode ? "Xong sửa" : "Sửa gom";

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
            bool isTitleOrSfx = item.Bubble.Kind == BubbleKind.TitleOrSfx;
            bool isSelectedForMerge = _isEditMode && _mergeFirstSelectedIndex == bubbleIdx;

            var card = new Border
            {
                Background = surface2Brush,
                BorderBrush = isSelectedForMerge ? MergeSelectedBorder : borderBrush,
                BorderThickness = new Thickness(isSelectedForMerge ? 2 : 1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 7, 9, 7),
                Margin = new Thickness(0, 0, 0, 7),
                Cursor = _isEditMode ? Cursors.Hand : Cursors.Arrow
            };

            if (_isEditMode)
            {
                card.MouseLeftButtonUp += (_, e) =>
                {
                    if (e.OriginalSource is System.Windows.Controls.Button)
                        return;
                    HandleEditModeCardClick(bubbleIdx);
                };
            }

            var stack = new StackPanel();

            // Clean badge row (ONLY badge; ZERO merge/split buttons outside edit mode!)
            if (_bubbles.Count > 1 || isTitleOrSfx)
            {
                string badgeText = isTitleOrSfx
                    ? "Tiêu đề / SFX"
                    : $"[{item.Bubble.Index}]";

                var badge = new Border
                {
                    Background = isTitleOrSfx ? TitleBadgeBg : BadgeBg,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(7, 3, 7, 3),
                    Margin = new Thickness(0, 2, 0, 5),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                    Child = new TextBlock
                    {
                        Text = badgeText,
                        Foreground = Brushes.White,
                        FontSize = 11,
                        FontWeight = FontWeights.Bold
                    }
                };
                stack.Children.Add(badge);
            }

            // Per-bubble Vietnamese translation
            if (!_result.MultiBubbleParseFallback)
            {
                string transText = string.IsNullOrWhiteSpace(item.TranslatedText)
                    ? (_hasPendingGroupingEdit ? "(Chưa dịch lại — bấm 'Dịch lại (1 request)' bên dưới)" : "(Không có bản dịch)")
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

            if (_isEditMode)
            {
                // In Edit Mode: show lines with clickable split triggers between lines
                for (int lineIdx = 0; lineIdx < item.Bubble.Lines.Count; lineIdx++)
                {
                    if (lineIdx > 0)
                    {
                        int capturedLine = lineIdx;
                        var splitTrigger = new System.Windows.Controls.Button
                        {
                            Content = "✂ Tách tại đây",
                            FontSize = 9.5,
                            Padding = new Thickness(6, 0, 6, 0),
                            Margin = new Thickness(0, 2, 0, 2),
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Left
                        };
                        splitTrigger.Click += (_, e) =>
                        {
                            e.Handled = true;
                            SplitBubbleAt(bubbleIdx, capturedLine);
                        };
                        stack.Children.Add(splitTrigger);
                    }

                    stack.Children.Add(new TextBlock
                    {
                        Text = item.Bubble.Lines[lineIdx].Text,
                        FontSize = 12.5,
                        Foreground = mutedBrush,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
            }
            else
            {
                // Normal reading mode: clickable color-coded source tokens for THIS bubble only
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
            }

            card.Child = stack;
            BubblesStackPanel.Children.Add(card);
        }
    }

    private void ToggleEditModeButton_Click(object sender, RoutedEventArgs e)
    {
        _isEditMode = !_isEditMode;
        _mergeFirstSelectedIndex = -1;
        if (_isEditMode)
        {
            _selectedToken = null;
            WordInspectorBorder.Visibility = Visibility.Collapsed;
        }
        RenderAll();
    }

    private void HandleEditModeCardClick(int clickedIndex)
    {
        if (_mergeFirstSelectedIndex < 0)
        {
            _mergeFirstSelectedIndex = clickedIndex;
            RenderAll();
            return;
        }

        if (_mergeFirstSelectedIndex == clickedIndex)
        {
            _mergeFirstSelectedIndex = -1;
            RenderAll();
            return;
        }

        int first = Math.Min(_mergeFirstSelectedIndex, clickedIndex);
        int second = Math.Max(_mergeFirstSelectedIndex, clickedIndex);
        _mergeFirstSelectedIndex = -1;

        _undoSnapshot = _bubbles.ToList();
        var current = _bubbles.Select(b => b.Bubble).ToList();
        var combinedLines = new List<OcrLineBox>(current[first].Lines.Count + current[second].Lines.Count);
        combinedLines.AddRange(current[first].Lines);
        combinedLines.AddRange(current[second].Lines);

        var updated = new List<SpeechBubble>(current.Count - 1);
        for (int i = 0; i < current.Count; i++)
        {
            if (i == first)
            {
                BubbleKind kind = (current[first].Kind == BubbleKind.TitleOrSfx && current[second].Kind == BubbleKind.TitleOrSfx)
                    ? BubbleKind.TitleOrSfx
                    : BubbleKind.Dialogue;
                string joined = SpeechBubbleGrouper.JoinLinesWithHyphenFix(combinedLines.Select(l => l.Text).ToList(), _sourceLanguageRaw);
                double minX = combinedLines.Min(l => l.Left);
                double minY = combinedLines.Min(l => l.Top);
                double maxX = combinedLines.Max(l => l.Right);
                double maxY = combinedLines.Max(l => l.Bottom);
                updated.Add(new SpeechBubble(0, combinedLines, joined, new RectD(minX, minY, maxX - minX, maxY - minY), kind));
            }
            else if (i != second)
            {
                updated.Add(current[i]);
            }
        }

        ApplyManualGroupingEdit(RenumberBubbles(updated));
    }

    private void SplitBubbleAt(int bubbleIndex, int lineIndex)
    {
        _undoSnapshot = _bubbles.ToList();
        _mergeFirstSelectedIndex = -1;
        var currentBubbles = _bubbles.Select(b => b.Bubble).ToList();
        var split = SpeechBubbleGrouper.SplitBubbleAtLine(currentBubbles, bubbleIndex, lineIndex, _sourceLanguageRaw);
        ApplyManualGroupingEdit(split);
    }

    private void UndoGroupingButton_Click(object sender, RoutedEventArgs e)
    {
        if (_undoSnapshot == null)
            return;

        _bubbles = _undoSnapshot;
        _undoSnapshot = null;
        _mergeFirstSelectedIndex = -1;
        _hasPendingGroupingEdit = _bubbles.Any(b => string.IsNullOrWhiteSpace(b.TranslatedText));
        RenderAll();
    }

    private static IReadOnlyList<SpeechBubble> RenumberBubbles(List<SpeechBubble> items)
    {
        int num = 0;
        var list = new List<SpeechBubble>(items.Count);
        foreach (var b in items)
        {
            int idx = b.Kind == BubbleKind.TitleOrSfx ? 0 : ++num;
            list.Add(b with { Index = idx });
        }
        return list;
    }

    private void ApplyManualGroupingEdit(IReadOnlyList<SpeechBubble> updatedBubbles)
    {
        _bubbles = updatedBubbles.Select(b => new TranslatedBubble(b.Index, b, string.Empty)).ToList();
        _hasPendingGroupingEdit = true;
        _selectedBubbleIndex = -1;
        _selectedToken = null;
        WordInspectorBorder.Visibility = Visibility.Collapsed;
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
            _isEditMode = false;
            _mergeFirstSelectedIndex = -1;
            _undoSnapshot = null;
            RenderAll();
            FooterHintText.Text = newResult.FromCache
                ? "Đã tải từ cache (0 request) • Esc hoặc bấm ngoài để đóng"
                : "Đã dịch lại theo cách gom mới (1 request) • Esc hoặc bấm ngoài để đóng";
        }
        catch (Exception ex)
        {
            LearningBridge.Instance.Logger.Error("region_retranslate_failed", ex.GetType().Name);
            FooterHintText.Text = "Lỗi khi dịch lại — vui lòng kiểm tra kết nối/provider.";
        }
        finally
        {
            RetranslateButton.IsEnabled = true;
            RetranslateButton.Content = "Dịch lại theo cách gom mới (1 request)";
            _suppressDeactivateClose = false;
        }
    }

    private void OpenStoryProfileButton_Click(object sender, RoutedEventArgs e)
    {
        _suppressDeactivateClose = true;
        try
        {
            var win = new StoryProfileWindow();
            win.Show();
            win.Activate();
        }
        finally
        {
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
        var b = _bubbles[bubbleIndex].Bubble;
        if (b.Kind == BubbleKind.TitleOrSfx)
            meta.Add("Tiêu đề / SFX");
        else if (_bubbles.Count > 1)
            meta.Add($"Bong bóng [{b.Index}]");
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
            FooterHintText.Text = targetBubble.Bubble.Index > 0
                ? $"Đã lưu '{saved.Lemma}' từ [{targetBubble.Bubble.Index}] + ảnh cắt + thẻ Cloze (gặp {saved.EncounterCount} lần)."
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
