using System;
using System.Text.Json;

namespace RSTGameTranslation.Learning.Core.CostControl;

public readonly record struct TokenUsageEstimate(int InputTokens, int OutputTokens, bool FromProviderMetadata);

/// <summary>
/// Classifies metered cloud API providers and extracts token usage from provider
/// responses (Gemini usageMetadata, OpenAI-compatible usage) with a conservative
/// character-based fallback when metadata is absent.
/// </summary>
public static class TokenUsageExtractor
{
    public static bool IsMeteredCloudProvider(string? serviceName, bool googleCloudApiEnabled)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
            return false;

        return serviceName.Trim() switch
        {
            "Gemini" => true,
            "ChatGPT" => true,
            "Groq" => true,
            "Mistral" => true,
            "Custom API" => true,
            "Google Translate" => googleCloudApiEnabled,
            _ => false
        };
    }

    public static int EstimateTokens(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        return Math.Max(1, (text.Length + 3) / 4);
    }

    public static int EstimateRequestTokens(string? prompt, string? jsonData) =>
        EstimateTokens(prompt) + EstimateTokens(jsonData);

    public static TokenUsageEstimate ExtractUsage(string? prompt, string? jsonData, string? responseJson)
    {
        if (!string.IsNullOrWhiteSpace(responseJson))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(responseJson);
                JsonElement root = doc.RootElement;

                // Gemini format: usageMetadata.{promptTokenCount, candidatesTokenCount, thoughtsTokenCount}
                if (root.TryGetProperty("usageMetadata", out JsonElement geminiUsage) &&
                    geminiUsage.ValueKind == JsonValueKind.Object)
                {
                    int input = ReadInt(geminiUsage, "promptTokenCount");
                    int output = ReadInt(geminiUsage, "candidatesTokenCount") + ReadInt(geminiUsage, "thoughtsTokenCount");
                    if (input > 0 || output > 0)
                    {
                        return new TokenUsageEstimate(input, output, FromProviderMetadata: true);
                    }
                }

                // OpenAI / Groq / Mistral / Custom API format: usage.{prompt_tokens, completion_tokens}
                if (root.TryGetProperty("usage", out JsonElement openAiUsage) &&
                    openAiUsage.ValueKind == JsonValueKind.Object)
                {
                    int input = ReadInt(openAiUsage, "prompt_tokens");
                    int output = ReadInt(openAiUsage, "completion_tokens");
                    if (input > 0 || output > 0)
                    {
                        return new TokenUsageEstimate(input, output, FromProviderMetadata: true);
                    }
                }
            }
            catch (JsonException)
            {
                // Fall back to character-based estimate below.
            }
        }

        return new TokenUsageEstimate(
            EstimateRequestTokens(prompt, jsonData),
            EstimateTokens(responseJson),
            FromProviderMetadata: false);
    }

    private static int ReadInt(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int val)
            ? Math.Max(0, val)
            : 0;
}
