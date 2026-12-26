using RSTGameTranslation.Learning.Core.CostControl;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class TokenUsageExtractorTests
{
    [Theory]
    [InlineData("Gemini", false, true)]
    [InlineData("ChatGPT", false, true)]
    [InlineData("Groq", false, true)]
    [InlineData("Mistral", false, true)]
    [InlineData("Custom API", false, true)]
    [InlineData("Google Translate", true, true)]
    [InlineData("Google Translate", false, false)]
    [InlineData("Ollama", false, false)]
    [InlineData("LM Studio", false, false)]
    [InlineData("Firefox Translations", false, false)]
    [InlineData("Microsoft", false, false)]
    [InlineData("Yandex", false, false)]
    public void IsMeteredCloudProvider_ClassifiesAccurately(string service, bool googleCloud, bool expected)
    {
        Assert.Equal(expected, TokenUsageExtractor.IsMeteredCloudProvider(service, googleCloud));
    }

    [Fact]
    public void ExtractUsage_ParsesGeminiUsageMetadata()
    {
        const string response = """
            {
              "candidates": [],
              "usageMetadata": {
                "promptTokenCount": 120,
                "candidatesTokenCount": 45,
                "thoughtsTokenCount": 15
              }
            }
            """;

        var usage = TokenUsageExtractor.ExtractUsage("prompt", "{}", response);
        Assert.True(usage.FromProviderMetadata);
        Assert.Equal(120, usage.InputTokens);
        Assert.Equal(60, usage.OutputTokens);
    }

    [Fact]
    public void ExtractUsage_ParsesOpenAiCompatibleUsage()
    {
        const string response = """
            {
              "choices": [],
              "usage": {
                "prompt_tokens": 210,
                "completion_tokens": 85
              }
            }
            """;

        var usage = TokenUsageExtractor.ExtractUsage("prompt", "{}", response);
        Assert.True(usage.FromProviderMetadata);
        Assert.Equal(210, usage.InputTokens);
        Assert.Equal(85, usage.OutputTokens);
    }

    [Fact]
    public void ExtractUsage_FallsBackToCharEstimateWhenMetadataMissing()
    {
        var usage = TokenUsageExtractor.ExtractUsage("12345678", "12345678", "{\"text_blocks\":[]}");
        Assert.False(usage.FromProviderMetadata);
        Assert.True(usage.InputTokens > 0);
        Assert.True(usage.OutputTokens > 0);
    }
}
