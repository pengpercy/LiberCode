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
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 2
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        return CheckSchemaVersion(command);
    }

    /// <summary>Explicit opt-in opening API for existing current databases; does not migrate or repair schema.</summary>
    /// <remarks>The scheduler's existing legacy startup policy does not use this API yet.</remarks>
    public static SqliteOrchestrationEngine OpenCurrentSchema(string databasePath) => new(databasePath, allowMigration: false);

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
