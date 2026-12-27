using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using RSTGameTranslation.Learning.Core.Context;
using RSTGameTranslation.Learning.Core.CostControl;
using RSTGameTranslation.Learning.Core.Logging;
using RSTGameTranslation.Learning.Core.Models;

namespace RSTGameTranslation.Learning.Core.RegionTranslate;

public sealed record TranslatedBubble(
    int Index,
    SpeechBubble Bubble,
    string TranslatedText);

public sealed record RegionTranslationResult(
    string SourceText,
    string TranslatedText,
    string EffectiveProvider,
    string EffectiveModel,
    bool FromCache,
    bool UsedFallback,
    string? FallbackFromProvider,
    string? WarningMessage,
    bool BlockedByBudget,
    IReadOnlyList<TranslatedBubble>? Bubbles = null,
    bool MultiBubbleParseFallback = false);

/// <summary>
/// Coordinates on-demand drag-select region translation:
/// - Zero OCR or API calls until TranslateRegionAsync / TranslateBubblesAsync is explicitly called on mouse-up.
/// - Supports both single speech bubbles and numbered multi-bubble batches ([1], [2], [3]) in ONE single request.
/// - Caches by (bubble texts &amp; grouping boundaries + reading direction + provider + model + languages + storyProfileId + storyProfileVersion).
/// - Compiles StoryContext pronoun/glossary rules for Group A providers.
/// - Enforces ApiBudgetGuard (including per-provider rate limit &amp; Retry-After).
/// - Surfaces explicit fallback warnings when falling back to Google Translate Free or when multi-bubble parsing falls back to combined text (0 extra requests).
/// </summary>
public sealed class RegionTranslationService
{
    private const int MaxCacheEntries = 500;
    private static readonly Regex LeadingNumberPrefixRegex = new(@"^\s*(?:\[(\d+|TITLE|SFX|Tiêu đề|Âm thanh)\]|(\d+)[\.\)\:])\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly ApiBudgetGuard _budgetGuard;
    private readonly SafeOperationalLogger? _logger;
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, CachedRegionTranslation> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _lru = new();

    public int ApiRequestCount { get; private set; }
    public int CacheHitCount { get; private set; }

    public RegionTranslationService(ApiBudgetGuard budgetGuard, SafeOperationalLogger? logger = null)
    {
        _budgetGuard = budgetGuard ?? throw new ArgumentNullException(nameof(budgetGuard));
        _logger = logger;
    }

    public Task<RegionTranslationResult> TranslateRegionAsync(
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
            return Task.FromResult(new RegionTranslationResult(
                string.Empty, string.Empty, primaryService, primaryModel,
                false, false, null, null, false, Array.Empty<TranslatedBubble>()));
        }

        var singleBubble = new SpeechBubble(
            Index: 1,
            Lines: new[] { new OcrLineBox(trimmed, 0, 0, 100, 20) },
            Text: trimmed,
            Bounds: new RectD(0, 0, 100, 20));

        return TranslateBubblesAsync(
            bubbles: new[] { singleBubble },
            sourceLanguage: sourceLanguage,
            targetLanguage: targetLanguage,
            readingDirection: ReadingDirection.LeftToRight,
            primaryService: primaryService,
            primaryModel: primaryModel,
            basePrompt: basePrompt,
            storyBundle: storyBundle,
            recentPairs: recentPairs,
            primaryTranslateRawAsync: primaryTranslateRawAsync,
            googleFreeFallbackRawAsync: googleFreeFallbackRawAsync,
            allowExplicitGoogleFallback: allowExplicitGoogleFallback,
            enforceBudgetHere: enforceBudgetHere);
    }

