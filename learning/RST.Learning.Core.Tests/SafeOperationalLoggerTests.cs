using System;
using System.IO;
using System.Text.Json;
using RSTGameTranslation.Learning.Core.Logging;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class SafeOperationalLoggerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _logPath;

    public SafeOperationalLoggerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rst-log-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _logPath = Path.Combine(_tempDir, "ops.log");
    }

    [Fact]
    public void InfoAndError_WriteValidStructuredOperationalJsonLines()
    {
        var logger = new SafeOperationalLogger(_logPath);
        logger.Info("snapshot_published", engine: "Gemini", latencyMs: 120, itemCount: 4);
        logger.Error("translation_failed", errorCode: "HTTP_429", engine: "Groq", httpStatus: 429);

        string[] lines = File.ReadAllLines(_logPath);
        Assert.Equal(2, lines.Length);

        using var doc1 = JsonDocument.Parse(lines[0]);
        Assert.Equal("INFO", doc1.RootElement.GetProperty("Level").GetString());
        Assert.Equal("snapshot_published", doc1.RootElement.GetProperty("EventName").GetString());
        Assert.Equal(4, doc1.RootElement.GetProperty("ItemCount").GetInt32());

        using var doc2 = JsonDocument.Parse(lines[1]);
        Assert.Equal("ERROR", doc2.RootElement.GetProperty("Level").GetString());
        Assert.Equal("HTTP_429", doc2.RootElement.GetProperty("ErrorCode").GetString());
        Assert.Equal(429, doc2.RootElement.GetProperty("HttpStatus").GetInt32());
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
