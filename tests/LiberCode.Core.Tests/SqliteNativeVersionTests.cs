using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SqliteNativeVersionTests
{
    [Fact]
    public void BundledSqliteIncludesTheAggregateFix()
    {
        // GHSA-2m69-gcr7-jv3q: verify the library the test host loaded,
        // not just the version of the managed NuGet reference.
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sqlite_version()";
        var installed = Assert.IsType<string>(command.ExecuteScalar());
        Assert.True(Version.Parse(installed) >= new Version(3, 50, 2), $"Loaded SQLite {installed}; expected 3.50.2 or later.");
    }
}