    public async Task<RegionTranslationResult> TranslateBubblesAsync(
        IReadOnlyList<SpeechBubble> bubbles,
        string sourceLanguage,
        string targetLanguage,
        ReadingDirection readingDirection,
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
        int dialogueCounter = 0;
        var validBubbles = new List<SpeechBubble>();
        foreach (var b in bubbles ?? Array.Empty<SpeechBubble>())
        {
            if (string.IsNullOrWhiteSpace(b.Text))
                continue;
            int idx = b.Kind == BubbleKind.Dialogue ? ++dialogueCounter : 0;
            validBubbles.Add(b with { Index = idx, Text = b.Text.Trim() });
        }

        if (validBubbles.Count == 0)
        {
            return new RegionTranslationResult(
                string.Empty, string.Empty, primaryService, primaryModel,
                false, false, null, null, false, Array.Empty<TranslatedBubble>());
        }

        string combinedSource = FormatCombinedSource(validBubbles);
        long profileId = storyBundle?.Profile.Id ?? 0;
        int profileVersion = storyBundle?.Profile.Version ?? 0;
        string cacheKey = BuildBubblesCacheKey(validBubbles, sourceLanguage, targetLanguage, readingDirection, primaryService, primaryModel, profileId, profileVersion);

        lock (_cacheLock)
        {
            if (_cache.TryGetValue(cacheKey, out var cached))
            {
                CacheHitCount++;
                _logger?.Info("region_translate_cache_hit", engine: cached.Provider);
                var cachedBubbles = BuildTranslatedBubbles(validBubbles, cached.BubbleTranslations);
                return new RegionTranslationResult(
                    SourceText: combinedSource,
                    TranslatedText: cached.CombinedTranslation,
                    EffectiveProvider: cached.Provider,
                    EffectiveModel: cached.Model,
                    FromCache: true,
                    UsedFallback: cached.UsedFallback,
                    FallbackFromProvider: cached.UsedFallback ? primaryService : null,
                    WarningMessage: cached.Warning,
                    BlockedByBudget: false,
                    Bubbles: cachedBubbles,
                    MultiBubbleParseFallback: cached.ParseFallback);
            }
        }

        var compiled = ContextPromptCompiler.Compile(primaryService, storyBundle, recentPairs: recentPairs);
        string fullPrompt = string.IsNullOrEmpty(compiled.PromptAddendum)
            ? basePrompt
            : basePrompt + "\n\n" + compiled.PromptAddendum;

        var textBlocks = validBubbles.Count == 1
            ? new[] { new { id = "region_0", text = validBubbles[0].Text } }
            : validBubbles.Select((b, idx) => new
            {
                id = $"region_{idx}",
                text = b.Kind switch
                {
                    BubbleKind.TitleOrSfx => $"[TITLE] {b.Text}",
                    BubbleKind.Sfx => $"[SFX] {b.Text}",
                    _ => $"[{b.Index}] {b.Text}"
                }
            }).ToArray();

        var payload = new
        {
            source_language = sourceLanguage,
            target_language = targetLanguage,
            text_blocks = textBlocks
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

        List<string>? parsedBubbleTranslations = null;
        string? combinedFallbackTranslation = null;
        bool parseFallback = false;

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

                if (TryParseMultiBubbleResponse(raw, validBubbles.Count, out var perBubble, out string? combinedRaw))
                {
                    parsedBubbleTranslations = perBubble;
                }
                else if (!string.IsNullOrWhiteSpace(combinedRaw))
                {
                    // Multi-bubble parse failed: DO NOT call API again; fall back to combined text with explicit warning
                    combinedFallbackTranslation = combinedRaw.Trim();
                    parseFallback = validBubbles.Count > 1;
                }
            }

            if (parsedBubbleTranslations == null && string.IsNullOrEmpty(combinedFallbackTranslation))
            {
                primaryFailureReason = "PROVIDER_ERROR_OR_EMPTY";
            }
        }

