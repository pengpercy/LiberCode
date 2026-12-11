using System.Text.Json;
using LiberCode.Contracts;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const string VisibleSearchIndexReceipt = "search.visible-transcript-index-v3";

    private static void RefreshVisibleSearchIndex(SqliteCommand schema, SqliteConnection connection, SqliteTransaction tx)
    {
        schema.CommandText = "SELECT 1 FROM app_settings WHERE key = $key;";
        var parameter = schema.Parameters.AddWithValue("$key", VisibleSearchIndexReceipt);
        try
        {
            if (schema.ExecuteScalar() is not null) return;
            parameter.Value = "search.visible-transcript-index-v2";
            var hasPreviousProjection = schema.ExecuteScalar() is not null;
            parameter.Value = VisibleSearchIndexReceipt;
            long after = long.MinValue;
            while (true)
            {
                var threads = new List<ThreadRecord>(64);
                var scanned = 0;
                using (var scan = connection.CreateCommand())
                {
                    scan.Transaction = tx;
                    // Only reparse rows with an execution object that could
                    // have supplied hidden text to the previous index.
                    scan.CommandText = FormattableString.Invariant($$"""
                        SELECT t.rowid, t.payload_json
                        FROM threads t
                        WHERE t.rowid > $after
                        AND ($knownPrevious = 0 OR CASE WHEN json_valid(t.payload_json)
                          THEN json_type(t.payload_json, '$.importedConversation.lastImportedTurn') = 'text'
                          ELSE 0 END)
                        AND EXISTS (
                          SELECT 1 FROM json_each(
                            CASE WHEN json_valid(t.payload_json) THEN t.payload_json ELSE '{}' END, '$.turns'
                          ) AS turn
                          WHERE CASE WHEN turn.type = 'object' THEN
                            json_extract(turn.value, '$.execution.started') = 0 OR ($knownPrevious = 0 AND (
                            json_extract(turn.value, '$.execution.isAgentWake') = 1 OR
                            instr(coalesce(json_extract(turn.value, '$.workLog.finalMarkdown'),
                                json_extract(turn.value, '$.assistantMarkdown'), ''), '](') > 0 OR
                            (json_type(turn.value, '$.workLog.finalMarkdown') = 'text' AND
                             json_extract(turn.value, '$.workLog.finalMarkdown') IS NOT
                             json_extract(turn.value, '$.assistantMarkdown')) OR
                            json_extract(turn.value, '$.execution.status') IN (
                              {{(int)ThreadStatus.Preparing}}, {{(int)ThreadStatus.Queued}}, {{(int)ThreadStatus.Starting}},
                              {{(int)ThreadStatus.Running}}, {{(int)ThreadStatus.Waiting}})))
                            ELSE 0 END
                        ) ORDER BY t.rowid LIMIT 64;
                        """);
                    scan.Parameters.AddWithValue("$after", after);
                    scan.Parameters.AddWithValue("$knownPrevious", hasPreviousProjection ? 1 : 0);
                    using var reader = scan.ExecuteReader();
                    while (reader.Read())
                    {
                        after = reader.GetInt64(0);
                        scanned++;
                        try
                        {
                            if (JsonSerializer.Deserialize(reader.GetString(1), LiberCodeJsonContext.Default.ThreadRecord) is
                                { Turns: not null } record)
                                threads.Add(record);
                        }
                        catch (JsonException) { /* A damaged receipt must not block index repair for other threads. */ }
                    }
                }
                foreach (var record in threads)
                    RebuildFtsInternal(connection, tx, record);
                if (scanned < 64) break;
            }

            schema.CommandText = "INSERT INTO app_settings (key, value) VALUES ($key, '1');";
            schema.ExecuteNonQuery();
        }
        finally { schema.Parameters.Remove(parameter); }
    }
}
