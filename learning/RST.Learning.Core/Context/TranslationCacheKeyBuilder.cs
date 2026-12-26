using System;

namespace RSTGameTranslation.Learning.Core.Context;

/// <summary>
/// Builds deterministic translation cache context keys that incorporate
/// storyProfileId and storyProfileVersion so any edit to pronouns, characters,
/// relationships, or glossary terms immediately invalidates stale cached translations.
/// </summary>
public static class TranslationCacheKeyBuilder
{
    public static string BuildCacheContextKey(
        string service,
        string model,
        string sourceLanguage,
        string targetLanguage,
        string prompt,
        string gameInfo,
        long storyProfileId,
        int storyProfileVersion)
    {
        return string.Join(
            "\u001F",
            service ?? string.Empty,
            model ?? string.Empty,
            sourceLanguage ?? string.Empty,
            targetLanguage ?? string.Empty,
            prompt ?? string.Empty,
            gameInfo ?? string.Empty,
            $"sp:{storyProfileId}:v{storyProfileVersion}");
    }
}
