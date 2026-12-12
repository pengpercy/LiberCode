using System.Diagnostics;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace LiberCode.Core.Preview;

public sealed record OwnedSqlitePreviewTable(string Name, long RowCount, bool RowCountCapped, string[] Columns, string[][] Rows);

/// <summary>A bounded, nonexecuting-as-an-application view of a verified attachment snapshot, not a SQL console.</summary>
public static class OwnedSqliteAttachmentPreview
{
    public const int MaximumFileBytes = 8 * 1024 * 1024;
    private const int MaximumTables = 12;
    private const int MaximumColumns = 24;
    private const int MaximumRows = 32;
    private const int RowCountLimit = 200;
    private const int MaximumCellCharacters = 256;

    public static IReadOnlyList<OwnedSqlitePreviewTable>? Read(byte[] snapshot, CancellationToken cancellationToken = default)
    {
        // A message attachment is one complete rollback-journal-format
        // database snapshot, not a main file that needs external WAL pages.
        if (snapshot.Length is < 100 or > MaximumFileBytes ||
            !snapshot.AsSpan().StartsWith("SQLite format 3\0"u8) || snapshot[18] != 1 || snapshot[19] != 1) return null;
        var directory = Directory.CreateTempSubdirectory("libercode-owned-sqlite-preview-");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(directory.FullName, "attachment.sqlite");
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                output.Write(snapshot);
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Private,
                Pooling = false,
                DefaultTimeout = 1
            }.ToString());
            connection.Open();
            if (connection.Handle is not { } handle) return null;
            var budget = new PreviewBudget(cancellationToken);
            raw.sqlite3_progress_handler(handle, 1_000, static state => ((PreviewBudget)state!).Stop(), budget);
            raw.sqlite3_limit(handle, raw.SQLITE_LIMIT_LENGTH, 128 * 1024);
            raw.sqlite3_limit(handle, raw.SQLITE_LIMIT_SQL_LENGTH, 16 * 1024);
            raw.sqlite3_limit(handle, raw.SQLITE_LIMIT_COLUMN, 96);
            raw.sqlite3_limit(handle, raw.SQLITE_LIMIT_EXPR_DEPTH, 48);
            raw.sqlite3_limit(handle, raw.SQLITE_LIMIT_VDBE_OP, 20_000);
            raw.sqlite3_limit(handle, raw.SQLITE_LIMIT_ATTACHED, 0);
            raw.sqlite3_limit(handle, raw.SQLITE_LIMIT_WORKER_THREADS, 0);
            using (var setup = connection.CreateCommand())
            {
                setup.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON; PRAGMA temp_store=MEMORY;";
                setup.ExecuteNonQuery();
            }
            var authorizeResult = raw.sqlite3_set_authorizer(handle, (strdelegate_authorizer)AuthorizePreview, null);
            if (authorizeResult != raw.SQLITE_OK) return null;

            var tables = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA main.table_list;";
                using var cards = command.ExecuteReader();
                while (cards.Read())
                {
                    if (cards.GetString(0) != "main" || cards.GetString(2) != "table" ||
                        cards.GetInt32(3) is <= 0 or > MaximumColumns) continue;
                    var name = cards.GetString(1);
                    if (!ValidIdentifier(name) || name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase)) continue;
                    if (tables.Count == MaximumTables) return null;
                    tables.Add(name);
                }
            }

            var result = new List<OwnedSqlitePreviewTable>();
            foreach (var table in tables.Order(StringComparer.OrdinalIgnoreCase).ThenBy(value => value, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var identifier = Quote(table);
                var columns = new List<string>();
                using (var metadata = connection.CreateCommand())
                {
                    metadata.CommandText = $"PRAGMA main.table_xinfo({identifier});";
                    using var reader = metadata.ExecuteReader();
                    while (reader.Read())
                    {
                        if (reader.GetInt32(6) is not (0 or 2 or 3)) continue;
                        var name = reader.GetString(1);
                        if (!ValidIdentifier(name) || columns.Count == MaximumColumns) return null;
                        columns.Add(name);
                    }
                }
                if (columns.Count == 0) continue;
                long count;
                using (var amount = connection.CreateCommand())
                {
                    amount.CommandText = $"SELECT count(*) FROM (SELECT 1 FROM main.{identifier} LIMIT {RowCountLimit + 1});";
                    count = (long)(amount.ExecuteScalar() ?? 0L);
                }

                var rows = new List<string[]>();
                using (var content = connection.CreateCommand())
                {
                    var projection = string.Join(", ", columns.Select(column =>
                    {
                        var c = Quote(column);
                        return $"CASE typeof({c}) WHEN 'blob' THEN '[BLOB]' WHEN 'null' THEN 'NULL' WHEN 'text' THEN substr({c}, 1, {MaximumCellCharacters}) ELSE CAST({c} AS TEXT) END";
                    }));
                    content.CommandText = $"SELECT {projection} FROM main.{identifier} LIMIT {MaximumRows};";
                    using var reader = content.ExecuteReader();
                    while (reader.Read())
                    {
                        var row = new string[columns.Count];
                        for (var index = 0; index < row.Length; index++) row[index] = reader.GetString(index);
                        rows.Add(row);
                    }
                }
                result.Add(new(table, Math.Min(count, RowCountLimit), count > RowCountLimit, columns.ToArray(), rows.ToArray()));
            }
            return result;
        }
        catch (SqliteException) { return null; }
        finally { directory.Delete(recursive: true); }
    }

    private static bool ValidIdentifier(string value) => value.Length is > 0 and <= 128 && !value.Any(char.IsControl);
    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static int AuthorizePreview(object state, int action, string first, string second, string database, string origin) =>
        action switch
        {
            raw.SQLITE_SELECT => raw.SQLITE_OK,
            raw.SQLITE_READ when database == "main" && string.IsNullOrEmpty(origin) => raw.SQLITE_OK,
            raw.SQLITE_PRAGMA when first is "table_list" or "table_xinfo" => raw.SQLITE_OK,
            raw.SQLITE_FUNCTION when second is "count" or "typeof" or "substr" or "upper" or "lower" or "coalesce" or "ifnull" => raw.SQLITE_OK,
            _ => raw.SQLITE_DENY
        };

    private sealed class PreviewBudget(CancellationToken token)
    {
        private readonly long _started = Stopwatch.GetTimestamp();
        private int _steps;
        internal int Stop() => token.IsCancellationRequested || ++_steps > 300 ||
            Stopwatch.GetElapsedTime(_started) > TimeSpan.FromSeconds(1) ? 1 : 0;
    }
}
