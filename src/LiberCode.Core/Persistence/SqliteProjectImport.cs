using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public int ImportProjectHistory(string projectId, string location, ProjectConfiguration configuration,
        IReadOnlyList<ThreadRecord> threads) =>
        ImportProjectHistoryChanges(projectId, location, configuration, threads, new HashSet<string>()).Inserted;

    public (int Inserted, IReadOnlyList<ThreadRecord> Accepted) ImportProjectHistoryChanges(string projectId, string location,
        ProjectConfiguration configuration, IReadOnlyList<ThreadRecord> threads, IReadOnlySet<string> appendExisting)
    {
        lock (_sync)
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var settings = connection.CreateCommand();
            settings.Transaction = transaction;
            settings.CommandText = "INSERT OR IGNORE INTO app_settings (key, value) VALUES ($key, $value);";
            var key = settings.Parameters.Add("$key", Microsoft.Data.Sqlite.SqliteType.Text);
            var value = settings.Parameters.Add("$value", Microsoft.Data.Sqlite.SqliteType.Text);
            foreach (var entry in new[]
            {
                (Key: $"project.location:{projectId}", Value: location),
                (Key: ProjectConfiguration.SettingKey(projectId), Value: configuration.Serialize())
            })
            {
                key.Value = entry.Key;
                value.Value = entry.Value;
                settings.ExecuteNonQuery();
            }

            using var exists = connection.CreateCommand();
            exists.Transaction = transaction;
            exists.CommandText = "SELECT 1 FROM threads WHERE thread_id = $id;";
            var existingId = exists.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Text);
            var accepted = new List<ThreadRecord>();
            var inserted = 0;
            foreach (var thread in threads)
            {
                if (thread.ProjectId != projectId) throw new InvalidOperationException("The imported thread belongs to a different project.");
                ThreadRecord next;
                string eventType;
                if (appendExisting.Contains(thread.ThreadId))
                {
                    // A row deleted during the source read is not resurrected by an update.
                    ThreadRecord? current;
                    try { current = LoadThreadInternal(connection, transaction, thread.ThreadId); }
                    catch (JsonException)
                    {
                        // Preserve the unreadable row so it can be retried; a
                        // different conversation's accepted history can still commit.
                        System.Diagnostics.Trace.TraceWarning("Skipped an unreadable imported conversation while refreshing its history.");
                        continue;
                    }
                    if (current is null ||
                        ExtendImportedThread(current, thread) is not { } updated ||
                        HasLocalImportActivity(connection, transaction, thread.ThreadId))
                        continue;
                    next = updated;
                    eventType = "thread.import_extended";
                }
                else
                {
                    existingId.Value = thread.ThreadId;
                    if (exists.ExecuteScalar() is not null) continue;
                    next = thread;
                    eventType = "thread.imported";
                    inserted++;
                }

                var json = JsonSerializer.Serialize(next, LiberCodeJsonContext.Default.ThreadRecord);
                UpsertThreadInternal(connection, transaction, next, json, importingHistory: true);
                AppendEventInternal(connection, transaction, next.ThreadId, eventType, json);
                RebuildFtsInternal(connection, transaction, next);
                accepted.Add(next);
            }
            transaction.Commit();
            return (inserted, accepted);
        }
    }

    private static ThreadRecord? ExtendImportedThread(ThreadRecord current, ThreadRecord candidate)
    {
        if (current.ProjectId != candidate.ProjectId || current.Status != ThreadStatus.Completed ||
            current.ForkedFrom is not null || current.ImportedConversation is not { } before ||
            candidate.ImportedConversation is not { } after || before != (after with { LastImportedTurn = before.LastImportedTurn }) ||
            current.Turns is not { Count: > 0 } || current.Turns[^1]?.TurnId != before.LastImportedTurn ||
            candidate.Turns.Count <= current.Turns.Count || candidate.Turns[^1].TurnId != after.LastImportedTurn)
            return null;

        var unique = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < candidate.Turns.Count; i++)
        {
            var turn = candidate.Turns[i];
            if (!unique.Add(turn.TurnId) || turn.Execution is not { Started: false } execution ||
                execution != new TurnExecutionInfo(execution.Selection, null, null, Started: false) ||
                execution.Selection.InstanceId != before.InstanceId ||
                turn.Activities.Count != 0 || turn.ReferencedFiles.Count != 0 ||
                turn.Attachments is not null || turn.WorkLog is not null || turn.Notices is not null || turn.ReplyTo is not null)
                return null;
            // Collection-valued record fields do not provide deep equality; compare the full persisted turn.
            if (i < current.Turns.Count &&
                JsonSerializer.Serialize(current.Turns[i], LiberCodeJsonContext.Default.ChatTurnRecord) !=
                JsonSerializer.Serialize(turn, LiberCodeJsonContext.Default.ChatTurnRecord))
                return null;
        }

        return current with
        {
            Turns = [.. current.Turns, .. candidate.Turns.Skip(current.Turns.Count)],
            ImportedConversation = before with { LastImportedTurn = after.LastImportedTurn },
            LastActivityAt = candidate.LastActivityAt is { } time &&
                (current.LastActivityAt is null || time > current.LastActivityAt.Value) ? time : current.LastActivityAt,
        };
    }

    private static bool HasLocalImportActivity(Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction, string threadId)
    {
        using var check = connection.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = """
            SELECT 1 WHERE EXISTS (SELECT 1 FROM events WHERE thread_id = $id AND event_type = 'turn.completed')
                OR EXISTS (SELECT 1 FROM composer_queue WHERE thread_id = $id)
                OR EXISTS (SELECT 1 FROM thread_deliveries WHERE json_extract(payload_json, '$.threadId') = $id)
                OR EXISTS (SELECT 1 FROM thread_ui_state WHERE thread_id = $id AND is_archived <> 0);
            """;
        check.Parameters.AddWithValue("$id", threadId);
        return check.ExecuteScalar() is not null;
    }
}
