using System.Text.Json;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    // A label, pin or archive edit can affect several checkouts. Protect the
    // entire set under the same writer transaction, not a cached UI read.
    // False means an existing document could not be read; storage errors propagate.
    public bool TryWriteProjectConfigurations(IEnumerable<(string Id, ProjectConfiguration Configuration)> changes,
        (string Id, ProjectConfiguration Configuration)? newActionBaseline = null,
        ProjectConfiguration? inheritedActionsBaseline = null)
    {
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        if (newActionBaseline is { } before)
            expected.Add(ProjectConfiguration.SettingKey(before.Id), before.Configuration.Serialize());
        if (inheritedActionsBaseline is not null)
            expected.Add(ProjectConfiguration.GlobalActionsKey, inheritedActionsBaseline.Serialize());
        return TryWriteProjectConfigurationRows(changes.Select(change => (ProjectConfiguration.SettingKey(change.Id),
            change.Configuration.Serialize())).ToArray(), expected);
    }

    public bool TryWriteNewGlobalProjectAction(ProjectConfiguration expected, ProjectConfiguration updated) =>
        TryWriteProjectConfigurationRows([(ProjectConfiguration.GlobalActionsKey, updated.Serialize())],
            new Dictionary<string, string>(StringComparer.Ordinal)
            { [ProjectConfiguration.GlobalActionsKey] = expected.Serialize() });

    private bool TryWriteProjectConfigurationRows(IReadOnlyList<(string Key, string Value)> rows,
        IReadOnlyDictionary<string, string> expected)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
        var key = command.Parameters.Add("$key", SqliteType.Text);
        foreach (var readKey in rows.Select(row => row.Key).Concat(expected.Keys).Distinct(StringComparer.Ordinal))
        {
            key.Value = readKey;
            var current = command.ExecuteScalar();
            var expectedForKey = expected.GetValueOrDefault(readKey);
            if (current is null)
            {
                if (expectedForKey is not null && expectedForKey != new ProjectConfiguration().Serialize()) return false;
                continue; // First save, not a present but empty document.
            }
            if (current is not string json) return false;
            try
            {
                // Use the regular project reader's schema, without its display fallback.
                if (JsonSerializer.Deserialize(json, ProjectConfigurationJson.Default.ProjectConfiguration) is not { } configuration ||
                    expectedForKey is not null && configuration.Serialize() != expectedForKey) return false;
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
