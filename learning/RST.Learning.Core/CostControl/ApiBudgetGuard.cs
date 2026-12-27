using System;
using System.Collections.Generic;
using RSTGameTranslation.Learning.Core.Storage;

namespace RSTGameTranslation.Learning.Core.CostControl;

public sealed record ProviderRateLimitPolicy(
    int MinIntervalMs = 1500,
    int MaxRequestsPerMinute = 20);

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
    UsageSnapshot CurrentUsage,
    int RetryAfterSeconds = 0);

/// <summary>
/// Tracks session and daily AI request/token usage in SQLite, enforces configurable
/// daily caps, enforces per-provider rate limits, and honors HTTP 429 Retry-After backoffs.
/// </summary>
public sealed class ApiBudgetGuard
{
    private readonly LearningDbContext _db;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _lock = new();

    private readonly Dictionary<string, ProviderRateLimitPolicy> _providerRateLimits = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Queue<DateTimeOffset>> _providerRecentCalls = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _providerRetryAfterUntil = new(StringComparer.OrdinalIgnoreCase);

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

    public void SetProviderRateLimit(string providerId, ProviderRateLimitPolicy rateLimit)
    {
        if (string.IsNullOrWhiteSpace(providerId))
            return;

        lock (_lock)
        {
            _providerRateLimits[providerId.Trim()] = rateLimit;
        }
    }

    /// <summary>
    /// Records an HTTP 429 Retry-After cooldown for a specific provider so subsequent
    /// requests are blocked locally until the cooldown expires.
    /// </summary>
    public void RecordRateLimitBackoff(string providerId, TimeSpan retryAfter)
    {
        if (string.IsNullOrWhiteSpace(providerId))
            return;

        TimeSpan clamped = retryAfter <= TimeSpan.Zero
            ? TimeSpan.FromSeconds(15)
            : (retryAfter > TimeSpan.FromMinutes(10) ? TimeSpan.FromMinutes(10) : retryAfter);

        lock (_lock)
        {
            DateTimeOffset until = _utcNow() + clamped;
            string key = providerId.Trim();
            if (!_providerRetryAfterUntil.TryGetValue(key, out DateTimeOffset existing) || until > existing)
            {
                _providerRetryAfterUntil[key] = until;
            }
        }
    }

    public BudgetAuthorizationResult TryAuthorizeCall(int estimatedTokens = 0, string? providerId = null)
    {
        lock (_lock)
        {
            DateTimeOffset now = _utcNow();
            UsageSnapshot snapshot = GetUsageSnapshotUnsafe();

            // 1. Honor active HTTP 429 Retry-After window for this provider
            if (!string.IsNullOrWhiteSpace(providerId))
            {
                string key = providerId.Trim();
                if (_providerRetryAfterUntil.TryGetValue(key, out DateTimeOffset until))
                {
                    if (now < until)
                    {
                        int waitSec = Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds));
                        return new BudgetAuthorizationResult(false, "PROVIDER_RETRY_AFTER_ACTIVE", snapshot, waitSec);
                    }
                    _providerRetryAfterUntil.Remove(key);
                }

                // 2. Enforce configurable per-provider rate limit (min interval & RPM)
                if (_providerRateLimits.TryGetValue(key, out ProviderRateLimitPolicy? rl))
                {
                    if (!_providerRecentCalls.TryGetValue(key, out Queue<DateTimeOffset>? calls))
                    {
                        calls = new Queue<DateTimeOffset>();
                        _providerRecentCalls[key] = calls;
                    }

                    DateTimeOffset windowStart = now.AddMinutes(-1);
                    while (calls.Count > 0 && calls.Peek() < windowStart)
                    {
                        calls.Dequeue();
                    }

                    if (rl.MinIntervalMs > 0 && calls.Count > 0)
                    {
                        DateTimeOffset last = default;
                        foreach (var ts in calls) last = ts;
                        double elapsedMs = (now - last).TotalMilliseconds;
                        if (elapsedMs < rl.MinIntervalMs)
                        {
                            int waitSec = Math.Max(1, (int)Math.Ceiling((rl.MinIntervalMs - elapsedMs) / 1000.0));
                            return new BudgetAuthorizationResult(false, "PROVIDER_RATE_LIMITED", snapshot, waitSec);
                        }
                    }

                    if (rl.MaxRequestsPerMinute > 0 && calls.Count >= rl.MaxRequestsPerMinute)
                    {
                        int waitSec = Math.Max(1, (int)Math.Ceiling((calls.Peek().AddMinutes(1) - now).TotalSeconds));
                        return new BudgetAuthorizationResult(false, "PROVIDER_RPM_LIMIT_REACHED", snapshot, waitSec);
                    }
                }
            }

            // 3. Enforce daily request & token caps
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
        DateTimeOffset now = _utcNow();
        string dateKey = now.ToString("yyyy-MM-dd");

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

            if (!_providerRecentCalls.TryGetValue(normalizedProvider, out Queue<DateTimeOffset>? calls))
            {
                calls = new Queue<DateTimeOffset>();
                _providerRecentCalls[normalizedProvider] = calls;
            }
            calls.Enqueue(now);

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
