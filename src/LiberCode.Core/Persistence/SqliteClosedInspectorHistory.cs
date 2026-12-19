using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const string ClosedPanelSetting = "desktop.closed-inspector-tab";

    public ClosedInspectorHistory ReadClosedInspectorHistory() =>
        ClosedInspectorHistory.Read(ReadSetting(ClosedPanelSetting));

    public ClosedInspectorHistory? RecordInspectorPanelBatchClose(string owner, IReadOnlyList<string> panels)
    {
        if (string.IsNullOrWhiteSpace(owner) || owner.Length > 256 || owner.Any(char.IsControl) ||
            panels.Count is < 1 or > 2 ||
            panels.Distinct(StringComparer.Ordinal).Count() != panels.Count ||
            panels.Any(panel => panel is not ("Files" or "Diff"))) return null;
        ClosedInspectorHistory? saved = null;
        return TryTransformSetting(ClosedPanelSetting, current =>
        {
            var history = ClosedInspectorHistory.Read(current);
            if (current is not null && !string.Equals(current, history.Serialize(), StringComparison.Ordinal))
                return null; // Do not replace an unrecognized history document.
            // Rightmost of the closed panes becomes the newest history
            // entry, without interleaving with another window's close.
            foreach (var panel in panels) history = history.Close(owner, panel);
            saved = history;
            return history.Serialize();
        }, timeoutSeconds: 2) ? saved : null;
    }

    // Read and mutate in one write transaction so another window's unrelated
    // close is not overwritten by this window's cached launcher state.
    public ClosedInspectorHistory UpdateClosedInspectorHistory(string owner, string panel,
        IReadOnlyCollection<string>? openBeforeReopen = null)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
        command.Parameters.AddWithValue("$key", ClosedPanelSetting);
        var history = ClosedInspectorHistory.Read(command.ExecuteScalar() as string);
        if (openBeforeReopen is null) history = history.Close(owner, panel);
        else if (history.Next(owner, openBeforeReopen) == panel)
            history = history.Consume(owner, openBeforeReopen.Append(panel).ToArray());
        else return history; // A different window has already replaced this choice.
        command.CommandText = """
            INSERT INTO app_settings(key, value) VALUES($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        command.Parameters.AddWithValue("$value", history.Serialize());
        command.ExecuteNonQuery();
        transaction.Commit();
        return history;
    }
}
