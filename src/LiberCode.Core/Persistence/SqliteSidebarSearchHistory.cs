using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const string SidebarSearchHistorySetting = "desktop.sidebar-search-history:v1";
    private const int SidebarSearchHistoryBytes = 16 * 1024;
    public const int SidebarSearchHistoryLimit = 10;

    /// <summary>Same-process notification following a committed mutation; bool is true for Clear.</summary>
    public static event Action<SqliteOrchestrationEngine, bool>? SidebarSearchHistoryChanged;

    public bool SharesSidebarSearchHistoryWith(SqliteOrchestrationEngine other) =>
        DatabasePathComparer.Equals(DatabasePath, other.DatabasePath);

    public static string? NormalizeSidebarSearchHistoryQuery(string? value)
    {
        if (value is null || value.Length > 200) return null;
        var normalized = value.Trim();
        if (normalized.Length == 0) return null;
        for (var index = 0; index < normalized.Length; index++)
        {
            var ch = normalized[index];
            if (char.IsControl(ch) || char.IsLowSurrogate(ch)) return null;
            if (char.IsHighSurrogate(ch) &&
                (++index == normalized.Length || !char.IsLowSurrogate(normalized[index]))) return null;
        }
        return normalized;
    }

    /// <summary>Empty is an observed empty history; null means storage could not be read.</summary>
    public IReadOnlyList<string>? ReadSidebarSearchHistory()
    {
        try
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandTimeout = 1;
            return ReadSidebarSearchHistory(command);
        }
        catch (Exception error) when (IsSidebarSearchHistoryStorageFailure(error)) { return null; }
    }

    public IReadOnlyList<string>? RememberSidebarSearchQuery(string? value)
    {
        if (NormalizeSidebarSearchHistoryQuery(value) is not { } query) return ReadSidebarSearchHistory();
        var changed = false;
        string[] updated;
        try
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            if (ReadSidebarSearchHistory(command) is not { } previous) return null;
            updated = previous.Prepend(query).Distinct(StringComparer.Ordinal).Take(SidebarSearchHistoryLimit).ToArray();
            changed = !previous.SequenceEqual(updated, StringComparer.Ordinal);
            if (changed) WriteSidebarSearchHistory(command, updated);
            transaction.Commit();
        }
        catch (Exception error) when (IsSidebarSearchHistoryStorageFailure(error)) { return null; }
        if (changed) NotifySidebarSearchHistoryChanged(isClear: false);
        return updated;
    }

    public bool TryClearSidebarSearchHistory()
    {
        try
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM app_settings WHERE key = $key;";
            command.Parameters.AddWithValue("$key", SidebarSearchHistorySetting);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        catch (Exception error) when (IsSidebarSearchHistoryStorageFailure(error)) { return false; }

        // Notify a same-process peer even if the persisted list was already
        // empty: it can still display session-only history after a write refusal.
        NotifySidebarSearchHistoryChanged(isClear: true);
        return true;
    }

    private static string[]? ReadSidebarSearchHistory(SqliteCommand command)
    {
        command.CommandText = """
            SELECT CASE WHEN length(CAST(value AS BLOB)) <= $maximum THEN value END
            FROM app_settings WHERE key = $key;
            """;
        command.Parameters.AddWithValue("$key", SidebarSearchHistorySetting);
        command.Parameters.AddWithValue("$maximum", SidebarSearchHistoryBytes);
        if (command.ExecuteScalar() is not { } result) return [];
        if (result is not string raw) return null;

        using var json = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 4 });
        if (json.RootElement.ValueKind != JsonValueKind.Array) return null;
        var values = new List<string>(SidebarSearchHistoryLimit);
        foreach (var item in json.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || NormalizeSidebarSearchHistoryQuery(item.GetString()) is not { } query ||
                values.Contains(query, StringComparer.Ordinal)) continue;
            values.Add(query);
            if (values.Count == SidebarSearchHistoryLimit) break;
        }
        return values.ToArray();
    }

    private static void WriteSidebarSearchHistory(SqliteCommand command, string[] history)
    {
        command.Parameters.Clear();
        command.CommandText = """
            INSERT INTO app_settings (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        command.Parameters.AddWithValue("$key", SidebarSearchHistorySetting);
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(history, SidebarSearchHistoryJsonContext.Default.StringArray));
        command.ExecuteNonQuery();
    }

    private void NotifySidebarSearchHistoryChanged(bool isClear)
    {
        if (SidebarSearchHistoryChanged is not { } callbacks) return;
        foreach (var callback in callbacks.GetInvocationList())
        {
            try { ((Action<SqliteOrchestrationEngine, bool>)callback)(this, isClear); }
            catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException))
            {
                // Notification failure cannot turn an already committed mutation
                // into a write refusal; do not log the private search strings.
                Trace.TraceWarning("Could not notify a sidebar search history observer.");
            }
        }
    }

    private static bool IsSidebarSearchHistoryStorageFailure(Exception error) =>
        error is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException or JsonException;
}

[JsonSerializable(typeof(string[]))]
internal sealed partial class SidebarSearchHistoryJsonContext : JsonSerializerContext;
