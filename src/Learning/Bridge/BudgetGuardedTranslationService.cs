using System;
using System.Threading.Tasks;
using RSTGameTranslation.Learning.Core.CostControl;

namespace RSTGameTranslation.Learning.Bridge;

/// <summary>
/// Decorator around cloud ITranslationService implementations that enforces
/// ApiBudgetGuard daily request/token caps BEFORE sending any HTTP request and
/// records actual or estimated token usage after each completed call.
/// </summary>
internal sealed class BudgetGuardedTranslationService : ITranslationService
{
    private readonly ITranslationService _inner;
    private readonly string _serviceName;

    public BudgetGuardedTranslationService(ITranslationService inner, string serviceName)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _serviceName = serviceName ?? throw new ArgumentNullException(nameof(serviceName));
    }

    public async Task<string?> TranslateAsync(string jsonData, string prompt)
    {
        var bridge = LearningBridge.Instance;
        bridge.Initialize();

        int estimatedInputTokens = TokenUsageExtractor.EstimateRequestTokens(prompt, jsonData);
        BudgetAuthorizationResult auth = bridge.BudgetGuard.TryAuthorizeCall(estimatedInputTokens, _serviceName);
        if (!auth.Allowed)
        {
            string reasonCode = auth.DenialReasonCode ?? "BUDGET_LIMIT_REACHED";
            string detail = auth.RetryAfterSeconds > 0
                ? $"{reasonCode} (chờ {auth.RetryAfterSeconds}s)"
                : reasonCode;
            bridge.Logger.Warn("budget_limit_reached", engine: _serviceName, errorCode: reasonCode);
            bridge.ReportBudgetBlocked(_serviceName, detail);
            return null;
        }

        string? response = await _inner.TranslateAsync(jsonData, prompt);
        if (!string.IsNullOrEmpty(response))
        {
            TokenUsageEstimate usage = TokenUsageExtractor.ExtractUsage(prompt, jsonData, response);
            bridge.BudgetGuard.RecordUsage(_serviceName, usage.InputTokens, usage.OutputTokens);
            bridge.ClearBudgetBlocked();
        }

        return response;
    }
}
