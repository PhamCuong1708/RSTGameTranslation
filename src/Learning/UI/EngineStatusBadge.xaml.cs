using System;
using System.Windows;
using System.Windows.Controls;
using RSTGameTranslation.Learning.Bridge;
using RSTGameTranslation.Learning.Core.CostControl;
using RSTGameTranslation.Learning.Core.Models;

namespace RSTGameTranslation.Learning.UI;

/// <summary>
/// Compact transparency badge displaying active OCR engine, translation engine/model,
/// daily/session AI quota usage, Group B pronoun-consistency warnings, and active fallbacks.
/// </summary>
public partial class EngineStatusBadge : System.Windows.Controls.UserControl
{
    public EngineStatusBadge()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        LearningBridge.Instance.EngineStatusChanged += OnEngineStatusChanged;
        LearningBridge.Instance.BudgetGuard.UsageChanged += OnUsageChanged;

        RenderStatus(LearningBridge.Instance.GetEngineStatus());
        RenderUsage(LearningBridge.Instance.BudgetGuard.GetUsageSnapshot());
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        LearningBridge.Instance.EngineStatusChanged -= OnEngineStatusChanged;
        LearningBridge.Instance.BudgetGuard.UsageChanged -= OnUsageChanged;
    }

    private void OnEngineStatusChanged(object? sender, EngineStatusInfo status)
    {
        Dispatcher.BeginInvoke(() => RenderStatus(status));
    }

    private void OnUsageChanged(object? sender, UsageSnapshot usage)
    {
        Dispatcher.BeginInvoke(() => RenderUsage(usage));
    }

    private void RenderStatus(EngineStatusInfo status)
    {
        OcrEngineText.Text = $"OCR: {status.OcrEngine}";
        string modelSuffix = string.IsNullOrWhiteSpace(status.TranslationModel)
            ? string.Empty
            : $" ({status.TranslationModel})";
        TranslationEngineText.Text = $"Translate: {status.TranslationService}{modelSuffix}";

        if (!status.SupportsPronounConsistency)
        {
            ContextWarningText.Text =
                $"Engine '{status.TranslationService}' không hỗ trợ ngữ cảnh — xưng hô & tên riêng sẽ không nhất quán. Hãy chọn Gemini/Groq/ChatGPT/Ollama.";
            ContextWarningText.Visibility = Visibility.Visible;
        }
        else
        {
            ContextWarningText.Visibility = Visibility.Collapsed;
        }

        if (status.ActiveFallback != null)
        {
            FallbackWarningText.Text =
                $"Fallback: {status.ActiveFallback.PrimaryEngine} -> {status.ActiveFallback.FallbackEngine} ({status.ActiveFallback.Reason})";
            FallbackWarningText.Visibility = Visibility.Visible;
        }
        else
        {
            FallbackWarningText.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(status.BudgetBlockedReason))
        {
            BudgetBlockedText.Text =
                $"Đã chạm hạn mức AI ngày — tạm chặn gọi API ({status.BudgetBlockedReason}).";
            BudgetBlockedText.Visibility = Visibility.Visible;
        }
        else
        {
            BudgetBlockedText.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderUsage(UsageSnapshot usage)
    {
        string reqCap = usage.MaxDailyRequests > 0 ? $"/{usage.MaxDailyRequests}" : string.Empty;
        string tokCap = usage.MaxDailyTokens > 0 ? $"/{usage.MaxDailyTokens:N0}" : string.Empty;
        UsageCounterText.Text = $"AI: {usage.DailyRequests}{reqCap} req | {usage.DailyTokens:N0}{tokCap} tok (buổi: {usage.SessionRequests})";
    }
}
