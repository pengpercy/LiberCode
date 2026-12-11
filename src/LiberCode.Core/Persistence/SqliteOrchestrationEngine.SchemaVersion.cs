using System.Globalization;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public enum DatabaseSchemaStatus { Missing, Pending, Current, Unsupported }

public sealed record DatabaseSchemaPreflight(DatabaseSchemaStatus Status, long? Version = null);

public sealed partial class SqliteOrchestrationEngine
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>Reads the committed schema receipt without creating the main database or executing DDL.</summary>
    /// <remarks>SQLite may need its normal WAL/shared-memory sidecars to read the latest committed state.</remarks>
    public static DatabaseSchemaPreflight ReadSchemaPreflight(string databasePath)
    {
        var path = Path.GetFullPath(databasePath);
        if (!File.Exists(path)) return new(DatabaseSchemaStatus.Missing);
        using var connection = OpenSchemaReader(path);
        using var command = connection.CreateCommand();
        return CheckSchemaVersion(command);
    }

    private static SqliteConnection OpenSchemaReader(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 2
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Explicit opt-in opening API for existing current databases; does not migrate or repair schema.</summary>
    public static SqliteOrchestrationEngine OpenCurrentSchema(string databasePath) =>
        new(databasePath, allowMigration: false, allowCreate: false);

    /// <summary>Opens an existing workspace after the scheduled-worker role has been admitted.</summary>
    public static SqliteOrchestrationEngine OpenRegisteredWorkerSchema(string databasePath)
    {
        var schema = ReadSchemaPreflight(databasePath);
        if (schema.Status is not (DatabaseSchemaStatus.Pending or DatabaseSchemaStatus.Current))
            RequireCurrentSchema(schema);

        // An unrelated valid SQLite file often also has user_version=0. Recognize
        // the old LiberCode workspace footprint, never take over such a file.
        using (var connection = OpenSchemaReader(databasePath))
        using (var command = connection.CreateCommand())
            RequireKnownWorkspace(command);

        return schema.Status == DatabaseSchemaStatus.Current ? OpenCurrentSchema(databasePath) :
            new(databasePath, allowMigration: true, allowCreate: false);
    }

    private static void RequireKnownWorkspace(SqliteCommand command, long? receipt = null)
    {
        command.CommandText = """
            SELECT count(*) = 3
              AND (SELECT count(*) FROM pragma_table_info('threads')
                   WHERE name IN ('thread_id','project_id','title','updated_at','payload_json')) = 5
              AND (SELECT count(*) FROM pragma_table_info('events')
                   WHERE name IN ('event_type','occurred_at','payload_json')) = 3
              AND (SELECT count(*) FROM pragma_table_info('app_settings')
                   WHERE name IN ('key','value')) = 2
              FROM sqlite_schema
              WHERE type = 'table' AND name IN ('threads','events','app_settings');
            """;
        if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
            throw new InvalidOperationException(receipt is { } version
                ? FormattableString.Invariant($"The database schema receipt {version} does not belong to a recognized LiberCode workspace.")
                : "The existing database is not a recognized LiberCode workspace.");
    }

    private static DatabaseSchemaPreflight CheckSchemaVersion(SqliteCommand command)
    {
        command.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        return new(version switch
        {
            0 => DatabaseSchemaStatus.Pending,
            CurrentSchemaVersion => DatabaseSchemaStatus.Current,
            _ => DatabaseSchemaStatus.Unsupported
        }, version);
    }

    private static void RequireCurrentSchema(DatabaseSchemaPreflight schema)
    {
        if (schema.Status != DatabaseSchemaStatus.Current)
            throw new InvalidOperationException(schema.Status switch
            {
                DatabaseSchemaStatus.Pending => "Open LiberCode on the desktop to upgrade the database before starting a worker.",
                DatabaseSchemaStatus.Unsupported => "The database schema is not supported by this LiberCode version.",
                _ => "An existing LiberCode database is required."
            });
    }
}
