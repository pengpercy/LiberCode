using System.Globalization;
using LiberCode.Contracts;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

/// <summary>Activity and measured root token observations recorded by this LiberCode workspace, not account or billing usage.</summary>
public sealed record LocalUsageSummary(long StartedRuns, long TimedRuns, long ProviderMilliseconds, long MalformedEvents = 0)
{
    // Only inspected, already typed local token candidates excluded by the
    // existing scalar/model/session validation. Not SQL-filtered records or
    // external/provider usage. Zero also means no completed bounded scan on a limit.
    public int RejectedMeasuredTokenRows { get; init; }
    public LocalMeasuredTokenSummary? MeasuredTokens { get; init; }
    public LocalReferenceCostSummary? ReferenceCosts { get; init; }
}

public sealed record LocalMeasuredTokenSummary(IReadOnlyList<LocalModelTokenSummary> Models, bool LimitExceeded = false)
{
    public LocalTokenChart? Chart { get; init; }
    public IReadOnlyList<LocalModelTokenChart> ModelCharts { get; init; } = [];
}
public sealed record LocalModelTokenChart(ProviderDriverKind Driver, string ModelId, LocalTokenChart Chart);

public sealed record LocalModelTokenSummary(ProviderDriverKind Driver, string ModelId, int Records,
    decimal Input, decimal Output, decimal CacheRead, int CacheReadRecords, decimal CacheWrite, int CacheWriteRecords)
{
    // Additional strict eligibility for pricing only. The raw observed
    // counter summary remains unchanged.
    public int ReferenceEligibleRecords { get; init; }
}

public sealed partial class SqliteOrchestrationEngine
{
    public LocalUsageSummary ReadLocalUsage() =>
        ReadLocalUsageInterval(null, null, includeThrough: true);

    /// <summary>Local activity in the last completed 24-hour interval, aligned to a UTC minute.</summary>
    public LocalUsageSummary ReadLocalUsageLast24Hours(DateTimeOffset reference)
    {
        var utcTicks = reference.UtcTicks;
        var throughTicks = utcTicks - utcTicks % TimeSpan.TicksPerMinute;
        if (throughTicks < TimeSpan.TicksPerDay)
            throw new ArgumentOutOfRangeException(nameof(reference), "The reference must permit a complete 24-hour interval.");
        var through = new DateTimeOffset(throughTicks, TimeSpan.Zero);
        return ReadLocalUsageInterval(through.AddHours(-24), through, includeThrough: false);
    }

    private LocalUsageSummary ReadLocalUsageInterval(DateTimeOffset? from, DateTimeOffset? through, bool includeThrough)
    {
        // Run on a separate read connection; no UI-thread work, transcript materialization,
        // or scanning outside LiberCode. Imported/forked histories have different event types.
        var connectionString = new SqliteConnectionStringBuilder(_connectionString)
        {
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            DefaultTimeout = 2
        };
        using var conn = new SqliteConnection(connectionString.ToString());
        conn.Open();
        using var snapshot = conn.BeginTransaction(deferred: true);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = snapshot;
        cmd.CommandText = """
            WITH local_events AS (
                SELECT CASE WHEN json_valid(payload_json) THEN payload_json END AS body
                FROM events
                WHERE event_type = 'turn.completed' AND occurred_at >= $from AND occurred_at <= $through
                  AND ($includeThrough OR occurred_at < $through)
            ), local_runs AS (
                SELECT body,
                    json_type(body, '$.execution.started') = 'true' AS started,
                    CASE WHEN json_type(body, '$.workLog.durationMilliseconds') = 'integer'
                           AND typeof(json_extract(body, '$.workLog.durationMilliseconds')) = 'integer'
                         THEN json_extract(body, '$.workLog.durationMilliseconds') END AS duration
                FROM local_events
            )
            SELECT COUNT(CASE WHEN started THEN 1 END),
                COUNT(CASE WHEN started AND duration >= 0 THEN 1 END),
                COALESCE(SUM(CASE WHEN started AND duration >= 0 THEN duration ELSE 0 END), 0),
                COUNT(CASE WHEN body IS NULL THEN 1 END)
            FROM local_runs;
            """;
        var end = through ?? DateTimeOffset.UtcNow;
        var start = from ?? end.AddDays(-7);
        cmd.Parameters.AddWithValue("$from", start.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$through", end.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$includeThrough", includeThrough ? 1 : 0);
        LocalUsageSummary activity;
        using (var reader = cmd.ExecuteReader())
        {
            reader.Read();
            activity = new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3));
        }
        // Read measured counts from the very same read snapshot and time range.
        var tokens = ReadLocalMeasuredTokens(conn, snapshot, start, end, includeThrough, out var rejected, out var periods);
        var reference = ReadLocalReferenceCosts(conn, snapshot, tokens, periods);
        snapshot.Commit();
        return activity with { MeasuredTokens = tokens, ReferenceCosts = reference, RejectedMeasuredTokenRows = rejected };
    }
}