        if (parsedBubbleTranslations != null)
        {
            for (int i = 0; i < parsedBubbleTranslations.Count && i < validBubbles.Count; i++)
            {
                parsedBubbleTranslations[i] = ProperNounCasingNormalizer.Normalize(
                    parsedBubbleTranslations[i],
                    validBubbles[i].Text,
                    storyBundle);
            }

            string combinedTrans = FormatCombinedTranslations(parsedBubbleTranslations);
            PutCache(cacheKey, new CachedRegionTranslation(
                combinedTrans,
                parsedBubbleTranslations,
                primaryService,
                primaryModel,
                UsedFallback: false,
                Warning: compiled.WarningMessage,
                ParseFallback: false));

            _logger?.Info("region_translate_completed", engine: primaryService, itemCount: validBubbles.Count);
            return new RegionTranslationResult(
                SourceText: combinedSource,
                TranslatedText: combinedTrans,
                EffectiveProvider: primaryService,
                EffectiveModel: primaryModel,
                FromCache: false,
                UsedFallback: false,
                FallbackFromProvider: null,
                WarningMessage: compiled.WarningMessage,
                BlockedByBudget: false,
                Bubbles: BuildTranslatedBubbles(validBubbles, parsedBubbleTranslations),
                MultiBubbleParseFallback: false);
        }

        if (!string.IsNullOrEmpty(combinedFallbackTranslation))
        {
            combinedFallbackTranslation = ProperNounCasingNormalizer.Normalize(
                combinedFallbackTranslation,
                combinedSource,
                storyBundle);
            string parseWarn = "Không tách được bản dịch theo từng bong bóng — đang hiển thị gộp (0 lượt gọi thêm).";
            string mergedWarn = string.IsNullOrWhiteSpace(compiled.WarningMessage)
                ? parseWarn
                : compiled.WarningMessage + " | " + parseWarn;

            var singleFallbackList = new List<string> { combinedFallbackTranslation };
            PutCache(cacheKey, new CachedRegionTranslation(
                combinedFallbackTranslation,
                singleFallbackList,
                primaryService,
                primaryModel,
                UsedFallback: false,
                Warning: mergedWarn,
                ParseFallback: parseFallback));

            _logger?.Warn("region_translate_parse_fallback", engine: primaryService, errorCode: "MULTIBUBBLE_PARSE_FALLBACK");
            return new RegionTranslationResult(
                SourceText: combinedSource,
                TranslatedText: combinedFallbackTranslation,
                EffectiveProvider: primaryService,
                EffectiveModel: primaryModel,
                FromCache: false,
                UsedFallback: false,
                FallbackFromProvider: null,
                WarningMessage: mergedWarn,
                BlockedByBudget: false,
                Bubbles: BuildTranslatedBubbles(validBubbles, singleFallbackList),
                MultiBubbleParseFallback: parseFallback);
        }

        // Explicit fallback to Google Translate Free when primary LLM fails or is rate-limited
        if (allowExplicitGoogleFallback &&
            googleFreeFallbackRawAsync != null &&
            !string.Equals(primaryService, "Google Translate", StringComparison.OrdinalIgnoreCase))
        {
            // For Google Translate Free, strip [1] prefix so it translates each block cleanly
            var googlePayload = new
            {
                source_language = sourceLanguage,
                target_language = targetLanguage,
                text_blocks = validBubbles.Select((b, idx) => new { id = $"region_{idx}", text = b.Text }).ToArray()
            };
            string googleJson = JsonSerializer.Serialize(googlePayload, new JsonSerializerOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });

            ApiRequestCount++;
            string? fallbackRaw = await googleFreeFallbackRawAsync(googleJson, string.Empty);
            string? fbCombined = null;
            List<string> fbBubbles = new();
            bool parsedFb = !string.IsNullOrEmpty(fallbackRaw) &&
                            TryParseMultiBubbleResponse(fallbackRaw, validBubbles.Count, out fbBubbles, out fbCombined);

