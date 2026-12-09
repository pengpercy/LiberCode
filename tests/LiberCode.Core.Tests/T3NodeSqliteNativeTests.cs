using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>Native storage behavior reviewed against T3 nodeSqliteClient.test.ts at 15a3ce8;
/// no Node worker, Effect reservation, or generic SQL transport contract is implied.</summary>
public sealed class T3NodeSqliteNativeTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-t3-sqlite-client-");
    private string Database => Path.Combine(_fixture.FullName, "fixture.db");
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void ProductionSettingQueryWorksAgainAfterDisposableSchemaRecovery()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        store.WriteSetting("fixture", "original");
        using var admin = Open();
        Execute(admin, "ALTER TABLE app_settings RENAME TO app_settings_fixture;");
        Assert.Equal(1, Assert.Throws<SqliteException>(() => store.ReadSetting("fixture")).SqliteErrorCode);
        Execute(admin, "ALTER TABLE app_settings_fixture RENAME TO app_settings;");
        Assert.Equal("original", store.ReadSetting("fixture"));
        store.WriteSetting("fixture", "recovered");
        Assert.Equal("recovered", store.ReadSetting("fixture"));
    }

    [Theory]
    [InlineData(300, 16 * 1024)]
    [InlineData(10_000, 6)]
    public void ProductionProjectLocationReadReturnsAllWideOrNarrowRows(int count, int width)
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var settings = Enumerable.Range(1, count).Select(index =>
            (Key: $"project.location:{index:D5}", Value: $"{new string('x', width)}{index:D5}")).ToArray();
        store.WriteSettings(settings);
        var rows = store.ReadProjectLocations();
        Assert.Equal(count, rows.Count);
        Assert.All(settings, row => Assert.Equal(row.Value, rows[row.Key["project.location:".Length..]]));
    }

    [Fact]
    public void ProductionSettingsBatchRollsBackAndLaterWritesAfterAConstraintFailure()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        store.WriteSetting("good-key", "original");
        using var admin = Open();
        Execute(admin, """
            CREATE TRIGGER fixture_reject_setting BEFORE INSERT ON app_settings
            WHEN NEW.key = 'blocked-key'
            BEGIN SELECT RAISE(ABORT, 'fixture setting constraint'); END;
            """);
        var constraint = Assert.Throws<SqliteException>(() => store.WriteSettings([
            ("good-key", "partial"), ("blocked-key", "no"), ("never-key", "no")
        ]));
        Assert.Equal(19, constraint.SqliteErrorCode);
        Assert.Equal("original", store.ReadSetting("good-key"));
        Assert.Null(store.ReadSetting("blocked-key"));
        Assert.Null(store.ReadSetting("never-key"));
        store.WriteSettings([("good-key", "recovered"), ("new-key", "applied")]);
        Assert.Equal("recovered", store.ReadSetting("good-key"));
        Assert.Equal("applied", store.ReadSetting("new-key"));
    }

    [Fact]
    public void BusyProductionFavoriteWriteDoesNotChangeDataAndSucceedsOnlyAfterExplicitRetry()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var existing = new ModelFavorite("fixture", "known");
        var next = new ModelFavorite("fixture", "next");
        store.WriteModelFavorites([existing]);
        using (var contender = Open())
        using (var lease = contender.BeginTransaction(deferred: false))
        {
            var locked = Assert.Throws<SqliteException>(() => store.SetModelFavorite(next, true, []));
            Assert.Equal(5, locked.SqliteErrorCode);
            Assert.Equal([existing], store.ReadModelFavorites());
            lease.Commit();
        }
        Assert.Equal([existing, next], store.SetModelFavorite(next, true, []));
        using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(Database);
        Assert.Equal([existing, next], reopened.ReadModelFavorites());
    }

    [Fact]
    public void ProductionUsageReaderAndSettlementRespondWhileAnotherReaderPinsAnOldSnapshot()
    {
        using var store = new SqliteOrchestrationEngine(Database);
        var parent = store.CreateThread("fixture", "Fixture", "Local usage", Selection);
        AppendMeasuredTurn(store, parent, 1250);
        using var outside = Open(SqliteOpenMode.ReadOnly);
        using var snapshot = outside.BeginTransaction(deferred: true);
        const string count = "SELECT COUNT(*) FROM events WHERE event_type='turn.completed';";
        Assert.Equal(1L, Scalar(outside, count, snapshot));
        Assert.Equal(new LocalUsageSummary(1, 1, 1250), store.ReadLocalUsage());
        var refused = Assert.Throws<SqliteException>(() =>
            Execute(outside, "DELETE FROM events WHERE event_type='turn.completed';", snapshot));
        Assert.Equal(8, refused.SqliteErrorCode);

        AppendMeasuredTurn(store, parent, 250);
        Assert.Equal(1L, Scalar(outside, count, snapshot));
        Assert.Equal(new LocalUsageSummary(2, 2, 1500), store.ReadLocalUsage());
        snapshot.Commit();
        Assert.Equal(2L, Scalar(outside, count));
        Assert.Equal("ok", Scalar(outside, "PRAGMA integrity_check;"));
    }

    private static void AppendMeasuredTurn(SqliteOrchestrationEngine store, ThreadRecord thread, long duration) =>
        store.AppendTurn(thread.ThreadId, "synthetic input", "", Selection, execution: new(Selection, null, null),
            workLog: new("", duration, [], ""));

    private SqliteConnection Open(SqliteOpenMode mode = SqliteOpenMode.ReadWrite)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Database, Mode = mode, Cache = SqliteCacheMode.Private, Pooling = false, DefaultTimeout = 2
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string statement, SqliteTransaction? tx = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = statement;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string statement, SqliteTransaction? tx = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = statement;
        return command.ExecuteScalar();
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
