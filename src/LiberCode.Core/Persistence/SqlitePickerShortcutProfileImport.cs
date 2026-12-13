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
            foreach (var (command, binding) in entries)
            {
                var fallback = ModelPickerShortcuts.Defaults.First(row => row.Command == command).Default;
                var existing = string.IsNullOrEmpty(before[command]) ? fallback : before[command]!;
                // Whitespace/aliases must not turn unchanged effective defaults
                // or an explicit disable into a write. Invalid legacy rows still
                // require a valid explicit replacement.
                if (PickerShortcut.TryParse(binding, isMac, out var next))
                {
                    if (PickerShortcut.TryParse(existing, isMac, out var current) && next == current) continue;
                    if (PickerShortcut.TryParse(fallback, isMac, out var defaultKey) && next == defaultKey)
                    {
                        after[command] = null;
                        continue;
                    }
                }
                after[command] = binding;
            }

            // Validate final chords together so intentional swaps can apply
            // while conflicts with defaults or omitted rows are still rejected.
            var overrides = after.Where(row => row.Key != ModelPickerShortcuts.AlternateToggle &&
                    !string.IsNullOrEmpty(row.Value))
                .Select(row => new ShortcutProfileRule(row.Key, row.Value!)).ToArray();
            var effective = OrderedShortcutProfile.Merge(ModelPickerShortcuts.ProfileDefaults, overrides,
                    ModelPickerShortcuts.Defaults.Count)
                .ToDictionary(row => row.Command, row => row.Key, StringComparer.Ordinal);
            // The alternate is local only: include it in conflict checking and
            // the apply/undo baseline, never in the imported rules or writes.
            if (before[ModelPickerShortcuts.AlternateToggle] is { Length: > 0 } alternate)
                effective[ModelPickerShortcuts.AlternateToggle] = alternate;
            var issues = new ModelPickerShortcuts(isMac).Restore(effective);
            foreach (var (command, _) in ModelPickerShortcuts.LocalBindings)
                if (issues.TryGetValue(command, out var issue))
                    return new(issue.Reason switch
                    {
                        "conflict" => PickerShortcutImportStatus.Conflict,
                        "reserved" => PickerShortcutImportStatus.ReservedBinding,
                        _ => PickerShortcutImportStatus.InvalidBinding
                    }, Command: command, ConflictingCommand: issue.ConflictingCommand);

            var changes = ModelPickerShortcuts.Defaults
                .Where(row => !string.Equals(before[row.Command], after[row.Command], StringComparison.Ordinal))
                .Select(row => new PickerShortcutImportChange(row.Command, before[row.Command], after[row.Command] ?? row.Default))
                .ToArray();
            return changes.Length == 0 ? new(PickerShortcutImportStatus.NoChanges) :
                new(PickerShortcutImportStatus.Ready, new(_connectionString, before, after, changes));
        }
        catch (SqliteException) { return new(PickerShortcutImportStatus.StorageUnavailable); }
    }

    public PickerShortcutImportStatus ApplyPickerShortcutImport(PickerShortcutImportPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!MatchesPickerProfile(plan) || !plan.StartApply())
            return PickerShortcutImportStatus.InvalidReceipt;
        var status = ReplacePickerShortcutRows(plan, undo: false);
        if (status == PickerShortcutImportStatus.Applied) plan.MarkApplied();
        return status;
    }

    public PickerShortcutImportStatus UndoPickerShortcutImport(PickerShortcutImportPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!MatchesPickerProfile(plan) || !plan.StartUndo())
            return PickerShortcutImportStatus.InvalidReceipt;
        return ReplacePickerShortcutRows(plan, undo: true);
    }

    private bool MatchesPickerProfile(PickerShortcutImportPlan plan) =>
        string.Equals(_connectionString, plan.Store, StringComparison.Ordinal) &&
        string.Equals(ModelPickerShortcuts.DefaultsSignature, plan.DefaultsSignature, StringComparison.Ordinal);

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
                var target = undo ? plan.Before[item.Command] : plan.After[item.Command];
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
        foreach (var (action, _) in ModelPickerShortcuts.LocalBindings)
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
