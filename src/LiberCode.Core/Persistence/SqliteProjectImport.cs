using System.Globalization;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public int ImportProjectHistory(string projectId, string location, ProjectConfiguration configuration,
        IReadOnlyList<ThreadRecord> threads)
    {
        lock (_sync)
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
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

            using var existing = connection.CreateCommand();
            existing.Transaction = transaction;
            existing.CommandText = "SELECT 1 FROM threads WHERE thread_id = $id;";
            var id = existing.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Text);
            var inserted = 0;
            foreach (var thread in threads)
            {
                if (thread.ProjectId != projectId) throw new InvalidOperationException("The imported thread belongs to a different project.");
                id.Value = thread.ThreadId;
                if (existing.ExecuteScalar() is not null) continue;
                var json = JsonSerializer.Serialize(thread, LiberCodeJsonContext.Default.ThreadRecord);
                // The import is not new conversation activity. Preserve the
                // historical instant for the SQL order, including offset ties.
                UpsertThreadInternal(connection, transaction, thread, json, sourceActivityAt: thread.LastActivityAt);
                AppendEventInternal(connection, transaction, thread.ThreadId, "thread.imported", json);
                RebuildFtsInternal(connection, transaction, thread);
                inserted++;
            }
            transaction.Commit();
            return inserted;
        }
    }
}
