using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    internal IReadOnlyList<ThreadDelivery> ReadActiveThreadDeliveries()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT payload_json FROM thread_deliveries
                WHERE json_extract(payload_json, '$.status') IN ($queued, $starting, $running, $waiting)
                ORDER BY rowid;
                """;
            cmd.Parameters.AddWithValue("$queued", (int)ThreadStatus.Queued);
            cmd.Parameters.AddWithValue("$starting", (int)ThreadStatus.Starting);
            cmd.Parameters.AddWithValue("$running", (int)ThreadStatus.Running);
            cmd.Parameters.AddWithValue("$waiting", (int)ThreadStatus.Waiting);
            using var reader = cmd.ExecuteReader();
            var rows = new List<ThreadDelivery>();
            while (reader.Read())
                if (JsonSerializer.Deserialize(reader.GetString(0), ThreadDeliveryJson.Default.ThreadDelivery) is { } row)
                    rows.Add(row);
            return rows;
        }
    }

    internal ThreadDelivery? ReadThreadDelivery(string runId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            return ReadThreadDelivery(conn, null, runId);
        }
    }

    internal ThreadDelivery? ReadLatestThreadDelivery(string threadId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT payload_json FROM thread_deliveries
                WHERE json_extract(payload_json, '$.threadId') = $id
                ORDER BY rowid DESC LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$id", threadId);
            return cmd.ExecuteScalar() is string payload
                ? JsonSerializer.Deserialize(payload, ThreadDeliveryJson.Default.ThreadDelivery)
                : null;
        }
    }

    internal ThreadDelivery? MutateThreadDelivery(string runId, Func<ThreadDelivery?, ThreadDelivery?> change)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            // Acquire the write reservation before reading the row. A second
            // launcher must see the first launcher's claim, not a stale snapshot.
            using var tx = conn.BeginTransaction(deferred: false);
            var current = ReadThreadDelivery(conn, tx, runId);
            var updated = change(current);
            if (updated is not null && updated != current)
                WriteThreadDelivery(conn, tx, updated);
            tx.Commit();
            return updated;
        }
    }

    private static ThreadDelivery? ReadThreadDelivery(SqliteConnection conn, SqliteTransaction? tx, string runId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT payload_json FROM thread_deliveries WHERE run_id = $id;";
        cmd.Parameters.AddWithValue("$id", runId);
        return cmd.ExecuteScalar() is string payload
            ? JsonSerializer.Deserialize(payload, ThreadDeliveryJson.Default.ThreadDelivery)
            : null;
    }

    private static void WriteThreadDelivery(SqliteConnection conn, SqliteTransaction tx, ThreadDelivery delivery)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO thread_deliveries(run_id, payload_json) VALUES ($id, $json)
            ON CONFLICT(run_id) DO UPDATE SET payload_json = excluded.payload_json;
            """;
        cmd.Parameters.AddWithValue("$id", delivery.RunId);
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(delivery, ThreadDeliveryJson.Default.ThreadDelivery));
        cmd.ExecuteNonQuery();
    }

    private static void SettleDeliveryWithTurn(SqliteConnection conn, SqliteTransaction tx, string threadId, TurnExecutionInfo? execution)
    {
        if (execution is not { DeliveryRunId: { } runId } || !ThreadMailbox.IsTerminal(execution.Status))
            return;
        if (ReadThreadDelivery(conn, tx, runId) is { } receipt && receipt.ThreadId == threadId &&
            (receipt.IsActive || receipt.Status == ThreadStatus.Interrupted))
            WriteThreadDelivery(conn, tx, receipt with { Status = execution.Status });
    }
}
