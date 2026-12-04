using System.Globalization;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

/// <summary>Activity recorded by this LiberCode workspace, not token or account usage.</summary>
public sealed record LocalUsageSummary(long StartedRuns, long TimedRuns, long ProviderMilliseconds);

public sealed partial class SqliteOrchestrationEngine
{
    public LocalUsageSummary ReadLocalUsage()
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
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            WITH local_runs AS (
                SELECT CASE
                    WHEN json_type(payload_json, '$.workLog.durationMilliseconds') = 'integer'
                    THEN json_extract(payload_json, '$.workLog.durationMilliseconds')
                END AS duration
                FROM events
                WHERE event_type = 'turn.completed' AND occurred_at >= $from AND occurred_at <= $through
                    AND json_extract(payload_json, '$.execution.started') = 1
            )
            SELECT COUNT(*), COUNT(CASE WHEN duration >= 0 THEN 1 END),
                COALESCE(SUM(CASE WHEN duration >= 0 THEN duration ELSE 0 END), 0)
            FROM local_runs;
            """;
        var now = DateTimeOffset.UtcNow;
        cmd.Parameters.AddWithValue("$from", now.AddDays(-7).ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$through", now.ToString("O", CultureInfo.InvariantCulture));
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }
}
