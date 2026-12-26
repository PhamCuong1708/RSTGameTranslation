using System;
using System.IO;
using RSTGameTranslation.Learning.Core.CostControl;
using RSTGameTranslation.Learning.Core.Storage;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class ApiBudgetGuardTests : IDisposable
{
    private readonly string _tempDir;
    private readonly LearningDbContext _db;

    public ApiBudgetGuardTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rst-budget-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new LearningDbContext(Path.Combine(_tempDir, "learning.db"));
        _db.InitializeSchema();
    }

    [Fact]
    public void TryAuthorizeCall_EnforcesDailyRequestAndTokenCaps()
    {
        var now = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
        var guard = new ApiBudgetGuard(_db, new ApiBudgetPolicy(MaxDailyRequests: 2, MaxDailyTokens: 1000), () => now);

        Assert.True(guard.TryAuthorizeCall(estimatedTokens: 300).Allowed);
        guard.RecordUsage("Gemini", inputTokens: 200, outputTokens: 100);

        // Token cap check before second call
        var overToken = guard.TryAuthorizeCall(estimatedTokens: 800);
        Assert.False(overToken.Allowed);
        Assert.Equal("DAILY_TOKEN_LIMIT_REACHED", overToken.DenialReasonCode);

        // Second call within token cap succeeds
        Assert.True(guard.TryAuthorizeCall(estimatedTokens: 500).Allowed);
        var snap = guard.RecordUsage("Gemini", inputTokens: 300, outputTokens: 200);
        Assert.Equal(2, snap.SessionRequests);
        Assert.Equal(800, snap.SessionTokens);
        Assert.Equal(2, snap.DailyRequests);
        Assert.Equal(800, snap.DailyTokens);

        // Third call blocked by daily request cap
        var overReq = guard.TryAuthorizeCall(estimatedTokens: 10);
        Assert.False(overReq.Allowed);
        Assert.Equal("DAILY_REQUEST_LIMIT_REACHED", overReq.DenialReasonCode);

        // Next UTC day resets daily usage cleanly
        now = now.AddDays(1);
        Assert.True(guard.TryAuthorizeCall(estimatedTokens: 100).Allowed);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
