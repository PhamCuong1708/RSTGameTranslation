using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RSTGameTranslation.Learning.Core.Security;

public enum SecretLookupStatus
{
    Found,
    NotConfigured,
    EndpointChanged,
    CorruptedOrDifferentUser
}

public sealed record SecretLookupResult(SecretLookupStatus Status, string? SecretValue)
{
    public bool IsUsable => Status == SecretLookupStatus.Found && !string.IsNullOrEmpty(SecretValue);
}

/// <summary>
/// Stores API keys encrypted with Windows DPAPI (DataProtectionScope.CurrentUser),
/// bound to both the Windows account and the provider's normalized endpoint URL via
/// SHA-256 optional entropy. Changing the endpoint invalidates the stored key and
/// forces explicit re-entry.
/// </summary>
public sealed class DpapiSecretStore
{
    private readonly string _secretsFilePath;
    private readonly object _lock = new();

    private sealed class StoredSecretRecord
    {
        public string EndpointHashHex { get; set; } = string.Empty;
        public string CiphertextBase64 { get; set; } = string.Empty;
        public DateTimeOffset UpdatedAtUtc { get; set; }
    }

    public DpapiSecretStore(string secretsFilePath)
    {
        _secretsFilePath = secretsFilePath ?? throw new ArgumentNullException(nameof(secretsFilePath));
    }

    /// <summary>
    /// Encrypts and persists a provider API key bound to <paramref name="endpointUrl"/>.
    /// </summary>
    public void SetSecret(string providerId, string endpointUrl, string plainApiKey)
    {
        if (string.IsNullOrWhiteSpace(providerId))
            throw new ArgumentException("Provider ID is required.", nameof(providerId));
        if (string.IsNullOrWhiteSpace(endpointUrl))
            throw new ArgumentException("Endpoint URL is required.", nameof(endpointUrl));
        if (string.IsNullOrWhiteSpace(plainApiKey))
            throw new ArgumentException("API key cannot be empty.", nameof(plainApiKey));

        string normalizedProvider = NormalizeProvider(providerId);
        byte[] entropy = ComputeEntropy(normalizedProvider, endpointUrl);
        string endpointHashHex = Convert.ToHexString(entropy);

        byte[] plainBytes = Encoding.UTF8.GetBytes(plainApiKey.Trim());
        byte[] protectedBytes;
        try
        {
            protectedBytes = ProtectedData.Protect(plainBytes, entropy, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }

        lock (_lock)
        {
            var records = LoadRecordsUnsafe();
            records[normalizedProvider] = new StoredSecretRecord
            {
                EndpointHashHex = endpointHashHex,
                CiphertextBase64 = Convert.ToBase64String(protectedBytes),
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            SaveRecordsUnsafe(records);
        }
    }

    /// <summary>
    /// Checks whether a valid key is stored for the given provider and endpoint without
    /// returning the secret text. Safe for UI status display.
    /// </summary>
    public SecretLookupStatus GetStatus(string providerId, string endpointUrl)
    {
        var result = TryGetSecretForRequest(providerId, endpointUrl);
        return result.Status;
    }

    /// <summary>
    /// Decrypts the API key for an outgoing HTTP request. Never call this for UI display.
    /// </summary>
    public SecretLookupResult TryGetSecretForRequest(string providerId, string endpointUrl)
    {
        if (string.IsNullOrWhiteSpace(providerId) || string.IsNullOrWhiteSpace(endpointUrl))
            return new SecretLookupResult(SecretLookupStatus.NotConfigured, null);

        string normalizedProvider = NormalizeProvider(providerId);
        byte[] entropy = ComputeEntropy(normalizedProvider, endpointUrl);
        string expectedHashHex = Convert.ToHexString(entropy);

        StoredSecretRecord? record;
        lock (_lock)
        {
            var records = LoadRecordsUnsafe();
            if (!records.TryGetValue(normalizedProvider, out record))
                return new SecretLookupResult(SecretLookupStatus.NotConfigured, null);
        }

        if (!string.Equals(record.EndpointHashHex, expectedHashHex, StringComparison.OrdinalIgnoreCase))
        {
            return new SecretLookupResult(SecretLookupStatus.EndpointChanged, null);
        }

        try
        {
            byte[] cipherBytes = Convert.FromBase64String(record.CiphertextBase64);
            byte[] plainBytes = ProtectedData.Unprotect(cipherBytes, entropy, DataProtectionScope.CurrentUser);
            try
            {
                string secret = Encoding.UTF8.GetString(plainBytes);
                return new SecretLookupResult(SecretLookupStatus.Found, secret);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }
        catch (CryptographicException)
        {
            return new SecretLookupResult(SecretLookupStatus.CorruptedOrDifferentUser, null);
        }
        catch (FormatException)
        {
            return new SecretLookupResult(SecretLookupStatus.CorruptedOrDifferentUser, null);
        }
    }

    public bool RemoveSecret(string providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId))
            return false;

        string normalizedProvider = NormalizeProvider(providerId);
        lock (_lock)
        {
            var records = LoadRecordsUnsafe();
            if (!records.Remove(normalizedProvider))
                return false;

            SaveRecordsUnsafe(records);
            return true;
        }
    }

    public static string NormalizeEndpoint(string endpointUrl)
    {
        string trimmed = endpointUrl.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            var builder = new UriBuilder(uri)
            {
                Scheme = uri.Scheme.ToLowerInvariant(),
                Host = uri.Host.ToLowerInvariant(),
                Query = string.Empty,
                Fragment = string.Empty
            };
            return builder.Uri.AbsoluteUri.TrimEnd('/');
        }

        return trimmed.TrimEnd('/').ToLowerInvariant();
    }

    private static string NormalizeProvider(string providerId) =>
        providerId.Trim().ToLowerInvariant();

    private static byte[] ComputeEntropy(string normalizedProvider, string endpointUrl)
    {
        string bindingMaterial = $"RSTLearningDPAPIv1|{normalizedProvider}|{NormalizeEndpoint(endpointUrl)}";
        return SHA256.HashData(Encoding.UTF8.GetBytes(bindingMaterial));
    }

    private Dictionary<string, StoredSecretRecord> LoadRecordsUnsafe()
    {
        if (!File.Exists(_secretsFilePath))
            return new Dictionary<string, StoredSecretRecord>(StringComparer.OrdinalIgnoreCase);

        try
        {
            string json = File.ReadAllText(_secretsFilePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<Dictionary<string, StoredSecretRecord>>(json)
                ?? new Dictionary<string, StoredSecretRecord>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, StoredSecretRecord>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveRecordsUnsafe(Dictionary<string, StoredSecretRecord> records)
    {
        string? dir = Path.GetDirectoryName(_secretsFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = _secretsFilePath + ".tmp";
        string json = JsonSerializer.Serialize(records, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(tempPath, json, Encoding.UTF8);
        File.Move(tempPath, _secretsFilePath, overwrite: true);
    }
}
