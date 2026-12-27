using System;
using System.Collections.Generic;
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
/// Renders clickable color-coded tokens, Vietnamese translation, offline dictionary
/// inspector, one-click Save (+ Cloze card + cropped image) / Known / Ignore,
/// and closes on Esc or clicking outside.
/// </summary>
public partial class RegionTranslationPopupWindow : Window
{
    private static readonly SolidColorBrush UnknownBg = new(Color.FromRgb(0xDC, 0xEE, 0xFF));
    private static readonly SolidColorBrush UnknownBorder = new(Color.FromRgb(0x3B, 0x82, 0xF6));
    private static readonly SolidColorBrush UnknownFg = new(Color.FromRgb(0x1D, 0x4E, 0xD8));

    private static readonly SolidColorBrush LearningBg = new(Color.FromRgb(0xFE, 0xF3, 0xC7));
    private static readonly SolidColorBrush LearningBorder = new(Color.FromRgb(0xD9, 0x77, 0x06));
    private static readonly SolidColorBrush LearningFg = new(Color.FromRgb(0xB4, 0x53, 0x09));

    private readonly string _languageCode;
    private readonly string _sourceText;
    private readonly string _translatedText;
    private readonly byte[]? _croppedRegionPng;
    private readonly string _activeProfileName;
    private readonly IReadOnlyList<TokenInfo> _tokens;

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

        _sourceText = result.SourceText;
        _translatedText = result.TranslatedText;
        _croppedRegionPng = croppedRegionPng;
        _activeProfileName = activeProfileName ?? string.Empty;
        _languageCode = TokenizerRegistry.NormalizeLanguageCode(sourceLanguage, _sourceText);

        // Position beside the selected region so original text is NEVER obscured
        var workArea = SystemParameters.WorkArea;
        var placed = RegionPopupPlacer.ComputeSidePopupRect(
            new RectD(selectionDipRect.X, selectionDipRect.Y, selectionDipRect.Width, selectionDipRect.Height),
            popupWidth: Width,
            popupHeight: 340,
            workArea: new RectD(workArea.X, workArea.Y, workArea.Width, workArea.Height));
        Left = placed.X;
        Top = placed.Y;

        string cacheTag = result.FromCache ? " [Cache - 0 API]" : string.Empty;
        string modelTag = string.IsNullOrWhiteSpace(result.EffectiveModel) ? string.Empty : $" ({result.EffectiveModel})";
        EngineHeaderText.Text = $"OCR: {ocrEngine} | Dịch: {result.EffectiveProvider}{modelTag}{cacheTag}";

        if (!string.IsNullOrWhiteSpace(result.WarningMessage))
        {
            WarningBannerText.Text = result.WarningMessage;
            WarningBanner.Visibility = Visibility.Visible;
        }

        TranslationText.Text = string.IsNullOrWhiteSpace(_translatedText)
            ? "(Không có bản dịch — kiểm tra cảnh báo phía trên)"
            : _translatedText;

        var tokenizer = LearningBridge.Instance.Tokenizers.Resolve(_languageCode, _sourceText);
        _tokens = tokenizer.Tokenize(_sourceText);
        RebuildTokenChips();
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

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void RebuildTokenChips()
    {
        TokensWrapPanel.Children.Clear();
        var lemmas = _tokens.Where(t => t.IsContentWord).Select(t => t.Lemma).ToList();
        var statuses = LearningBridge.Instance.Vocab.GetStatusesForLemmas(_languageCode, lemmas);

        foreach (var token in _tokens)
        {
            if (!token.IsContentWord)
            {
                TokensWrapPanel.Children.Add(new TextBlock
                {
                    Text = token.Surface,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 14,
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
            var label = new TextBlock { Text = token.Surface, FontSize = 14 };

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
                default: // Known / Ignored: unhighlighted
                    chip.Background = Brushes.Transparent;
                    chip.BorderBrush = Brushes.Transparent;
                    label.Foreground = (System.Windows.Media.Brush)FindResource("TextBrush");
                    break;
            }

            chip.Child = label;
            chip.MouseLeftButtonUp += (_, _) => InspectToken(token);
            TokensWrapPanel.Children.Add(chip);
        }
    }

    private void InspectToken(TokenInfo token)
    {
        _selectedToken = token;
        var bridge = LearningBridge.Instance;
        _selectedLookup = bridge.Dictionary.Lookup(_languageCode, token.Lemma, token.Surface);
        var existing = bridge.Vocab.FindByLanguageAndLemma(_languageCode, token.Lemma);

        SelectedWordTitle.Text = string.Equals(token.Surface, token.Lemma, StringComparison.Ordinal)
            ? token.Surface
            : $"{token.Surface} → {token.Lemma}";

        var meta = new List<string> { $"Lemma: {token.Lemma}" };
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
        if (_selectedToken == null)
            return;

        _suppressDeactivateClose = true;
        try
        {
            var bridge = LearningBridge.Instance;
            string cropFile = SaveWholeRegionCrop(_croppedRegionPng, bridge.Paths.MediaDirectory);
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
                SourceSentence: _sourceText,
                TranslatedSentence: _translatedText,
                ImageFilename: cropFile,
                StoryProfileId: storyProfileId,
                RstProfileName: _activeProfileName,
                Status: VocabStatus.Learning));

            bridge.Logger.Info("region_vocab_saved", engine: _languageCode, itemCount: saved.EncounterCount);
            RebuildTokenChips();
            InspectToken(_selectedToken);
            FooterHintText.Text = $"Đã lưu '{saved.Lemma}' kèm ngữ cảnh + thẻ Cloze (gặp {saved.EncounterCount} lần).";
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

        RebuildTokenChips();
        InspectToken(_selectedToken);
        FooterHintText.Text = $"Đã đánh dấu '{_selectedToken.Lemma}'.";
    }

    private static string SaveWholeRegionCrop(byte[]? pngBytes, string mediaDir)
    {
        if (pngBytes == null || pngBytes.Length == 0 || string.IsNullOrWhiteSpace(mediaDir))
            return string.Empty;

        try
        {
            System.IO.Directory.CreateDirectory(mediaDir);
            string fileName = $"region_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}.png";
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(mediaDir, fileName), pngBytes);
            return fileName;
        }
        catch
        {
            return string.Empty;
        }
    }
}
