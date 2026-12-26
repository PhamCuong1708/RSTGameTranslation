using System;
using System.Collections.Generic;
using System.IO;
using RSTGameTranslation.Learning.Core.Storage;
using Xunit;

namespace RST.Learning.Core.Tests;

public sealed class LearningDbContextTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public LearningDbContextTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rst-db-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "learning.db");
    }

    [Fact]
    public void InitializeSchema_CreatesAllExpectedTablesAndIsIdempotent()
    {
        var db = new LearningDbContext(_dbPath);
        db.InitializeSchema();
        db.InitializeSchema(); // Must be idempotent

        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            tables.Add(reader.GetString(0));
        }

        Assert.Contains("schema_migrations", tables);
        Assert.Contains("story_profiles", tables);
        Assert.Contains("characters", tables);
        Assert.Contains("relationships", tables);
        Assert.Contains("glossary_terms", tables);
        Assert.Contains("vocab_items", tables);
        Assert.Contains("cards", tables);
        Assert.Contains("review_logs", tables);
        Assert.Contains("ai_usage_daily", tables);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