            if (parsedFb)
            {
                string warning =
                    $"Fallback: {primaryService} → Google Translate miễn phí ({primaryFailureReason ?? "lỗi/quota"}) — không đảm bảo nhất quán xưng hô & tên riêng!";
                _logger?.Warn("region_translate_fallback_used", engine: "Google Translate", errorCode: primaryFailureReason ?? "FALLBACK");

                return new RegionTranslationResult(
                    SourceText: combinedSource,
                    TranslatedText: FormatCombinedTranslations(fbBubbles),
                    EffectiveProvider: "Google Translate",
                    EffectiveModel: "Free",
                    FromCache: false,
                    UsedFallback: true,
                    FallbackFromProvider: primaryService,
                    WarningMessage: warning,
                    BlockedByBudget: blockedByBudget,
                    Bubbles: BuildTranslatedBubbles(validBubbles, fbBubbles),
                    MultiBubbleParseFallback: false);
            }
            else if (!string.IsNullOrWhiteSpace(fbCombined))
            {
                string warning =
                    $"Fallback: {primaryService} → Google Translate miễn phí ({primaryFailureReason ?? "lỗi/quota"}) — không đảm bảo nhất quán xưng hô & tên riêng!";
                _logger?.Warn("region_translate_fallback_used", engine: "Google Translate", errorCode: primaryFailureReason ?? "FALLBACK");

                return new RegionTranslationResult(
                    SourceText: combinedSource,
                    TranslatedText: fbCombined.Trim(),
                    EffectiveProvider: "Google Translate",
                    EffectiveModel: "Free",
                    FromCache: false,
                    UsedFallback: true,
                    FallbackFromProvider: primaryService,
                    WarningMessage: warning,
                    BlockedByBudget: blockedByBudget,
                    Bubbles: BuildTranslatedBubbles(validBubbles, new[] { fbCombined.Trim() }),
                    MultiBubbleParseFallback: validBubbles.Count > 1);
            }
        }

        return new RegionTranslationResult(
            SourceText: combinedSource,
            TranslatedText: string.Empty,
            EffectiveProvider: primaryService,
            EffectiveModel: primaryModel,
            FromCache: false,
            UsedFallback: false,
            FallbackFromProvider: null,
            WarningMessage: primaryFailureReason ?? "Không dịch được vùng đã chọn.",
            BlockedByBudget: blockedByBudget,
            Bubbles: BuildTranslatedBubbles(validBubbles, Array.Empty<string>()),
            MultiBubbleParseFallback: false);
    }

    public static bool TryParseMultiBubbleResponse(
        string raw,
        int expectedCount,
        out List<string> perBubbleTranslations,
        out string? combinedFallbackText)
    {
        perBubbleTranslations = new List<string>();
        combinedFallbackText = null;

        if (string.IsNullOrWhiteSpace(raw) || expectedCount <= 0)
            return false;

        var parsedById = RetranslationWorkflow.ParseTranslationsById(raw);
        if (parsedById.Count > 0)
        {
            // 1) Exact match for region_0 .. region_{n-1}
            bool allPresent = true;
            var exact = new List<string>(expectedCount);
            for (int i = 0; i < expectedCount; i++)
            {
                if (parsedById.TryGetValue($"region_{i}", out string? val) && !string.IsNullOrWhiteSpace(val))
                {
                    exact.Add(StripLeadingNumberTag(val));
                }
                else
                {
                    allPresent = false;
                    break;
                }
            }

            if (allPresent)
            {
                perBubbleTranslations = exact;
                return true;
            }

            // 2) Sometimes an LLM packs all numbered lines "[1] ...\n[2] ..." into region_0
            if (expectedCount > 1 && parsedById.Count == 1)
            {
                string onlyVal = parsedById.Values.First();
                if (TryParseNumberedLines(onlyVal, expectedCount, out var fromPacked))
                {
                    perBubbleTranslations = fromPacked;
                    return true;
                }

                combinedFallbackText = onlyVal.Trim();
                return false;
            }

            // Partial JSON blocks: combine into fallback text without calling API again
            combinedFallbackText = string.Join("\n", parsedById.Values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()));
            return false;
        }

        // 3) Plain text numbered response: "[1] ...\n[2] ..."
        if (expectedCount > 1 && TryParseNumberedLines(raw, expectedCount, out var numbered))
        {
            perBubbleTranslations = numbered;
            return true;
        }

        if (expectedCount == 1)
        {
            string cleaned = StripLeadingNumberTag(raw.Trim());
            if (!string.IsNullOrWhiteSpace(cleaned))
            {
                perBubbleTranslations = new List<string> { cleaned };
                return true;
            }
        }

        combinedFallbackText = raw.Trim();
        return false;
    }

    private static bool TryParseNumberedLines(string text, int expectedCount, out List<string> items)
    {
        items = new List<string>();
        var map = new Dictionary<int, string>();
        int currentNumber = -1;

        foreach (string rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            var m = LeadingNumberPrefixRegex.Match(line);
            if (m.Success)
            {
                string numStr = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (int.TryParse(numStr, out int num) && num >= 1 && num <= expectedCount)
                {
                    currentNumber = num;
                    string content = line[m.Length..].Trim();
                    map[num] = content;
                    continue;
                }
            }

            if (currentNumber >= 1 && map.ContainsKey(currentNumber))
            {
                map[currentNumber] = string.IsNullOrEmpty(map[currentNumber])
                    ? line
                    : map[currentNumber] + " " + line;
            }
        }

        if (map.Count != expectedCount)
            return false;

        for (int i = 1; i <= expectedCount; i++)
        {
            if (!map.TryGetValue(i, out string? val) || string.IsNullOrWhiteSpace(val))
                return false;
            items.Add(val.Trim());
        }

        return true;
    }

    private static bool IsLikelyChapterTitle(string text)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return false;
        // Multi-word title (e.g. "DISCOUNT NIPPLES", "CHAPTER 12") is a title, not a sound effect
        string[] words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 2 && !trimmed.EndsWith("!", StringComparison.Ordinal);
    }

    private static string StripLeadingNumberTag(string text)
    {
        string trimmed = (text ?? string.Empty).Trim();
        var m = LeadingNumberPrefixRegex.Match(trimmed);
        return m.Success ? trimmed[m.Length..].Trim() : trimmed;
    }

    private static IReadOnlyList<TranslatedBubble> BuildTranslatedBubbles(
        IReadOnlyList<SpeechBubble> bubbles,
        IReadOnlyList<string> translations)
    {
        var list = new List<TranslatedBubble>(bubbles.Count);
        for (int i = 0; i < bubbles.Count; i++)
        {
            string t = i < translations.Count ? translations[i] : string.Empty;
            list.Add(new TranslatedBubble(bubbles[i].Index, bubbles[i], t));
        }
        return list;
    }

    private static string FormatCombinedSource(IReadOnlyList<SpeechBubble> bubbles)
    {
        if (bubbles.Count == 1)
            return bubbles[0].Text;
        return string.Join("\n", bubbles.Select((b, idx) => $"[{idx + 1}] {b.Text}"));
    }

    private static string FormatCombinedTranslations(IReadOnlyList<string> translations)
    {
        if (translations.Count == 1)
            return translations[0];
        return string.Join("\n", translations.Select((t, idx) => $"[{idx + 1}] {t}"));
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

    public static string BuildBubblesCacheKey(
        IReadOnlyList<SpeechBubble> bubbles,
        string sourceLanguage,
        string targetLanguage,
        ReadingDirection readingDirection,
        string service,
        string model,
        long storyProfileId,
        int storyProfileVersion)
    {
        // Include explicit bubble boundaries so merging/splitting changes the cache key
        string groupedPayload = string.Join("\u001E", bubbles.Select((b, i) => $"{i + 1}:{b.Text.Trim()}"));
        return string.Join(
            "\u001F",
            $"b:{bubbles.Count}",
            $"dir:{readingDirection}",
            groupedPayload,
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

    private void PutCache(string key, CachedRegionTranslation value)
    {
        lock (_cacheLock)
        {
            if (_cache.ContainsKey(key))
            {
                _cache[key] = value;
                return;
            }

            if (_cache.Count >= MaxCacheEntries && _lru.Last != null)
            {
                _cache.Remove(_lru.Last.Value);
                _lru.RemoveLast();
            }

            _cache[key] = value;
            _lru.AddFirst(key);
        }
    }

    private sealed record CachedRegionTranslation(
        string CombinedTranslation,
        List<string> BubbleTranslations,
        string Provider,
        string Model,
        bool UsedFallback,
        string? Warning,
        bool ParseFallback);
}
