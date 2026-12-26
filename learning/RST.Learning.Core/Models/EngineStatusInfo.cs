using System;
using System.Collections.Generic;

namespace RSTGameTranslation.Learning.Core.Models;

public sealed record ProviderCapability(
    string ServiceName,
    bool SupportsStructuredContext,
    bool IsLocalEngine);

public sealed record FallbackNotice(
    string PrimaryEngine,
    string FallbackEngine,
    string Reason,
    DateTimeOffset OccurredAtUtc);

public sealed record EngineStatusInfo(
    string OcrEngine,
    string TranslationService,
    string TranslationModel,
    bool SupportsPronounConsistency,
    FallbackNotice? ActiveFallback,
    string? BudgetBlockedReason = null);

/// <summary>
/// Authoritative classification of RST's 11 translation providers regarding whether
/// they honor long system/context prompts (required for consistent pronouns & proper nouns).
/// </summary>
public static class ProviderCapabilityCatalog
{
    private static readonly Dictionary<string, ProviderCapability> Capabilities =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // Group A: LLM providers that honor structured pronoun/glossary context
            ["Gemini"] = new("Gemini", SupportsStructuredContext: true, IsLocalEngine: false),
            ["ChatGPT"] = new("ChatGPT", SupportsStructuredContext: true, IsLocalEngine: false),
            ["Groq"] = new("Groq", SupportsStructuredContext: true, IsLocalEngine: false),
            ["Mistral"] = new("Mistral", SupportsStructuredContext: true, IsLocalEngine: false),
            ["Ollama"] = new("Ollama", SupportsStructuredContext: true, IsLocalEngine: true),
            ["LM Studio"] = new("LM Studio", SupportsStructuredContext: true, IsLocalEngine: true),
            ["Custom API"] = new("Custom API", SupportsStructuredContext: true, IsLocalEngine: false),

            // Group B: Pure MT engines that ignore prompt, previous_context, and game_info
            ["Google Translate"] = new("Google Translate", SupportsStructuredContext: false, IsLocalEngine: false),
            ["Microsoft"] = new("Microsoft", SupportsStructuredContext: false, IsLocalEngine: false),
            ["Yandex"] = new("Yandex", SupportsStructuredContext: false, IsLocalEngine: false),
            ["Firefox Translations"] = new("Firefox Translations", SupportsStructuredContext: false, IsLocalEngine: true),
        };

    public static ProviderCapability GetCapability(string? serviceName)
    {
        if (!string.IsNullOrWhiteSpace(serviceName) &&
            Capabilities.TryGetValue(serviceName.Trim(), out ProviderCapability? cap))
        {
            return cap;
        }

        return new ProviderCapability(serviceName ?? "Unknown", SupportsStructuredContext: false, IsLocalEngine: false);
    }

    public static bool SupportsPronounConsistency(string? serviceName) =>
        GetCapability(serviceName).SupportsStructuredContext;
}
