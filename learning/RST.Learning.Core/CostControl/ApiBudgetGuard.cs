using System;
using RSTGameTranslation.Learning.Core.Storage;

namespace RSTGameTranslation.Learning.Core.CostControl;

public sealed record ApiBudgetPolicy(
    int MaxDailyRequests = 200,
    int MaxDailyTokens = 250_000);

public sealed record UsageSnapshot(
    int SessionRequests,
    long SessionTokens,
    int DailyRequests,
    long DailyTokens,
    int MaxDailyRequests,
    int MaxDailyTokens);

public sealed record BudgetAuthorizationResult(
    bool Allowed,
    string? DenialReasonCode,
    UsageSnapshot CurrentUsage);

/// <summary>
/// Tracks session and daily AI request/token usage in SQLite and enforces
/// user-configurable daily caps so on-demand AI calls stay predictable.
/// </summary>
public sealed class ApiBudgetGuard
{
    private readonly LearningDbContext _db;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _lock = new();

    private ApiBudgetPolicy _policy;
    private int _sessionRequests;
    private long _sessionTokens;

    public event EventHandler<UsageSnapshot>? UsageChanged;

    public ApiBudgetGuard(
        LearningDbContext db,
        ApiBudgetPolicy? policy = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _policy = policy ?? new ApiBudgetPolicy();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public ApiBudgetPolicy Policy
    {
        get { lock (_lock) return _policy; }
    }

    public void UpdatePolicy(ApiBudgetPolicy policy)
    {
        if (policy.MaxDailyRequests < 0 || policy.MaxDailyTokens < 0)
            throw new ArgumentOutOfRangeException(nameof(policy), "Budget limits cannot be negative.");

        UsageSnapshot snapshot;
        lock (_lock)
        {
            _policy = policy;
            snapshot = GetUsageSnapshotUnsafe();
        }

        UsageChanged?.Invoke(this, snapshot);
    }

    public BudgetAuthorizationResult TryAuthorizeCall(int estimatedTokens = 0)
    {
        lock (_lock)
        {
            UsageSnapshot snapshot = GetUsageSnapshotUnsafe();

            if (_policy.MaxDailyRequests > 0 && snapshot.DailyRequests >= _policy.MaxDailyRequests)
            {
                return new BudgetAuthorizationResult(false, "DAILY_REQUEST_LIMIT_REACHED", snapshot);
            }

            if (_policy.MaxDailyTokens > 0 && snapshot.DailyTokens + Math.Max(0, estimatedTokens) > _policy.MaxDailyTokens)
            {
                return new BudgetAuthorizationResult(false, "DAILY_TOKEN_LIMIT_REACHED", snapshot);
            }

            return new BudgetAuthorizationResult(true, null, snapshot);
        }
    }

    public UsageSnapshot RecordUsage(string providerId, int inputTokens, int outputTokens)
    {
        string normalizedProvider = string.IsNullOrWhiteSpace(providerId) ? "unknown" : providerId.Trim();
        int safeIn = Math.Max(0, inputTokens);
        int safeOut = Math.Max(0, outputTokens);
        string dateKey = _utcNow().ToString("yyyy-MM-dd");

        UsageSnapshot snapshot;
        lock (_lock)
        {
            using var conn = _db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ai_usage_daily (usage_date_utc, provider_id, request_count, input_tokens, output_tokens)
                VALUES ($date, $provider, 1, $inTok, $outTok)
                ON CONFLICT(usage_date_utc, provider_id) DO UPDATE SET
                    request_count = request_count + 1,
                    input_tokens = input_tokens + excluded.input_tokens,
                    output_tokens = output_tokens + excluded.output_tokens;
                """;
            cmd.Parameters.AddWithValue("$date", dateKey);
            cmd.Parameters.AddWithValue("$provider", normalizedProvider);
            cmd.Parameters.AddWithValue("$inTok", safeIn);
            cmd.Parameters.AddWithValue("$outTok", safeOut);
            cmd.ExecuteNonQuery();

            _sessionRequests++;
            _sessionTokens += safeIn + safeOut;
            snapshot = GetUsageSnapshotUnsafe();
        }

        UsageChanged?.Invoke(this, snapshot);
        return snapshot;
    }

    public UsageSnapshot GetUsageSnapshot()
    {
        lock (_lock)
        {
            return GetUsageSnapshotUnsafe();
        }
    }

    private UsageSnapshot GetUsageSnapshotUnsafe()
    {
        string dateKey = _utcNow().ToString("yyyy-MM-dd");
        int dailyRequests = 0;
        long dailyTokens = 0;

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(SUM(request_count), 0),
                   COALESCE(SUM(input_tokens + output_tokens), 0)
            FROM ai_usage_daily
            WHERE usage_date_utc = $date;
            """;
        cmd.Parameters.AddWithValue("$date", dateKey);

        using var reader = cmd.ExecuteReader();
        if (reader.Read())
        {
            dailyRequests = reader.GetInt32(0);
            dailyTokens = reader.GetInt64(1);
        }

        return new UsageSnapshot(
            _sessionRequests,
            _sessionTokens,
            dailyRequests,
            dailyTokens,
            _policy.MaxDailyRequests,
            _policy.MaxDailyTokens);
    }
}
