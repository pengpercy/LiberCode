using System.Globalization;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const string InitializationReceiptKey = "storage.desktop-initialization";
    // Bump this revision when adding a startup repair or a derived-index refresh
    // without changing the public database schema version.
    private const int InitializationRevision = 12;

    private static string ReadInitializationStamp(SqliteCommand command)
    {
        command.CommandText = "PRAGMA schema_version;";
        var schemaCookie = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        return FormattableString.Invariant($"{InitializationRevision}:{schemaCookie}");
    }

    private static (DatabaseSchemaPreflight Schema, bool Initialized) ReadDesktopInitializationPreflight(string path)
    {
        if (!File.Exists(path)) return (new(DatabaseSchemaStatus.Missing), false);
        using var connection = OpenSchemaReader(path);
        // The schema version, schema cookie and receipts must come from one
        // snapshot. Release this deferred reader before any write-side repair.
        using var read = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = read;
        var schema = CheckSchemaVersion(command);
        if (schema.Status != DatabaseSchemaStatus.Current) return (schema, false);
        if (HasCompleteDesktopInitialization(command)) return (schema, true);
        // Matching PRAGMA user_version neither proves ownership nor grants
        // permission to repair a different application's database.
        RequireKnownWorkspace(command, schema.Version);
        return (schema, false);
    }

    private static bool HasCompleteDesktopInitialization(SqliteCommand command)
    {
        // An initialization with a matching receipt from another additive
        // upgrade may lack archive, snooze or local review objects.
        command.CommandText = """
            SELECT COUNT(*) FROM sqlite_schema
            WHERE (type = 'table' AND name IN ('sidebar_thread_archive_tokens','sent_review_comments','sidebar_snooze_claims'))
               OR (type = 'trigger' AND name IN (
                    'sidebar_snooze_claim_insert','sidebar_snooze_claim_update','sidebar_snooze_claim_delete',
                    'sidebar_archive_token_insert', 'sidebar_archive_token_transition', 'sidebar_archive_token_delete','drop_sent_reviews_on_delete'));
            """;
        if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 10) return false;
        if (!HasProjectComposerWorkspaceChoiceColumn(command)) return false;
        // A crash after the schema transaction but before WAL setup must still
        // take the existing repair path.
        command.CommandText = "PRAGMA journal_mode;";
        if (!string.Equals(command.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase)) return false;
        var expected = ReadInitializationStamp(command);
        command.CommandText = """
            SELECT value FROM app_settings WHERE key = $key AND EXISTS (
                SELECT 1 FROM app_settings WHERE key = $search AND value = '1'
            ) AND EXISTS (
                SELECT 1 FROM app_settings WHERE key = $forks AND value = '1'
            ) AND EXISTS (
                SELECT 1 FROM app_settings WHERE key = $citations AND value = '1'
            );
            """;
        command.Parameters.AddWithValue("$key", InitializationReceiptKey);
        command.Parameters.AddWithValue("$search", VisibleSearchIndexReceipt);
        command.Parameters.AddWithValue("$forks", InheritedForkReceipt);
        command.Parameters.AddWithValue("$citations", VisibleNativeCitationIndexReceipt);
        try { return string.Equals(command.ExecuteScalar() as string, expected, StringComparison.Ordinal); }
        catch (SqliteException error) when (error.SqliteErrorCode == 1) { return false; }
    }

    private static void RememberDesktopInitialization(SqliteCommand command)
    {
        var stamp = ReadInitializationStamp(command);
        command.CommandText = """
            INSERT INTO app_settings(key, value) VALUES ($key, $stamp)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        var key = command.Parameters.AddWithValue("$key", InitializationReceiptKey);
        var value = command.Parameters.AddWithValue("$stamp", stamp);
        try { command.ExecuteNonQuery(); }
        finally
        {
            command.Parameters.Remove(key);
            command.Parameters.Remove(value);
        }
    }
}
