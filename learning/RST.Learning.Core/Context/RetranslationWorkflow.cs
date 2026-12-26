using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using RSTGameTranslation.Learning.Core.CostControl;
using RSTGameTranslation.Learning.Core.Logging;

namespace RSTGameTranslation.Learning.Core.Context;

public sealed record RetranslationResult(
    IReadOnlyList<DialogueBlockRecord> UpdatedBlocks,
    int RequestsSent,
    bool BlockedByBudget,
    string? WarningMessage);

/// <summary>
/// Orchestrates cost estimation and version-preserving re-translation of dialogue blocks
/// using the active StoryContextBundle, ContextPromptCompiler, and ApiBudgetGuard.
/// </summary>
public sealed class RetranslationWorkflow
{
    private readonly StoryContextRepository _repository;
    private readonly ApiBudgetGuard _budgetGuard;
    private readonly SafeOperationalLogger? _logger;

    public RetranslationWorkflow(
        StoryContextRepository repository,
        ApiBudgetGuard budgetGuard,
        SafeOperationalLogger? logger = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _budgetGuard = budgetGuard ?? throw new ArgumentNullException(nameof(budgetGuard));
        _logger = logger;
    }

    public RetranslationCostEstimate EstimateCost(
        string translationService,
        long profileId,
        string sessionId,
        string basePrompt,
        IReadOnlyList<DialogueBlockRecord> blocks,
        int batchSize = ContextPromptCompiler.DefaultBatchSize)
    {
        if (blocks == null || blocks.Count == 0)
            return new RetranslationCostEstimate(0, 0, 0);

        StoryContextBundle? bundle = _repository.GetBundleByProfileId(profileId);
        var hints = blocks.Select(b => new CurrentBlockSpeakerHint(b.BlockKey, b.SourceText, b.SpeakerCharacterId, b.ListenerCharacterId)).ToList();
        var recent = _repository.GetRecentDialoguePairs(sessionId, profileId, maxCount: 5);
        var compiled = ContextPromptCompiler.Compile(translationService, bundle, hints, recent);

        string fullPrompt = string.IsNullOrEmpty(compiled.PromptAddendum)
            ? basePrompt
            : basePrompt + "\n\n" + compiled.PromptAddendum;

        return ContextPromptCompiler.EstimateRetranslationCost(
            blocks.Select(b => b.SourceText).ToList(),
            fullPrompt,
            batchSize);
    }

    /// <summary>
    /// Re-translates <paramref name="blocks"/> in batches using the latest profile version,
    /// appending new translation versions without overwriting previous versions.
    /// </summary>
    public async Task<RetranslationResult> RetranslateBlocksAsync(
        string sessionId,
        long profileId,
        string translationService,
        string translationModel,
        string sourceLanguage,
        string targetLanguage,
        string basePrompt,
        IReadOnlyList<DialogueBlockRecord> blocks,
        Func<string, string, Task<string?>> translateRawJsonAsync,
        bool enforceBudgetHere = false,
        int batchSize = ContextPromptCompiler.DefaultBatchSize)
    {
        if (blocks == null || blocks.Count == 0)
            return new RetranslationResult(Array.Empty<DialogueBlockRecord>(), 0, false, null);

        StoryContextBundle bundle = _repository.GetBundleByProfileId(profileId)
            ?? throw new InvalidOperationException($"Story profile {profileId} not found.");

        int safeBatch = Math.Max(1, batchSize);
        var updatedBlocks = new List<DialogueBlockRecord>();
        int requestsSent = 0;
        string? warning = null;

        var jsonOptions = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        foreach (DialogueBlockRecord[] batch in blocks.Chunk(safeBatch))
        {
            var hints = batch.Select(b => new CurrentBlockSpeakerHint(b.BlockKey, b.SourceText, b.SpeakerCharacterId, b.ListenerCharacterId)).ToList();
            var recent = _repository.GetRecentDialoguePairs(sessionId, profileId, maxCount: 5);
            CompiledContextResult compiled = ContextPromptCompiler.Compile(translationService, bundle, hints, recent);
            warning ??= compiled.WarningMessage;

            string fullPrompt = string.IsNullOrEmpty(compiled.PromptAddendum)
                ? basePrompt
                : basePrompt + "\n\n" + compiled.PromptAddendum;

            var payload = new
            {
                source_language = sourceLanguage,
                target_language = targetLanguage,
                text_blocks = batch.Select(b => new { id = b.BlockKey, text = b.SourceText }).ToList()
            };
            string jsonData = JsonSerializer.Serialize(payload, jsonOptions);

            if (enforceBudgetHere)
            {
                int estTokens = TokenUsageExtractor.EstimateRequestTokens(fullPrompt, jsonData);
                var auth = _budgetGuard.TryAuthorizeCall(estTokens);
                if (!auth.Allowed)
                {
                    _logger?.Warn("retranslate_budget_blocked", engine: translationService, errorCode: auth.DenialReasonCode);
                    return new RetranslationResult(updatedBlocks, requestsSent, BlockedByBudget: true, WarningMessage: auth.DenialReasonCode);
                }
            }

            requestsSent++;
            string? response = await translateRawJsonAsync(jsonData, fullPrompt);
            if (string.IsNullOrEmpty(response))
            {
                _logger?.Warn("retranslate_empty_response", engine: translationService, errorCode: "EMPTY_RESPONSE");
                continue;
            }

            if (enforceBudgetHere)
            {
                var usage = TokenUsageExtractor.ExtractUsage(fullPrompt, jsonData, response);
                _budgetGuard.RecordUsage(translationService, usage.InputTokens, usage.OutputTokens);
            }

            Dictionary<string, string> parsed = ParseTranslationsById(response);
            foreach (DialogueBlockRecord block in batch)
            {
                if (parsed.TryGetValue(block.BlockKey, out string? newTranslation) && !string.IsNullOrWhiteSpace(newTranslation))
                {
                    var recorded = _repository.RecordDialogueTranslation(
                        sessionId: sessionId,
                        profileId: profileId,
                        blockKey: block.BlockKey,
                        sourceText: block.SourceText,
                        translatedText: newTranslation.Trim(),
                        profileVersion: bundle.Profile.Version,
                        translationService: translationService,
                        translationModel: translationModel,
                        speakerCharacterId: block.SpeakerCharacterId,
                        listenerCharacterId: block.ListenerCharacterId);
                    updatedBlocks.Add(recorded);
                }
            }
        }

        _logger?.Info("retranslate_completed", engine: translationService, itemCount: updatedBlocks.Count);
        return new RetranslationResult(updatedBlocks, requestsSent, BlockedByBudget: false, WarningMessage: warning);
    }

