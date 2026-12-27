using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using RSTGameTranslation.Learning.Core.Context;
using RSTGameTranslation.Learning.Core.CostControl;
using RSTGameTranslation.Learning.Core.Logging;
using RSTGameTranslation.Learning.Core.Models;

namespace RSTGameTranslation.Learning.Core.RegionTranslate;

public sealed record RegionTranslationResult(
    string SourceText,
    string TranslatedText,
    string EffectiveProvider,
    string EffectiveModel,
    bool FromCache,
    bool UsedFallback,
    string? FallbackFromProvider,
    string? WarningMessage,
    bool BlockedByBudget);

/// <summary>
/// Coordinates on-demand drag-select region translation:
/// - Zero OCR or API calls until TranslateRegionAsync is explicitly called on mouse-up.
/// - Caches by (normalizedSourceText + provider + model + languages + storyProfileId + storyProfileVersion).
/// - Compiles StoryContext pronoun/glossary rules for Group A providers.
/// - Enforces ApiBudgetGuard (including per-provider rate limit &amp; Retry-After).
/// - Surfaces explicit fallback warnings when falling back to Google Translate Free (never silent).
/// </summary>
public sealed class RegionTranslationService
{
    private const int MaxCacheEntries = 500;

    private readonly ApiBudgetGuard _budgetGuard;
    private readonly SafeOperationalLogger? _logger;
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, (string Translation, string Provider, string Model, bool UsedFallback, string? Warning)> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _lru = new();

    public int ApiRequestCount { get; private set; }
    public int CacheHitCount { get; private set; }

    public RegionTranslationService(ApiBudgetGuard budgetGuard, SafeOperationalLogger? logger = null)
    {
        _budgetGuard = budgetGuard ?? throw new ArgumentNullException(nameof(budgetGuard));
        _logger = logger;
    }

