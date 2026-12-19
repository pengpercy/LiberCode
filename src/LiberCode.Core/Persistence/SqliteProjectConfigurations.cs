using System.Text.Json;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    // A label, pin or archive edit can affect several checkouts. Protect the
    // entire set under the same writer transaction, not a cached UI read.
    // False means a document was unreadable/stale or a write was ignored; storage errors propagate.
    public bool TryWriteProjectConfigurations(IEnumerable<(string Id, ProjectConfiguration Configuration)> changes,
        (string Id, ProjectConfiguration Configuration)? newActionBaseline = null,
        ProjectConfiguration? inheritedActionsBaseline = null,
        IEnumerable<(string Id, ProjectConfiguration Configuration)>? providerGroupBaselines = null,
        IEnumerable<(string Id, string Location)>? providerGroupLocations = null)
    {
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        if (newActionBaseline is { } before)
            expected.Add(ProjectConfiguration.SettingKey(before.Id), before.Configuration.Serialize());
        if (inheritedActionsBaseline is not null)
            expected.Add(ProjectConfiguration.GlobalActionsKey, inheritedActionsBaseline.Serialize());
        var rows = changes.Select(change => (Key: ProjectConfiguration.SettingKey(change.Id),
            Value: change.Configuration.Serialize())).ToArray();
        if ((providerGroupBaselines is null) != (providerGroupLocations is null)) return false;
        Dictionary<string, string>? locations = null;
        if (providerGroupBaselines is not null && providerGroupLocations is not null)
        {
            locations = new(StringComparer.Ordinal);
            var groupKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (id, configuration) in providerGroupBaselines)
            {
                var key = ProjectConfiguration.SettingKey(id);
                if (!groupKeys.Add(key)) return false;
                var value = configuration.Serialize();
                if (!expected.TryAdd(key, value) && expected[key] != value) return false;
            }
            foreach (var (id, location) in providerGroupLocations)
                if (!groupKeys.Contains(ProjectConfiguration.SettingKey(id)) || string.IsNullOrEmpty(location) ||
                    !locations.TryAdd($"project.location:{id}", location)) return false;
            if (locations.Count != groupKeys.Count) return false;

            // Never silently fall back to a blind write for an affected checkout.
            var writeKeys = new HashSet<string>(StringComparer.Ordinal);
            if (rows.Any(row => !groupKeys.Contains(row.Key) || !writeKeys.Add(row.Key))) return false;
        }
        return TryWriteProjectConfigurationRows(rows, expected, locations);
    }

    public bool TryWriteNewGlobalProjectAction(ProjectConfiguration expected, ProjectConfiguration updated) =>
        TryWriteProjectConfigurationRows([(ProjectConfiguration.GlobalActionsKey, updated.Serialize())],
            new Dictionary<string, string>(StringComparer.Ordinal)
            { [ProjectConfiguration.GlobalActionsKey] = expected.Serialize() });

    private bool TryWriteProjectConfigurationRows(IReadOnlyList<(string Key, string Value)> rows,
        IReadOnlyDictionary<string, string> expected,
        IReadOnlyDictionary<string, string>? locations = null)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
        var key = command.Parameters.Add("$key", SqliteType.Text);
        if (locations is not null)
            foreach (var (locationKey, expectedLocation) in locations)
            {
                key.Value = locationKey;
                if (command.ExecuteScalar() is not string actualLocation ||
                    !string.Equals(actualLocation, expectedLocation, StringComparison.Ordinal)) return false;
            }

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
            if (command.ExecuteNonQuery() != 1) return false;
        }
        transaction.Commit();
        return true;
    }
}