    /// <summary>
    /// Parses standard RST translation JSON responses (direct text_blocks, Gemini candidates,
    /// OpenAI choices, or Google/Yandex translations array).
    /// </summary>
    public static Dictionary<string, string> ParseTranslationsById(string rawResponse)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(rawResponse))
            return result;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawResponse);
            JsonElement root = doc.RootElement;

            // Unwrap Gemini / Ollama / LM Studio envelope
            if (root.TryGetProperty("candidates", out JsonElement candidates) &&
                candidates.ValueKind == JsonValueKind.Array && candidates.GetArrayLength() > 0)
            {
                string? inner = candidates[0]
                    .GetProperty("content")
                    .GetProperty("parts")[0]
                    .GetProperty("text")
                    .GetString();
                return ParseInnerJson(inner);
            }

            // Unwrap OpenAI / Groq / Mistral / Custom API envelope
            if (root.TryGetProperty("choices", out JsonElement choices) &&
                choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                string? inner = choices[0]
                    .GetProperty("message")
                    .GetProperty("content")
                    .GetString();
                return ParseInnerJson(inner);
            }

            return ExtractFromRoot(root);
        }
        catch (JsonException)
        {
            return result;
        }
    }

    private static Dictionary<string, string> ParseInnerJson(string? text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
            return result;

        int start = text.IndexOf('{');
        int end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            return result;

        try
        {
            using JsonDocument innerDoc = JsonDocument.Parse(text.Substring(start, end - start + 1));
            return ExtractFromRoot(innerDoc.RootElement);
        }
        catch (JsonException)
        {
            return result;
        }
    }

    private static Dictionary<string, string> ExtractFromRoot(JsonElement root)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("text_blocks", out JsonElement blocks) && blocks.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in blocks.EnumerateArray())
            {
                if (item.TryGetProperty("id", out JsonElement idEl) && item.TryGetProperty("text", out JsonElement txtEl))
                {
                    string id = idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? "" : idEl.ToString();
                    string txt = txtEl.GetString() ?? "";
                    if (id.Length > 0 && txt.Length > 0)
                        result[id] = txt;
                }
            }
        }
        else if (root.TryGetProperty("translations", out JsonElement translations) && translations.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in translations.EnumerateArray())
            {
                if (item.TryGetProperty("id", out JsonElement idEl) && item.TryGetProperty("translated_text", out JsonElement txtEl))
                {
                    string id = idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? "" : idEl.ToString();
                    string txt = txtEl.GetString() ?? "";
                    if (id.Length > 0 && txt.Length > 0)
                        result[id] = txt;
                }
            }
        }

        return result;
    }
}
