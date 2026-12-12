using System.Text.Json;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    // A label, pin or archive edit can affect several checkouts. Protect the
    // entire set under the same writer transaction, not a cached UI read.
    // False means an existing document could not be read; storage errors propagate.
    public bool TryWriteProjectConfigurations(IEnumerable<(string Id, ProjectConfiguration Configuration)> changes)
    {
        var rows = changes.Select(change => (Key: ProjectConfiguration.SettingKey(change.Id),
            Value: change.Configuration.Serialize())).ToArray();
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
        var key = command.Parameters.Add("$key", SqliteType.Text);
        foreach (var row in rows)
        {
            key.Value = row.Key;
            var current = command.ExecuteScalar();
            if (current is null) continue; // First save, not a present but empty document.
            if (current is not string json) return false;
            try
            {
                // Use the regular project reader's schema, without its display fallback.
                if (JsonSerializer.Deserialize(json, ProjectConfigurationJson.Default.ProjectConfiguration) is null)
                    return false;
            }
            catch (JsonException) { return false; }
        }

        command.CommandText = """
            INSERT INTO app_settings (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        var value = command.Parameters.Add("$value", SqliteType.Text);
        foreach (var row in rows)
        {
            key.Value = row.Key;
            value.Value = row.Value;
            command.ExecuteNonQuery();
        }
        transaction.Commit();
        return true;
    }
}
