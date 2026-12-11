using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const string InheritedForkReceipt = "storage.inherited-fork-turns-v1";

    private static void RestoreInheritedForkTurns(SqliteCommand startup, SqliteConnection connection, SqliteTransaction tx)
    {
        startup.CommandText = "SELECT 1 FROM app_settings WHERE key = $key;";
        var key = startup.Parameters.AddWithValue("$key", InheritedForkReceipt);
        try
        {
            if (startup.ExecuteScalar() is not null) return;
            long after = long.MinValue;
            while (true)
            {
                var changed = new List<(long Row, string Payload)>();
                var count = 0;
                using (var scan = connection.CreateCommand())
                {
                    scan.Transaction = tx;
                    scan.CommandText = """
                        SELECT t.rowid, t.thread_id, t.payload_json, e.payload_json
                        FROM threads AS t JOIN events AS e ON e.sequence = (
                            SELECT f.sequence FROM events AS f
                            WHERE f.thread_id = t.thread_id AND f.event_type = 'thread.forked'
                            ORDER BY f.sequence LIMIT 1
                        )
                        WHERE t.rowid > $after ORDER BY t.rowid LIMIT 32;
                        """;
                    scan.Parameters.AddWithValue("$after", after);
                    using var rows = scan.ExecuteReader();
                    while (rows.Read())
                    {
                        after = rows.GetInt64(0);
                        count++;
                        if (MarkInheritedFromCreation(rows.GetString(1), rows.GetString(2), rows.GetString(3)) is { } json)
                            changed.Add((after, json));
                    }
                }

                using var save = connection.CreateCommand();
                save.Transaction = tx;
                save.CommandText = "UPDATE threads SET payload_json = $json WHERE rowid = $row;";
                var payload = save.Parameters.Add("$json", SqliteType.Text);
                var rowId = save.Parameters.Add("$row", SqliteType.Integer);
                foreach (var (row, json) in changed)
                {
                    rowId.Value = row;
                    payload.Value = json;
                    save.ExecuteNonQuery();
                }
                if (count < 32) break;
            }

            startup.CommandText = "INSERT INTO app_settings(key, value) VALUES($key, '1');";
            startup.ExecuteNonQuery();
        }
        finally { startup.Parameters.Remove(key); }
    }

    private static string? MarkInheritedFromCreation(string id, string payload, string receipt)
    {
        try
        {
            if (JsonNode.Parse(payload) is not JsonObject current || JsonNode.Parse(receipt) is not JsonObject created ||
                ReadText(current, "threadId") != id || ReadText(created, "threadId") != id ||
                current["forkedFrom"] is not JsonObject origin ||
                !JsonNode.DeepEquals(origin, created["forkedFrom"]) ||
                current["turns"] is not JsonArray turns || created["turns"] is not JsonArray copied)
                return null;

            var inherited = copied.OfType<JsonObject>().Select(item => ReadText(item, "turnId"))
                .OfType<string>().ToHashSet(StringComparer.Ordinal);
            var changed = false;
            foreach (var turn in turns.OfType<JsonObject>())
            {
                if (ReadText(turn, "turnId") is not { } turnId || !inherited.Contains(turnId) ||
                    turn["isInherited"] is JsonValue flag && flag.TryGetValue<bool>(out var marked) && marked)
                    continue;
                turn["isInherited"] = true;
                changed = true;
            }
            return changed ? current.ToJsonString() : null;
        }
        catch (Exception error) when (error is JsonException or ArgumentException) { return null; }
    }

    private static string? ReadText(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
