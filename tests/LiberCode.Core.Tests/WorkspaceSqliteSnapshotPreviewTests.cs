using System.Buffers.Binary;
using LiberCode.Core.Preview;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorkspaceSqliteSnapshotPreviewTests
{
    [Fact]
    public void CompleteOrdinaryRollbackSnapshotRetainsOwnTablesAndBoundedRows()
    {
        var root = Directory.CreateTempSubdirectory("libercode-workspace-sqlite-core-");
        try
        {
            var path = Path.Combine(root.FullName, "source.sqlite");
            Create(path, """
                CREATE TABLE aaOrders (price INTEGER, quantity INTEGER, total INTEGER GENERATED ALWAYS AS (price*quantity) STORED,
                    doubled INTEGER GENERATED ALWAYS AS (price*2) VIRTUAL);
                INSERT INTO aaOrders(price,quantity) VALUES (7,3);
                CREATE TABLE zzEmpty(stock INTEGER);
                CREATE VIEW hidden AS SELECT * FROM aaOrders;
                """);
            var bytes = File.ReadAllBytes(path);
            Assert.True(WorkspaceSqliteSnapshotPreview.IsCompleteRollbackSnapshot(bytes));
            var tables = Assert.IsAssignableFrom<IReadOnlyList<WorkspaceSqliteTablePreview>>(WorkspaceSqliteSnapshotPreview.Read(bytes));
            Assert.Equal(["aaOrders", "zzEmpty"], tables.Select(table => table.Name));
            Assert.Equal(1, tables[0].RowCount);
            Assert.False(tables[0].Grid.Truncated);
            Assert.Equal(["price", "quantity", "total", "doubled"], tables[0].Grid.Rows[0]);
            Assert.Equal(["7", "3", "21", "14"], tables[0].Grid.Rows[1]);
            Assert.Equal("21", tables[0].Grid.ValueAt(new(2, 3)));
            Assert.Equal(0, tables[1].RowCount);
            Assert.Equal(["stock"], Assert.Single(tables[1].Grid.Rows));
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal([path], Directory.EnumerateFileSystemEntries(root.FullName).ToArray());
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("magic")]
    [InlineData("wal")]
    [InlineData("page-size")]
    [InlineData("page-count")]
    [InlineData("valid-for")]
    [InlineData("truncated")]
    [InlineData("trailing")]
    public void CorruptOrIncompleteSnapshotRefusesBeforePrivateSqliteReader(string kind)
    {
        var root = Directory.CreateTempSubdirectory("libercode-sqlite-header-core-");
        try
        {
            var path = Path.Combine(root.FullName, "source.db");
            Create(path, "CREATE TABLE inventory(stock INTEGER); INSERT INTO inventory VALUES(42);");
            var original = File.ReadAllBytes(path);
            var bytes = original.ToArray();
            Assert.True(WorkspaceSqliteSnapshotPreview.IsCompleteRollbackSnapshot(bytes));
            switch (kind)
            {
                case "magic": bytes[0] ^= 1; break;
                case "wal": bytes[18] = bytes[19] = 2; break;
                case "page-size": BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(16, 2), 768); break;
                case "page-count": BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(28, 4), 0); break;
                case "valid-for": bytes[95] ^= 1; break;
                case "truncated": bytes = bytes[..^1]; break;
                case "trailing": bytes = [.. bytes, 0]; break;
            }
            Assert.False(WorkspaceSqliteSnapshotPreview.IsCompleteRollbackSnapshot(bytes));
            Assert.Null(WorkspaceSqliteSnapshotPreview.Read(bytes));
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Equal([path], Directory.EnumerateFileSystemEntries(root.FullName).ToArray());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ActualMaximumSqlitePageSizeRetainsValidOrdinaryDatabase()
    {
        var root = Directory.CreateTempSubdirectory("libercode-sqlite-large-page-core-");
        try
        {
            var path = Path.Combine(root.FullName, "source.db");
            Create(path, "PRAGMA page_size=65536; VACUUM; CREATE TABLE inventory(stock INTEGER); INSERT INTO inventory VALUES(42);");
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(16, 2)));
            Assert.True(WorkspaceSqliteSnapshotPreview.IsCompleteRollbackSnapshot(bytes));
            var table = Assert.Single(WorkspaceSqliteSnapshotPreview.Read(bytes)!);
            Assert.Equal("42", table.Grid.ValueAt(new(2, 1)));
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task AdjacentMetadataRefusesOrdinaryFilesDirectoriesDanglingLinksAndCaseAliases()
    {
        var root = Directory.CreateTempSubdirectory("libercode-sqlite-sidecars-core-");
        try
        {
            var path = Path.Combine(root.FullName, "source.db");
            Create(path, "CREATE TABLE inventory(stock INTEGER);");
            var identity = await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(path, root.FullName, [root.FullName]);
            Assert.NotNull(identity);
            async Task<bool> Clean() => await WorkspaceSqliteSnapshotPreview.HasNoAdjacentStateFilesAsync(path, root.FullName, identity!);
            Assert.True(await Clean());
            var original = File.ReadAllBytes(path);
            var journal = path + "-journal";
            File.WriteAllText(journal, "inert synthetic journal");
            Assert.False(await Clean());
            Assert.Equal("inert synthetic journal", File.ReadAllText(journal));
            File.Delete(journal);
            Directory.CreateDirectory(path + "-shm");
            Assert.False(await Clean());
            Directory.Delete(path + "-shm");
            var alias = Path.Combine(root.FullName, "SOURCE.DB-WAL");
            File.WriteAllText(alias, "inert synthetic alias");
            Assert.False(await Clean());
            File.Delete(alias);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                var link = path + "-wal";
                var missing = Path.Combine(root.FullName, "never-created");
                File.CreateSymbolicLink(link, missing);
                Assert.False(await Clean());
                Assert.Equal(missing, new FileInfo(link).LinkTarget);
                Assert.False(File.Exists(missing));
                File.Delete(link);
            }
            Assert.True(await Clean());
            Assert.False(await WorkspaceSqliteSnapshotPreview.HasNoAdjacentStateFilesAsync(path, root.FullName, "wrong-identity"));
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Equal([path], Directory.EnumerateFileSystemEntries(root.FullName).ToArray());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void SnapshotGridReportsRowCountAndCellBoundsInsteadOfFullTable()
    {
        var root = Directory.CreateTempSubdirectory("libercode-sqlite-table-bounds-core-");
        try
        {
            var path = Path.Combine(root.FullName, "source.db");
            Create(path, """
                CREATE TABLE inventory(id INTEGER, note TEXT);
                WITH RECURSIVE n(value) AS (VALUES(1) UNION ALL SELECT value+1 FROM n WHERE value<250)
                INSERT INTO inventory SELECT value, substr(hex(zeroblob(150)),1,300) FROM n;
                """);
            var bytes = File.ReadAllBytes(path);
            var table = Assert.Single(WorkspaceSqliteSnapshotPreview.Read(bytes)!);
            Assert.Equal(200, table.RowCount);
            Assert.True(table.RowCountCapped);
            Assert.True(table.Grid.Truncated);
            Assert.Equal(33, table.Grid.Rows.Count);
            Assert.Equal(256, table.Grid.Rows[1][1].Length);
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        finally { root.Delete(recursive: true); }
    }

    private static void Create(string path, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using var setup = connection.CreateCommand();
        setup.CommandText = sql;
        setup.ExecuteNonQuery();
    }
}
