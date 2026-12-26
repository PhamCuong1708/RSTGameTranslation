using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace RSTGameTranslation.Learning.Core.Logging;

/// <summary>
/// Structured operational event record. Intentionally restricted to operational
/// metadata and error codes; never carries API keys, source OCR text, translations,
/// prompts, or window titles/URLs.
/// </summary>
public sealed record OperationalEvent(
    DateTimeOffset TimestampUtc,
    string Level,
    string EventName,
    string? Engine = null,
    string? ErrorCode = null,
    int? HttpStatus = null,
    long? LatencyMs = null,
    int? ItemCount = null);

/// <summary>
/// Privacy-preserving operational logger that writes JSONL operational telemetry
/// strictly to a local file in %AppData%. Rotates automatically when exceeding
/// the size cap so disk usage remains bounded.
/// </summary>
public sealed class SafeOperationalLogger
{
    private const long MaxLogBytes = 2 * 1024 * 1024; // 2 MB cap
    private readonly string _logPath;
    private readonly object _writeLock = new();

    public SafeOperationalLogger(string logPath)
    {
        _logPath = logPath ?? throw new ArgumentNullException(nameof(logPath));
    }

    public void Info(string eventName, string? engine = null, long? latencyMs = null, int? itemCount = null) =>
        Write(new OperationalEvent(DateTimeOffset.UtcNow, "INFO", SanitizeToken(eventName), SanitizeOptional(engine), null, null, latencyMs, itemCount));

    public void Warn(string eventName, string? engine = null, string? errorCode = null, int? httpStatus = null) =>
        Write(new OperationalEvent(DateTimeOffset.UtcNow, "WARN", SanitizeToken(eventName), SanitizeOptional(engine), SanitizeOptional(errorCode), httpStatus, null, null));

    public void Error(string eventName, string errorCode, string? engine = null, int? httpStatus = null) =>
        Write(new OperationalEvent(DateTimeOffset.UtcNow, "ERROR", SanitizeToken(eventName), SanitizeOptional(engine), SanitizeToken(errorCode), httpStatus, null, null));

    private void Write(OperationalEvent entry)
    {
        try
        {
            string line = JsonSerializer.Serialize(entry);
            lock (_writeLock)
            {
                string? dir = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                RotateIfOversized();
                File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never crash the translation or learning pipeline.
        }
    }

    private void RotateIfOversized()
    {
        if (!File.Exists(_logPath))
            return;

        var info = new FileInfo(_logPath);
        if (info.Length < MaxLogBytes)
            return;

        string backupPath = _logPath + ".1";
        if (File.Exists(backupPath))
        {
            File.Delete(backupPath);
        }

        File.Move(_logPath, backupPath);
    }

    // Clamp tokens to short identifier-like strings so free-form content cannot slip into logs.
    private static string SanitizeToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "unknown";

        string trimmed = value.Trim();
        return trimmed.Length <= 64 ? trimmed : trimmed.Substring(0, 64);
    }

    private static string? SanitizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : SanitizeToken(value);
}
