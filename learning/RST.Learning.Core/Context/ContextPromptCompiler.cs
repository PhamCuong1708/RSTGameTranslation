using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RSTGameTranslation.Learning.Core.CostControl;
using RSTGameTranslation.Learning.Core.Models;

namespace RSTGameTranslation.Learning.Core.Context;

public sealed record CompiledContextResult(
    bool SupportsContext,
    string PromptAddendum,
    int EstimatedTokens,
    bool WasTruncated,
    string? WarningMessage);

public sealed record RetranslationCostEstimate(
    int BlockCount,
    int EstimatedRequests,
    int EstimatedInputTokens);

/// <summary>
/// Compiles a StoryContextBundle + current speaker hints + recent source->translated
/// dialogue pairs into a compact, deterministic prompt addendum for Group A (LLM)
/// providers under a strict token budget. Group B providers receive an explicit warning.
/// </summary>
public static class ContextPromptCompiler
{
    public const int DefaultMaxContextTokens = 600;
    public const int DefaultBatchSize = 10;

    public static CompiledContextResult Compile(
        string translationService,
        StoryContextBundle? bundle,
        IReadOnlyList<CurrentBlockSpeakerHint>? currentBlocks = null,
        IReadOnlyList<DialoguePairContext>? recentPairs = null,
        int maxContextTokens = DefaultMaxContextTokens)
    {
        if (!ProviderCapabilityCatalog.SupportsPronounConsistency(translationService))
        {
            string svcName = string.IsNullOrWhiteSpace(translationService) ? "Unknown" : translationService.Trim();
            return new CompiledContextResult(
                SupportsContext: false,
                PromptAddendum: string.Empty,
                EstimatedTokens: 0,
                WasTruncated: false,
                WarningMessage: $"Bộ dịch hiện tại ({svcName}) không hỗ trợ ngữ cảnh/system prompt — không thể đảm bảo nhất quán xưng hô và tên riêng. Hãy chuyển sang Gemini, Groq, ChatGPT, Mistral, Ollama, LM Studio hoặc Custom API.");
        }

        if (bundle == null)
        {
            return new CompiledContextResult(
                SupportsContext: true,
                PromptAddendum: string.Empty,
                EstimatedTokens: 0,
                WasTruncated: false,
                WarningMessage: null);
        }

        bool hasRules =
            !string.IsNullOrWhiteSpace(bundle.Profile.DefaultTone) ||
            !string.IsNullOrWhiteSpace(bundle.Profile.HonorificRules) ||
            bundle.Characters.Count > 0 ||
            bundle.Relationships.Count > 0 ||
            bundle.GlossaryTerms.Count > 0 ||
            (recentPairs != null && recentPairs.Count > 0);

        if (!hasRules)
        {
            return new CompiledContextResult(
                SupportsContext: true,
                PromptAddendum: string.Empty,
                EstimatedTokens: 0,
                WasTruncated: false,
                WarningMessage: null);
        }

        int budget = Math.Max(64, maxContextTokens);
        string combinedCurrentText = currentBlocks == null
            ? string.Empty
            : string.Join("\n", currentBlocks.Select(b => b.SourceText));
        var activeSpeakerIds = new HashSet<long>(
            (currentBlocks ?? Array.Empty<CurrentBlockSpeakerHint>())
                .SelectMany(b => new[] { b.SpeakerCharacterId, b.ListenerCharacterId })
                .Where(id => id.HasValue)
                .Select(id => id!.Value));

        var sb = new StringBuilder();
        bool truncated = false;

        // Mandatory invariant header
        AppendLineIfFits(sb, "[STORY CONSISTENCY RULES - STRICT]", budget, ref truncated, force: true);
        AppendLineIfFits(sb, "MUST strictly obey the pronouns, directed A->B address forms, proper nouns, and honorific rules below. NEVER invent or change pronouns or proper names across frames.", budget, ref truncated, force: true);

        if (!string.IsNullOrWhiteSpace(bundle.Profile.Title))
        {
            AppendLineIfFits(sb, $"Story: {bundle.Profile.Title} (Profile v{bundle.Profile.Version})", budget, ref truncated);
        }

        if (!string.IsNullOrWhiteSpace(bundle.Profile.DefaultTone))
        {
            AppendLineIfFits(sb, $"Tone: {bundle.Profile.DefaultTone}", budget, ref truncated);
        }

        if (!string.IsNullOrWhiteSpace(bundle.Profile.HonorificRules))
        {
            AppendLineIfFits(sb, $"JP Honorifics: {bundle.Profile.HonorificRules}", budget, ref truncated);
        }

        var charById = bundle.Characters.ToDictionary(c => c.Id);

        // 1. Prioritize relationships involving active speakers or characters mentioned in current blocks
        if (bundle.Relationships.Count > 0)
        {
            var orderedRelationships = bundle.Relationships
                .OrderByDescending(r =>
                    (activeSpeakerIds.Contains(r.SpeakerId) || activeSpeakerIds.Contains(r.ListenerId) ? 2 : 0) +
                    (MentionsCharacter(combinedCurrentText, charById.GetValueOrDefault(r.SpeakerId)) ||
                     MentionsCharacter(combinedCurrentText, charById.GetValueOrDefault(r.ListenerId)) ? 1 : 0))
                .ToList();

            bool headerAdded = false;
            foreach (var rel in orderedRelationships)
            {
                if (!charById.TryGetValue(rel.SpeakerId, out var spk) ||
                    !charById.TryGetValue(rel.ListenerId, out var lst))
                    continue;

                string line = $"- {spk.CanonicalName} -> {lst.CanonicalName}: self=\"{rel.SelfPronoun}\", address=\"{rel.AddressPronoun}\"" +
                              (string.IsNullOrWhiteSpace(rel.ToneNote) ? string.Empty : $" ({rel.ToneNote})");

                if (!headerAdded)
                {
                    if (!AppendLineIfFits(sb, "Pronoun Matrix (Speaker -> Listener):", budget, ref truncated))
                        break;
                    headerAdded = true;
                }

                if (!AppendLineIfFits(sb, line, budget, ref truncated))
                    break;
            }
        }

        // 2. Characters (prioritize active/mentioned)
        if (bundle.Characters.Count > 0)
        {
            var orderedChars = bundle.Characters
                .OrderByDescending(c =>
                    (activeSpeakerIds.Contains(c.Id) ? 2 : 0) +
                    (MentionsCharacter(combinedCurrentText, c) ? 1 : 0))
                .ToList();

            bool headerAdded = false;
            foreach (var c in orderedChars)
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(c.OriginalName))
                    parts.Add($"{c.OriginalName} => {c.CanonicalName}");
                else
                    parts.Add(c.CanonicalName);

                if (c.Aliases.Count > 0)
                    parts.Add($"aliases: {string.Join("/", c.Aliases)}");
                if (!string.IsNullOrWhiteSpace(c.Gender))
                    parts.Add(c.Gender);
                if (!string.IsNullOrWhiteSpace(c.AgeGroup))
                    parts.Add(c.AgeGroup);
                if (!string.IsNullOrWhiteSpace(c.DefaultSelfPronoun))
                    parts.Add($"self=\"{c.DefaultSelfPronoun}\"");
                if (!string.IsNullOrWhiteSpace(c.SpeechStyle))
                    parts.Add($"style: {c.SpeechStyle}");

                string line = "- " + string.Join(" | ", parts);
                if (!headerAdded)
                {
                    if (!AppendLineIfFits(sb, "Characters:", budget, ref truncated))
                        break;
                    headerAdded = true;
                }

                if (!AppendLineIfFits(sb, line, budget, ref truncated))
                    break;
            }
        }

        // 3. Glossary / Proper Nouns (prioritize terms present in current text)
        if (bundle.GlossaryTerms.Count > 0)
        {
            var orderedGlossary = bundle.GlossaryTerms
                .OrderByDescending(g => ContainsTerm(combinedCurrentText, g.SourceTerm, g.CaseSensitive) ? 1 : 0)
                .ToList();

            bool headerAdded = false;
            foreach (var g in orderedGlossary)
            {
                string line = $"- [{g.Category}] {g.SourceTerm} => {g.TargetTerm}";
                if (!headerAdded)
                {
                    if (!AppendLineIfFits(sb, "Proper Nouns & Glossary:", budget, ref truncated))
                        break;
                    headerAdded = true;
                }

                if (!AppendLineIfFits(sb, line, budget, ref truncated))
                    break;
            }
        }

        // 4. Current block speaker assignments
        if (currentBlocks != null && currentBlocks.Count > 0)
        {
            bool headerAdded = false;
            foreach (var b in currentBlocks)
            {
                string speakerLabel = b.SpeakerCharacterId.HasValue && charById.TryGetValue(b.SpeakerCharacterId.Value, out var spk)
                    ? spk.CanonicalName
                    : "Unknown/Narration";
                string listenerSuffix = b.ListenerCharacterId.HasValue && charById.TryGetValue(b.ListenerCharacterId.Value, out var lst)
                    ? $" -> {lst.CanonicalName}"
                    : string.Empty;

                string line = $"- {b.BlockId}: {speakerLabel}{listenerSuffix}";
                if (!headerAdded)
                {
                    if (!AppendLineIfFits(sb, "Current Block Speakers:", budget, ref truncated))
                        break;
                    headerAdded = true;
                }

                if (!AppendLineIfFits(sb, line, budget, ref truncated))
                    break;
            }
        }

        // 5. Recent source -> translated pairs (most recent prioritized, emitted chronologically)
        if (recentPairs != null && recentPairs.Count > 0)
        {
            var accepted = new List<string>();
            int headerCost = TokenUsageExtractor.EstimateTokens("Recent Dialogue (keep pronouns & names consistent):\n");
            int currentTokens = TokenUsageExtractor.EstimateTokens(sb.ToString());

            if (currentTokens + headerCost < budget)
            {
                int remaining = budget - currentTokens - headerCost;
                for (int i = recentPairs.Count - 1; i >= 0; i--)
                {
                    var pair = recentPairs[i];
                    string line = $"- [{pair.SpeakerLabel}] {CompactSnippet(pair.SourceText, 70)} => {CompactSnippet(pair.TranslatedText, 70)}";
                    int lineCost = TokenUsageExtractor.EstimateTokens(line + "\n");
                    if (lineCost <= remaining)
                    {
                        accepted.Add(line);
                        remaining -= lineCost;
                    }
                    else
                    {
                        truncated = true;
                        break;
                    }
                }

                if (accepted.Count > 0)
                {
                    accepted.Reverse();
                    sb.AppendLine("Recent Dialogue (keep pronouns & names consistent):");
                    foreach (string line in accepted)
                    {
                        sb.AppendLine(line);
                    }
                }
            }
            else
            {
                truncated = true;
            }
        }

        string result = sb.ToString().TrimEnd();
        int estimatedTokens = TokenUsageExtractor.EstimateTokens(result);
        return new CompiledContextResult(
            SupportsContext: true,
            PromptAddendum: result,
            EstimatedTokens: estimatedTokens,
            WasTruncated: truncated,
            WarningMessage: null);
    }

    public static RetranslationCostEstimate EstimateRetranslationCost(
        IReadOnlyList<string> sourceTexts,
        string compiledPromptWithContext,
        int batchSize = DefaultBatchSize)
    {
        if (sourceTexts == null || sourceTexts.Count == 0)
            return new RetranslationCostEstimate(0, 0, 0);

        int safeBatch = Math.Max(1, batchSize);
        int requestCount = (sourceTexts.Count + safeBatch - 1) / safeBatch;
        int promptTokens = TokenUsageExtractor.EstimateTokens(compiledPromptWithContext);
        int textTokens = sourceTexts.Sum(t => TokenUsageExtractor.EstimateTokens(t) + 6);
        int totalInputTokens = (promptTokens * requestCount) + textTokens;

        return new RetranslationCostEstimate(sourceTexts.Count, requestCount, totalInputTokens);
    }

    private static bool AppendLineIfFits(StringBuilder sb, string line, int maxTokens, ref bool truncated, bool force = false)
    {
        string candidate = sb.Length == 0 ? line : sb + "\n" + line;
        if (!force && TokenUsageExtractor.EstimateTokens(candidate) > maxTokens)
        {
            truncated = true;
            return false;
        }

        sb.AppendLine(line);
        return true;
    }

    private static bool MentionsCharacter(string text, CharacterProfile? character)
    {
        if (character == null || string.IsNullOrEmpty(text))
            return false;

        if (!string.IsNullOrWhiteSpace(character.OriginalName) &&
            text.Contains(character.OriginalName, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(character.CanonicalName) &&
            text.Contains(character.CanonicalName, StringComparison.OrdinalIgnoreCase))
            return true;

        return character.Aliases.Any(a =>
            !string.IsNullOrWhiteSpace(a) &&
            text.Contains(a, StringComparison.OrdinalIgnoreCase));
    }

    private static bool ContainsTerm(string text, string term, bool caseSensitive)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(term))
            return false;

        return text.Contains(term, caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    private static string CompactSnippet(string text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        string singleLine = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return singleLine.Length <= maxChars ? singleLine : singleLine.Substring(0, maxChars) + "...";
    }
}
