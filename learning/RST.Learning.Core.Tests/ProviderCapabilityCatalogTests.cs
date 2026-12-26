using RSTGameTranslation.Learning.Core.Models;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class ProviderCapabilityCatalogTests
{
    [Theory]
    [InlineData("Gemini")]
    [InlineData("ChatGPT")]
    [InlineData("Groq")]
    [InlineData("Mistral")]
    [InlineData("Ollama")]
    [InlineData("LM Studio")]
    [InlineData("Custom API")]
    public void GroupAProviders_SupportPronounConsistency(string provider)
    {
        Assert.True(ProviderCapabilityCatalog.SupportsPronounConsistency(provider));
    }

    [Theory]
    [InlineData("Google Translate")]
    [InlineData("Microsoft")]
    [InlineData("Yandex")]
    [InlineData("Firefox Translations")]
    public void GroupBProviders_DoNotSupportPronounConsistency(string provider)
    {
        Assert.False(ProviderCapabilityCatalog.SupportsPronounConsistency(provider));
    }
}