    public async Task<RegionTranslationResult> TranslateRegionAsync(
        string sourceText,
        string sourceLanguage,
        string targetLanguage,
        string primaryService,
        string primaryModel,
        string basePrompt,
        StoryContextBundle? storyBundle,
        IReadOnlyList<DialoguePairContext>? recentPairs,
        Func<string, string, Task<string?>> primaryTranslateRawAsync,
        Func<string, string, Task<string?>>? googleFreeFallbackRawAsync = null,
        bool allowExplicitGoogleFallback = true,
        bool enforceBudgetHere = false)
    {
        string trimmed = (sourceText ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return new RegionTranslationResult(string.Empty, string.Empty, primaryService, primaryModel, false, false, null, null, false);
        }

        long profileId = storyBundle?.Profile.Id ?? 0;
        int profileVersion = storyBundle?.Profile.Version ?? 0;
        string cacheKey = BuildRegionCacheKey(trimmed, sourceLanguage, targetLanguage, primaryService, primaryModel, profileId, profileVersion);

        lock (_cacheLock)
        {
            if (_cache.TryGetValue(cacheKey, out var cached))
            {
                CacheHitCount++;
                _logger?.Info("region_translate_cache_hit", engine: cached.Provider);
                return new RegionTranslationResult(
                    SourceText: trimmed,
                    TranslatedText: cached.Translation,
                    EffectiveProvider: cached.Provider,
                    EffectiveModel: cached.Model,
                    FromCache: true,
                    UsedFallback: cached.UsedFallback,
                    FallbackFromProvider: cached.UsedFallback ? primaryService : null,
                    WarningMessage: cached.Warning,
                    BlockedByBudget: false);
            }
        }

        var compiled = ContextPromptCompiler.Compile(primaryService, storyBundle, recentPairs: recentPairs);
        string fullPrompt = string.IsNullOrEmpty(compiled.PromptAddendum)
            ? basePrompt
            : basePrompt + "\n\n" + compiled.PromptAddendum;

        var payload = new
        {
            source_language = sourceLanguage,
            target_language = targetLanguage,
            text_blocks = new[] { new { id = "region_0", text = trimmed } }
        };
        string jsonData = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });

        string? primaryFailureReason = null;
        bool blockedByBudget = false;
        bool isMetered = TokenUsageExtractor.IsMeteredCloudProvider(primaryService, googleCloudApiEnabled: false);

        if (enforceBudgetHere && isMetered)
        {
            int estTokens = TokenUsageExtractor.EstimateRequestTokens(fullPrompt, jsonData);
            var auth = _budgetGuard.TryAuthorizeCall(estTokens, primaryService);
            if (!auth.Allowed)
            {
                blockedByBudget = true;
                primaryFailureReason = auth.RetryAfterSeconds > 0
                    ? $"{auth.DenialReasonCode} ({auth.RetryAfterSeconds}s)"
                    : (auth.DenialReasonCode ?? "BUDGET_LIMIT_REACHED");
                _logger?.Warn("region_translate_budget_blocked", engine: primaryService, errorCode: auth.DenialReasonCode);
            }
        }

        string? translated = null;
        if (!blockedByBudget)
        {
            ApiRequestCount++;
            string? raw = await primaryTranslateRawAsync(jsonData, fullPrompt);
            if (!string.IsNullOrEmpty(raw))
            {
                if (enforceBudgetHere && isMetered)
                {
                    var usage = TokenUsageExtractor.ExtractUsage(fullPrompt, jsonData, raw);
                    _budgetGuard.RecordUsage(primaryService, usage.InputTokens, usage.OutputTokens);
                }

                var parsed = RetranslationWorkflow.ParseTranslationsById(raw);
                if (parsed.TryGetValue("region_0", out string? t) && !string.IsNullOrWhiteSpace(t))
                {
                    translated = t.Trim();
                }
            }

            if (string.IsNullOrEmpty(translated))
            {
                primaryFailureReason = "PROVIDER_ERROR_OR_EMPTY";
            }
        }

        if (!string.IsNullOrEmpty(translated))
        {
            PutCache(cacheKey, translated, primaryService, primaryModel, usedFallback: false, compiled.WarningMessage);
            _logger?.Info("region_translate_completed", engine: primaryService);
            return new RegionTranslationResult(
                SourceText: trimmed,
                TranslatedText: translated,
                EffectiveProvider: primaryService,
                EffectiveModel: primaryModel,
                FromCache: false,
                UsedFallback: false,
                FallbackFromProvider: null,
                WarningMessage: compiled.WarningMessage,
                BlockedByBudget: false);
        }

        // Explicit fallback to Google Translate Free when primary LLM fails or is rate-limited
        if (allowExplicitGoogleFallback &&
            googleFreeFallbackRawAsync != null &&
            !string.Equals(primaryService, "Google Translate", StringComparison.OrdinalIgnoreCase))
        {
            ApiRequestCount++;
            string? fallbackRaw = await googleFreeFallbackRawAsync(jsonData, string.Empty);
            var parsedFallback = string.IsNullOrEmpty(fallbackRaw)
                ? new Dictionary<string, string>()
                : RetranslationWorkflow.ParseTranslationsById(fallbackRaw);

            if (parsedFallback.TryGetValue("region_0", out string? fbText) && !string.IsNullOrWhiteSpace(fbText))
            {
                string warning =
                    $"Fallback: {primaryService} → Google Translate miễn phí ({primaryFailureReason ?? "lỗi/quota"}) — không đảm bảo nhất quán xưng hô & tên riêng!";
                _logger?.Warn("region_translate_fallback_used", engine: "Google Translate", errorCode: primaryFailureReason ?? "FALLBACK");

                // Do NOT cache fallback under primary provider's key so next retry can use primary again once recovered
                return new RegionTranslationResult(
                    SourceText: trimmed,
                    TranslatedText: fbText.Trim(),
                    EffectiveProvider: "Google Translate",
                    EffectiveModel: "Free",
                    FromCache: false,
                    UsedFallback: true,
                    FallbackFromProvider: primaryService,
                    WarningMessage: warning,
                    BlockedByBudget: blockedByBudget);
            }
        }

        return new RegionTranslationResult(
            SourceText: trimmed,
            TranslatedText: string.Empty,
            EffectiveProvider: primaryService,
            EffectiveModel: primaryModel,
            FromCache: false,
            UsedFallback: false,
            FallbackFromProvider: null,
            WarningMessage: primaryFailureReason ?? "Không dịch được vùng đã chọn.",
            BlockedByBudget: blockedByBudget);
    }

    public static string BuildRegionCacheKey(
        string normalizedSourceText,
        string sourceLanguage,
        string targetLanguage,
        string service,
        string model,
        long storyProfileId,
        int storyProfileVersion)
    {
        return string.Join(
            "\u001F",
            normalizedSourceText.Trim(),
            sourceLanguage ?? string.Empty,
            targetLanguage ?? string.Empty,
            service ?? string.Empty,
            model ?? string.Empty,
            $"sp:{storyProfileId}:v{storyProfileVersion}");
    }

    public void ClearCache()
    {
        lock (_cacheLock)
        {
            _cache.Clear();
            _lru.Clear();
        }
    }

    private void PutCache(string key, string translation, string provider, string model, bool usedFallback, string? warning)
    {
        lock (_cacheLock)
        {
            if (_cache.ContainsKey(key))
            {
                _cache[key] = (translation, provider, model, usedFallback, warning);
                return;
            }

            if (_cache.Count >= MaxCacheEntries && _lru.Last != null)
            {
                _cache.Remove(_lru.Last.Value);
                _lru.RemoveLast();
            }

            _cache[key] = (translation, provider, model, usedFallback, warning);
            _lru.AddFirst(key);
        }
    }
}
