using System.Globalization;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public SidebarSnoozeTarget? SnoozeSidebarPreset(SidebarSnoozeTarget target, DateTimeOffset until, string expectedPreference)
    {
        if (until <= DateTimeOffset.UtcNow || target.State?.SnoozedUntil is not null) return null;
        lock (_sync)
        {
            using var conn = OpenConnection();
            conn.DefaultTimeout = 1;
            using var tx = conn.BeginTransaction(deferred: false);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
            cmd.Parameters.AddWithValue("$key", SidebarSnoozePresets.SettingKey);
            if (cmd.ExecuteScalar() is not string settings || settings != expectedPreference ||
                !OwnsSnoozeTarget(cmd, target, null, out _)) return null;

            cmd.CommandText = target.State is null
                ? """
                  INSERT INTO thread_ui_state(thread_id, is_pinned, is_settled, is_archived, snoozed_until, auto_settle)
                  VALUES($id, 0, 0, 0, $wake, 1);
                  """
                : "UPDATE thread_ui_state SET snoozed_until = $wake WHERE thread_id = $id AND snoozed_until IS NULL;";
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$id", target.ThreadId);
            cmd.Parameters.AddWithValue("$wake", until.ToString("O", CultureInfo.InvariantCulture));
            if (cmd.ExecuteNonQuery() != 1 || until <= DateTimeOffset.UtcNow) return null;
            tx.Commit();
            var state = target.State ?? new ThreadUiState(false, false, false, null, true, null, null, null);
            return target with { State = state with { SnoozedUntil = until } };
        }
    }

    // Only this local preference is involved. Detect a peer save atomically without
    // retaining a database connection while the dialog is open.
    public bool TryWriteSidebarSnoozePresets(string? expected, string value)
    {
        if (value != SidebarSnoozePresets.Defaults && SidebarSnoozePresets.Read(value) is null)
            return false;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = expected is null
            ? "INSERT INTO app_settings (key, value) VALUES ($key, $value) ON CONFLICT(key) DO NOTHING;"
            : "UPDATE app_settings SET value = $value WHERE key = $key AND value = $expected;";
        cmd.Parameters.AddWithValue("$key", SidebarSnoozePresets.SettingKey);
        cmd.Parameters.AddWithValue("$value", value);
        if (expected is not null) cmd.Parameters.AddWithValue("$expected", expected);
        return cmd.ExecuteNonQuery() == 1;
    }
}
