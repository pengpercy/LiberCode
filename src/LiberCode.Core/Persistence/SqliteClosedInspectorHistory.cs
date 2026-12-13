using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const string ClosedPanelSetting = "desktop.closed-inspector-tab";

    public ClosedInspectorHistory ReadClosedInspectorHistory() =>
        ClosedInspectorHistory.Read(ReadSetting(ClosedPanelSetting));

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
