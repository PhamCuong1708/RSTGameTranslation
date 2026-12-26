using System;
using System.Collections.Generic;
using System.IO;
using RSTGameTranslation.Learning.Core.Security;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class ApiKeyMigrationServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly DpapiSecretStore _secretStore;

    public ApiKeyMigrationServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rst-migrate-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _secretStore = new DpapiSecretStore(Path.Combine(_tempDir, "secrets.dat"));
    }

    [Fact]
    public void MigratePlaintextKeys_EncryptsVerifiesAndScrubsPlaintext()
    {
        var configValues = new Dictionary<string, string>
        {
            ["gemini_api_key"] = "AIzaSyLiveKey123456",
            ["groq_api_keys"] = "gsk_key_one+++gsk_key_two",
            ["chatgpt_api_key"] = "<your API key here>",
            ["custom_api_key"] = "sk-custom-999",
            ["custom_api_url"] = "https://api.deepseek.com/v1",
            ["ocr_method"] = "OneOCR"
        };

        var report = ApiKeyMigrationService.MigratePlaintextKeys(
            configValues,
            _secretStore,
            customApiUrl: configValues["custom_api_url"]);

        Assert.Equal(3, report.MigratedKeyCount);
        Assert.Equal(0, report.FailedKeyCount);

        // Plaintext values must be scrubbed to marker
        Assert.Equal(ApiKeyMigrationService.DpapiMarker, configValues["gemini_api_key"]);
        Assert.Equal(ApiKeyMigrationService.DpapiMarker, configValues["groq_api_keys"]);
        Assert.Equal(ApiKeyMigrationService.DpapiMarker, configValues["custom_api_key"]);

        // Placeholders and non-key settings stay untouched
        Assert.Equal("<your API key here>", configValues["chatgpt_api_key"]);
        Assert.Equal("OneOCR", configValues["ocr_method"]);

        // Secrets are retrievable with matching endpoint
        string geminiEndpoint = ApiKeyMigrationService.GetCanonicalEndpoint("gemini_api_key");
        Assert.Equal("AIzaSyLiveKey123456", _secretStore.TryGetSecretForRequest("gemini_api_key", geminiEndpoint).SecretValue);

        string customEndpoint = ApiKeyMigrationService.GetCanonicalEndpoint("custom_api_key", "https://api.deepseek.com/v1");
        Assert.Equal("sk-custom-999", _secretStore.TryGetSecretForRequest("custom_api_key", customEndpoint).SecretValue);

        // Changing Custom API endpoint invalidates the migrated key
        string changedEndpoint = ApiKeyMigrationService.GetCanonicalEndpoint("custom_api_key", "https://api.other-host.com/v1");
        Assert.Equal(SecretLookupStatus.EndpointChanged, _secretStore.GetStatus("custom_api_key", changedEndpoint));

        // Re-running migration is idempotent (0 keys migrated)
        var secondRun = ApiKeyMigrationService.MigratePlaintextKeys(configValues, _secretStore, customApiUrl: configValues["custom_api_url"]);
        Assert.Equal(0, secondRun.MigratedKeyCount);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
