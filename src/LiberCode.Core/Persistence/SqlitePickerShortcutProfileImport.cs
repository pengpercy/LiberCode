using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const string PickerBindingPrefix = "keybindings:";

    public async Task<PickerShortcutImportPreview> PreviewPickerShortcutImportAsync(Stream input, bool isMac,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var buffer = new byte[PickerShortcutProfileImport.MaxBytes + 1];
        var read = 0;
        while (read < buffer.Length)
        {
            var chunk = await input.ReadAsync(buffer.AsMemory(read), token).ConfigureAwait(false);
            if (chunk == 0) break;
            read += chunk;
        }
        token.ThrowIfCancellationRequested();
        return PreviewPickerShortcutImport(buffer.AsMemory(0, read), isMac);
    }

    public PickerShortcutImportPreview PreviewPickerShortcutImport(ReadOnlyMemory<byte> utf8, bool isMac)
    {
        var parsed = PickerShortcutProfileImport.Read(utf8, out var entries);
        if (parsed != PickerShortcutImportStatus.Ready) return new(parsed);

        try
        {
            using var connection = OpenConnection();
            var before = ReadPickerShortcutRows(connection);
            var after = new Dictionary<string, string?>(before, StringComparer.Ordinal);
            foreach (var (command, binding) in entries) after[command] = binding;

            // Validate final chords together so intentional swaps can apply
            // while conflicts with defaults or omitted rows are still rejected.
            var effective = after.Where(row => !string.IsNullOrEmpty(row.Value))
                .ToDictionary(row => row.Key, row => row.Value!, StringComparer.Ordinal);
            var issues = new ModelPickerShortcuts(isMac).Restore(effective);
            foreach (var (command, _) in ModelPickerShortcuts.Defaults)
                if (issues.TryGetValue(command, out var issue))
                    return new(issue.Reason switch
                    {
                        "conflict" => PickerShortcutImportStatus.Conflict,
                        "reserved" => PickerShortcutImportStatus.ReservedBinding,
                        _ => PickerShortcutImportStatus.InvalidBinding
                    }, Command: command, ConflictingCommand: issue.ConflictingCommand);

            var changes = ModelPickerShortcuts.Defaults
                .Where(row => !string.Equals(before[row.Command], after[row.Command], StringComparison.Ordinal))
                .Select(row => new PickerShortcutImportChange(row.Command, before[row.Command], after[row.Command]!))
                .ToArray();
            return changes.Length == 0 ? new(PickerShortcutImportStatus.NoChanges) :
                new(PickerShortcutImportStatus.Ready, new(_connectionString, before, after, changes));
        }
        catch (SqliteException) { return new(PickerShortcutImportStatus.StorageUnavailable); }
    }

    public PickerShortcutImportStatus ApplyPickerShortcutImport(PickerShortcutImportPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!string.Equals(_connectionString, plan.Store, StringComparison.Ordinal) || !plan.StartApply())
            return PickerShortcutImportStatus.InvalidReceipt;
        var status = ReplacePickerShortcutRows(plan, undo: false);
        if (status == PickerShortcutImportStatus.Applied) plan.MarkApplied();
        return status;
    }

    public PickerShortcutImportStatus UndoPickerShortcutImport(PickerShortcutImportPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!string.Equals(_connectionString, plan.Store, StringComparison.Ordinal) || !plan.StartUndo())
            return PickerShortcutImportStatus.InvalidReceipt;
        return ReplacePickerShortcutRows(plan, undo: true);
    }

    private PickerShortcutImportStatus ReplacePickerShortcutRows(PickerShortcutImportPlan plan, bool undo)
    {
        try
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var transaction = connection.BeginTransaction(deferred: false);
            var expected = undo ? plan.After : plan.Before;
            var current = ReadPickerShortcutRows(connection, transaction);
            if (expected.Any(row => !string.Equals(row.Value, current[row.Key], StringComparison.Ordinal)))
                return PickerShortcutImportStatus.BaselineChanged;

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = 1;
            var key = command.Parameters.Add("$key", SqliteType.Text);
            var value = command.Parameters.Add("$value", SqliteType.Text);
            foreach (var item in plan.Changes)
            {
                key.Value = PickerBindingPrefix + item.Command;
                var target = undo ? item.Before : item.After;
                value.Value = (object?)target ?? DBNull.Value;
                command.CommandText = target is null
                    ? "DELETE FROM app_settings WHERE key = $key;"
                    : """
                      INSERT INTO app_settings (key, value) VALUES ($key, $value)
                      ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                      """;
                if (command.ExecuteNonQuery() != 1) return PickerShortcutImportStatus.StorageUnavailable;
            }
            transaction.Commit();
            return undo ? PickerShortcutImportStatus.Undone : PickerShortcutImportStatus.Applied;
        }
        catch (SqliteException) { return PickerShortcutImportStatus.StorageUnavailable; }
    }

    private static Dictionary<string, string?> ReadPickerShortcutRows(SqliteConnection connection,
        SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 1;
        var current = new Dictionary<string, string?>(StringComparer.Ordinal);
        var names = new List<string>();
        foreach (var (action, _) in ModelPickerShortcuts.Defaults)
        {
            var name = "$action" + names.Count;
            command.Parameters.AddWithValue(name, PickerBindingPrefix + action);
            names.Add(name);
            current.Add(action, null); // A missing row differs from an explicit default.
        }
        command.CommandText = $"SELECT key, value FROM app_settings WHERE key IN ({string.Join(',', names)});";
        using var rows = command.ExecuteReader();
        while (rows.Read())
            current[rows.GetString(0)[PickerBindingPrefix.Length..]] = rows.GetString(1);
        return current;
    }
}
