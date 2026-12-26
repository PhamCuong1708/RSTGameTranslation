using System;
using System.Collections.Generic;
using System.Linq;
using RSTGameTranslation.Learning.Core.Logging;

namespace RSTGameTranslation.Learning.Core.Security;

public sealed record ApiKeyMigrationReport(
    int MigratedKeyCount,
    int FailedKeyCount,
    IReadOnlyList<string> MigratedConfigKeys);

/// <summary>
/// Safely migrates legacy plaintext API keys from RST's config.txt dictionary into
/// Windows DPAPI storage (bound to the current user and provider endpoint).
/// Plaintext entries are scrubbed ONLY after round-trip DPAPI decryption is verified.
/// </summary>
public static class ApiKeyMigrationService
{
    public const string DpapiMarker = "<dpapi>";
    public const string PlaceholderValue = "<your API key here>";

    private static readonly string[] SingleKeyConfigKeys =
    {
        "gemini_api_key",
        "chatgpt_api_key",
        "groq_api_key",
        "mistral_api_key",
        "custom_api_key",
        "google_translate_api_key",
        "microsoft_api_key",
        "elevenlabs_api_key",
        "google_tts_api_key",
        "openai_realtime_api_key",
    };

    private static readonly string[] MultiKeyConfigKeys =
    {
        "gemini_api_keys",
        "chatgpt_api_keys",
        "groq_api_keys",
        "mistral_api_keys",
        "custom_api_keys",
        "google_translate_api_keys",
        "microsoft_api_keys",
    };

    public static IReadOnlyList<string> AllApiKeyConfigKeys { get; } =
        SingleKeyConfigKeys.Concat(MultiKeyConfigKeys).ToArray();

    public static bool IsPlaintextSecret(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        string trimmed = value.Trim();
        return !string.Equals(trimmed, PlaceholderValue, StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(trimmed, DpapiMarker, StringComparison.OrdinalIgnoreCase);
    }

    public static string GetCanonicalEndpoint(string configKey, string? customApiUrl = null)
    {
        return configKey.Trim().ToLowerInvariant() switch
        {
            "gemini_api_key" or "gemini_api_keys" => "https://generativelanguage.googleapis.com/v1beta",
            "chatgpt_api_key" or "chatgpt_api_keys" => "https://api.openai.com/v1",
            "groq_api_key" or "groq_api_keys" => "https://api.groq.com/openai/v1",
            "mistral_api_key" or "mistral_api_keys" => "https://api.mistral.ai/v1",
            "google_translate_api_key" or "google_translate_api_keys" => "https://translation.googleapis.com/language/translate/v2",
            "microsoft_api_key" or "microsoft_api_keys" => "https://api.cognitive.microsofttranslator.com",
            "elevenlabs_api_key" => "https://api.elevenlabs.io/v1",
            "google_tts_api_key" => "https://texttospeech.googleapis.com/v1",
            "openai_realtime_api_key" => "https://api.openai.com/v1/realtime",
            "custom_api_key" or "custom_api_keys" => string.IsNullOrWhiteSpace(customApiUrl)
                ? "custom-api://unconfigured"
                : DpapiSecretStore.NormalizeEndpoint(customApiUrl),
            _ => $"provider://{configKey.Trim().ToLowerInvariant()}"
        };
    }

    /// <summary>
    /// Scans <paramref name="configValues"/> for plaintext API keys, encrypts them into
    /// <paramref name="secretStore"/>, verifies decryption succeeds, and replaces the
    /// plaintext values with <see cref="DpapiMarker"/>.
    /// </summary>
    public static ApiKeyMigrationReport MigratePlaintextKeys(
        IDictionary<string, string> configValues,
        DpapiSecretStore secretStore,
        string? customApiUrl = null,
        SafeOperationalLogger? logger = null)
    {
        var migratedKeys = new List<string>();
        int failedCount = 0;

        foreach (string configKey in AllApiKeyConfigKeys)
        {
            if (!configValues.TryGetValue(configKey, out string? rawValue) || !IsPlaintextSecret(rawValue))
                continue;

            string endpoint = GetCanonicalEndpoint(configKey, customApiUrl);
            try
            {
                secretStore.SetSecret(configKey, endpoint, rawValue);
                SecretLookupResult verified = secretStore.TryGetSecretForRequest(configKey, endpoint);
                if (!verified.IsUsable || !string.Equals(verified.SecretValue, rawValue.Trim(), StringComparison.Ordinal))
                {
                    failedCount++;
                    logger?.Error("dpapi_migration_verify_failed", "VERIFY_MISMATCH", engine: configKey);
                    continue;
                }

                configValues[configKey] = DpapiMarker;
                migratedKeys.Add(configKey);
            }
            catch (Exception ex)
            {
                failedCount++;
                logger?.Error("dpapi_migration_failed", ex.GetType().Name, engine: configKey);
            }
        }

        if (migratedKeys.Count > 0)
        {
            logger?.Info("dpapi_migration_completed", itemCount: migratedKeys.Count);
        }

        return new ApiKeyMigrationReport(migratedKeys.Count, failedCount, migratedKeys);
    }
}
