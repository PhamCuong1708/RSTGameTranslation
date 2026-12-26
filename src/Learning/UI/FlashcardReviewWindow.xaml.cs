using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using RSTGameTranslation.Learning.Bridge;
using RSTGameTranslation.Learning.Core.SRS;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace RSTGameTranslation.Learning.UI;

/// <summary>
/// Offline FSRS-5 flashcard review window opened with Ctrl+Alt+R.
/// Supports Space to flip, keys 1-4 for Again/Hard/Good/Easy with live interval forecasts,
/// cropped context images, automatic Learning -> Known graduation, and zero AI calls.
/// </summary>
public partial class FlashcardReviewWindow : Window
{
    private readonly Queue<FlashcardRecord> _queue = new();
    private FlashcardRecord? _currentCard;
    private bool _isFlipped;
    private int _reviewedCount;
    private int _correctCount;

    public FlashcardReviewWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            LearningBridge.Instance.Initialize();
            LoadDueQueue();
        };
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (_currentCard == null)
            return;

        if (e.Key == Key.Space && !_isFlipped)
        {
            e.Handled = true;
            RevealAnswer();
            return;
        }

        if (_isFlipped)
        {
            switch (e.Key)
            {
                case Key.D1:
                case Key.NumPad1:
                    e.Handled = true;
                    SubmitRating(ReviewRating.Again);
                    break;
                case Key.D2:
                case Key.NumPad2:
                    e.Handled = true;
                    SubmitRating(ReviewRating.Hard);
                    break;
                case Key.D3:
                case Key.NumPad3:
                    e.Handled = true;
                    SubmitRating(ReviewRating.Good);
                    break;
                case Key.D4:
                case Key.NumPad4:
                    e.Handled = true;
                    SubmitRating(ReviewRating.Easy);
                    break;
            }
        }
    }

    private void LoadDueQueue()
    {
        _queue.Clear();
        var due = LearningBridge.Instance.Flashcards.GetDueCards(DateTimeOffset.UtcNow, limit: 100);
        foreach (var card in due)
        {
            _queue.Enqueue(card);
        }

        ShowNextCard();
    }

    private void ShowNextCard()
    {
        UpdateSessionStats();

        if (_queue.Count == 0)
        {
            _currentCard = null;
            CardPanel.Visibility = Visibility.Collapsed;
            FlipButton.Visibility = Visibility.Collapsed;
            RatingButtonsGrid.Visibility = Visibility.Collapsed;
            CompletedPanel.Visibility = Visibility.Visible;
            double rate = _reviewedCount == 0 ? 100.0 : Math.Round(_correctCount * 100.0 / _reviewedCount, 1);
            CompletedSummaryText.Text = $"Buổi ôn hôm nay: {_reviewedCount} thẻ đã ôn | Tỉ lệ đúng: {rate:0.#}%.";
            return;
        }

        CompletedPanel.Visibility = Visibility.Collapsed;
        CardPanel.Visibility = Visibility.Visible;

        _currentCard = _queue.Dequeue();
        _isFlipped = false;

        var v = _currentCard.Vocab;
        CardMetaText.Text =
            $"Ngôn ngữ: {v.LanguageCode.ToUpperInvariant()} | Hồ sơ: {(string.IsNullOrWhiteSpace(v.RstProfileName) ? "default" : v.RstProfileName)} | " +
            $"Trạng thái thẻ: {_currentCard.FsrsState.State} | Reps: {_currentCard.FsrsState.Reps} | Stability: {_currentCard.FsrsState.Stability:0.0} ngày";

        ClozeFrontText.Text = _currentCard.ClozeFront.ClozeText;

        // Load cropped image if available
        LoadCropImage(_currentCard.CropImageFilename);

        AnswerPanel.Visibility = Visibility.Collapsed;
        FlipButton.Visibility = Visibility.Visible;
        RatingButtonsGrid.Visibility = Visibility.Collapsed;
        UpdateSessionStats();
    }

    private void LoadCropImage(string filename)
    {
        CropImage.Source = null;
        CropImage.Visibility = Visibility.Collapsed;

        if (string.IsNullOrWhiteSpace(filename))
            return;

        string fullPath = Path.Combine(LearningBridge.Instance.Paths.MediaDirectory, filename);
        if (!File.Exists(fullPath))
            return;

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(fullPath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            CropImage.Source = bmp;
            CropImage.Visibility = Visibility.Visible;
        }
        catch
        {
            CropImage.Visibility = Visibility.Collapsed;
        }
    }

    private void RevealAnswer()
    {
        if (_currentCard == null)
            return;

        _isFlipped = true;
        var v = _currentCard.Vocab;
        AnswerWordText.Text = v.Lemma;
        AnswerReadingText.Text = string.IsNullOrWhiteSpace(v.Reading) ? string.Empty : $"[{v.Reading}]";
        AnswerMeaningText.Text = !string.IsNullOrWhiteSpace(v.ContextMeaning)
            ? $"{v.ContextMeaning}\n{v.MeaningShort}".Trim()
            : v.MeaningShort;
        AnswerFullSentenceText.Text = _currentCard.ContextSentence;
        AnswerTranslationText.Text = _currentCard.ContextTranslation;

        // Compute live FSRS-5 interval forecasts for all 4 ratings
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var previews = LearningBridge.Instance.Flashcards.Scheduler.PreviewAllRatings(_currentCard.FsrsState, now);
        AgainIntervalText.Text = Fsrs5Scheduler.FormatInterval(previews[ReviewRating.Again], now);
        HardIntervalText.Text = Fsrs5Scheduler.FormatInterval(previews[ReviewRating.Hard], now);
        GoodIntervalText.Text = Fsrs5Scheduler.FormatInterval(previews[ReviewRating.Good], now);
        EasyIntervalText.Text = Fsrs5Scheduler.FormatInterval(previews[ReviewRating.Easy], now);

        AnswerPanel.Visibility = Visibility.Visible;
        FlipButton.Visibility = Visibility.Collapsed;
        RatingButtonsGrid.Visibility = Visibility.Visible;
    }

    private void SubmitRating(ReviewRating rating)
    {
        if (_currentCard == null)
            return;

        var result = LearningBridge.Instance.Flashcards.SubmitReview(_currentCard.CardId, rating, DateTimeOffset.UtcNow);
        _reviewedCount++;
        if (rating >= ReviewRating.Good)
            _correctCount++;

        LearningBridge.Instance.Logger.Info("flashcard_reviewed", engine: Fsrs5Scheduler.AlgorithmVersion, itemCount: _reviewedCount);

        if (result.GraduatedToKnown)
        {
            FooterStatusText.Text = $"Chúc mừng! Từ '{result.UpdatedCard.Vocab.Lemma}' đã đạt mức thuộc ổn định (Stability ≥ {Fsrs5Scheduler.MasteryStabilityDays:0} ngày) → tự chuyển sang Đã biết.";
        }
        else if (rating == ReviewRating.Again)
        {
            // Re-queue short-term lapsed cards within the same session
            _queue.Enqueue(result.UpdatedCard);
            FooterStatusText.Text = "Đã đặt lại thẻ vào cuối buổi ôn để nhắc lại.";
        }
        else
        {
            FooterStatusText.Text = $"Hẹn ôn lại sau {result.Outcome.ScheduledDays} ngày.";
        }

        ShowNextCard();
    }

    private void UpdateSessionStats()
    {
        int remaining = _queue.Count + (_currentCard != null ? 1 : 0);
        double pct = _reviewedCount == 0 ? 0.0 : Math.Round(_correctCount * 100.0 / _reviewedCount, 1);
        SessionStatsText.Text = $"Đã ôn: {_reviewedCount} | Đúng: {pct:0.#}% | Còn đến hạn: {remaining}";
    }

    private void FlipButton_Click(object sender, RoutedEventArgs e) => RevealAnswer();
    private void RateAgain_Click(object sender, RoutedEventArgs e) => SubmitRating(ReviewRating.Again);
    private void RateHard_Click(object sender, RoutedEventArgs e) => SubmitRating(ReviewRating.Hard);
    private void RateGood_Click(object sender, RoutedEventArgs e) => SubmitRating(ReviewRating.Good);
    private void RateEasy_Click(object sender, RoutedEventArgs e) => SubmitRating(ReviewRating.Easy);
    private void ReloadQueueButton_Click(object sender, RoutedEventArgs e) => LoadDueQueue();

    private async void SpeakAnswerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCard == null)
            return;

        string text = string.IsNullOrWhiteSpace(_currentCard.ContextSentence)
            ? _currentCard.Vocab.Lemma
            : _currentCard.ContextSentence;

        try
        {
            string ttsService = ConfigManager.Instance.GetTtsService();
            _ = ttsService switch
            {
                "ElevenLabs" => await ElevenLabsService.Instance.SpeakText(text),
                "Google Cloud TTS" => await GoogleTTSService.Instance.SpeakText(text),
                "Supertonic" => await SupertonicTTSService.Instance.SpeakText(text),
                _ => await WindowsTTSService.Instance.SpeakText(text)
            };
        }
        catch (Exception ex)
        {
            LearningBridge.Instance.Logger.Error("flashcard_tts_failed", ex.GetType().Name);
        }
    }
}
