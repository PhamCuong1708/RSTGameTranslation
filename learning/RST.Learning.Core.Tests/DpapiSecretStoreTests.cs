using System;
using System.IO;
using RSTGameTranslation.Learning.Core.Security;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class DpapiSecretStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _secretsPath;

    public DpapiSecretStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rst-learning-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _secretsPath = Path.Combine(_tempDir, "secrets.dat");
    }

    [Fact]
    public void SetAndGetSecret_RoundTripsAndDoesNotStorePlaintext()
    {
        var store = new DpapiSecretStore(_secretsPath);
        const string endpoint = "https://generativelanguage.googleapis.com/v1beta";
        const string apiKey = "AIzaSyTestSecretKeyValue123456789";

        store.SetSecret("Gemini", endpoint, apiKey);

        string diskContent = File.ReadAllText(_secretsPath);
        Assert.DoesNotContain(apiKey, diskContent, StringComparison.Ordinal);

        Assert.Equal(SecretLookupStatus.Found, store.GetStatus("Gemini", endpoint));
        var result = store.TryGetSecretForRequest("Gemini", endpoint + "/");
        Assert.True(result.IsUsable);
        Assert.Equal(apiKey, result.SecretValue);
    }

    [Fact]
    public void GetSecret_WhenEndpointChanges_ReturnsEndpointChangedAndNoSecret()
    {
        var store = new DpapiSecretStore(_secretsPath);
        store.SetSecret("Custom API", "https://api.example-a.com/v1", "sk-secret-a");

        var result = store.TryGetSecretForRequest("Custom API", "https://api.example-b.com/v1");

        Assert.Equal(SecretLookupStatus.EndpointChanged, result.Status);
        Assert.False(result.IsUsable);
        Assert.Null(result.SecretValue);
    }

    [Fact]
    public void RemoveSecret_DeletesStoredKey()
    {
        var store = new DpapiSecretStore(_secretsPath);
        const string endpoint = "https://api.groq.com/openai/v1";
        store.SetSecret("Groq", endpoint, "gsk_test_key");

        Assert.True(store.RemoveSecret("Groq"));
        Assert.Equal(SecretLookupStatus.NotConfigured, store.GetStatus("Groq", endpoint));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
