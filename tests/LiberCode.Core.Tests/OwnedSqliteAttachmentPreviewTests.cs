using LiberCode.Core.Preview;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class OwnedSqliteAttachmentPreviewTests
{
    [Fact]
    public void PrivateReadOnlyPreviewIncludesGeneratedColumnsButNeverExecutesAView()
    {
        var root = Directory.CreateTempSubdirectory("libercode-owned-sqlite-table-test-");
        try
        {
            var path = Path.Combine(root.FullName, "private-fixture.sqlite");
            using (var sqlite = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                sqlite.Open();
                using var setup = sqlite.CreateCommand();
                setup.CommandText = """"
                    CREATE TABLE "ordinary ""quoted""" (
                        price INTEGER, qty INTEGER,
                        total INTEGER GENERATED ALWAYS AS (price*qty) STORED,
                        doubled INTEGER GENERATED ALWAYS AS (price*2) VIRTUAL,
                        content BLOB);
                    INSERT INTO "ordinary ""quoted"""(price,qty,content) VALUES (7,3,X'ABCD');
                    CREATE VIEW hidden AS SELECT * FROM "ordinary ""quoted""";
                    """";
                setup.ExecuteNonQuery();
            }

            var snapshot = File.ReadAllBytes(path);
            var preview = Assert.IsAssignableFrom<IReadOnlyList<OwnedSqlitePreviewTable>>(OwnedSqliteAttachmentPreview.Read(snapshot));
            var table = Assert.Single(preview);
            Assert.Equal("ordinary \"quoted\"", table.Name);
            Assert.Equal(1, table.RowCount);
            Assert.False(table.RowCountCapped);
            Assert.Equal(["price", "qty", "total", "doubled", "content"], table.Columns);
            Assert.Equal(["7", "3", "21", "14", "[BLOB]"], Assert.Single(table.Rows));
            Assert.Equal(snapshot, File.ReadAllBytes(path));
            Assert.Equal([path], Directory.EnumerateFileSystemEntries(root.FullName).ToArray());
            Assert.Null(OwnedSqliteAttachmentPreview.Read("not SQLite"u8.ToArray()));
            var walHeader = snapshot.ToArray();
            walHeader[18] = walHeader[19] = 2;
            Assert.Null(OwnedSqliteAttachmentPreview.Read(walHeader));
        }
        finally { root.Delete(recursive: true); }
    }
}
