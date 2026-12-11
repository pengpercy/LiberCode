using System.Collections.Concurrent;
using LiberCode.Contracts;
using LiberCode.Core.Diagnostics;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3DatabaseMigrationLogTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-migration-progress-fixture-");
    private string Database => Path.Combine(_fixture.FullName, "private-fixture-database.db");

    [Fact]
    public void NativeSecondStepCarriesCurrentAndTotalBeforeTheSchemaReceiptCommits()
    {
        SeedLegacy();
        var evidence = new List<(DatabaseMigrationObservation Observation, DatabaseSchemaStatus Status)>();
        using var engine = new SqliteOrchestrationEngine(Database, evt =>
            evidence.Add((evt, SqliteOrchestrationEngine.ReadSchemaPreflight(Database).Status)));

        var step = Assert.Single(evidence, item => item.Observation.Current == 2);
        Assert.Equal(DatabaseMigrationStage.Step, step.Observation.Stage);
        Assert.Equal(4, step.Observation.Total);
        Assert.Equal(DatabaseSchemaStatus.Pending, step.Status);
        Assert.Equal(DatabaseMigrationStage.Committed, evidence[^1].Observation.Stage);
        Assert.Equal(DatabaseSchemaStatus.Current, evidence[^1].Status);
    }

    [Fact]
    public async Task TheNewestNativeStepIsMonotoneAndSecondOpenerDoesNotReplayMigration()
    {
        SeedLegacy();
        var observed = new ConcurrentQueue<DatabaseMigrationObservation>();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Open()
        {
            await start.Task;
            using var engine = new SqliteOrchestrationEngine(Database, observed.Enqueue);
        }
        var first = Task.Run(Open);
        var second = Task.Run(Open);
        start.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(15));

        var steps = observed.Where(evt => evt.Stage == DatabaseMigrationStage.Step).ToArray();
        Assert.Equal(new int?[] { 1, 2, 3, 4 }, steps.Select(evt => evt.Current));
        Assert.All(steps, evt => Assert.Equal(4, evt.Total));
        Assert.Equal(DatabaseMigrationStage.Started, observed.First().Stage);
        Assert.Equal(DatabaseMigrationStage.Committed, observed.Last().Stage);
        Assert.Single(observed, evt => evt.Stage == DatabaseMigrationStage.Started);
        Assert.Single(observed, evt => evt.Stage == DatabaseMigrationStage.Committed);
    }

    [Fact]
    public async Task AReadyDesktopDatabaseOpensWhileAnIndependentWriterIsActive()
    {
        SeedLegacy();
        using (var initialized = new SqliteOrchestrationEngine(Database)) { }
        var observed = new ConcurrentQueue<DatabaseMigrationObservation>();
        using var connection = Connect();
        using var writer = connection.BeginTransaction(deferred: false);
        var opening = Task.Run(() =>
        {
            using var reopened = new SqliteOrchestrationEngine(Database, observed.Enqueue);
            return reopened.ReadSetting("missing-fixture-setting");
        });
        var completedWithWriter = false;
        try { completedWithWriter = await Task.WhenAny(opening, Task.Delay(TimeSpan.FromSeconds(3))) == opening; }
        finally { writer.Rollback(); }

        Assert.Null(await opening.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(completedWithWriter, "An already current desktop database must not wait on the writer.");
        Assert.Empty(observed);
    }

    [Theory]
    [InlineData("storage.desktop-initialization")]
    [InlineData("search.visible-transcript-index-v3")]
    [InlineData("storage.inherited-fork-turns-v1")]
    public void ACurrentDesktopDatabaseRepairsAMissingInitializationReceipt(string receipt)
    {
        SeedLegacy();
        using (var initialized = new SqliteOrchestrationEngine(Database)) { }
        using (var connection = Connect())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DELETE FROM app_settings WHERE key = $key;";
            command.Parameters.AddWithValue("$key", receipt);
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        Assert.Equal(DatabaseSchemaStatus.Current, SqliteOrchestrationEngine.ReadSchemaPreflight(Database).Status);

        using var reopened = new SqliteOrchestrationEngine(Database);
        Assert.False(string.IsNullOrWhiteSpace(reopened.ReadSetting(receipt)));
    }

    [Fact]
    public void ACompleteRevisionFourReceiptDoesNotSkipInstallingTheScheduleDeleteJournal()
    {
        string threadId;
        using (var initialized = new SqliteOrchestrationEngine(Database))
        {
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "local-model", "");
            threadId = initialized.CreateThread("fixture-project", "Fixture", "Delete after upgrade", selection).ThreadId;
        }
        using (var connection = Connect())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP TABLE IF EXISTS pending_thread_schedule_delete;";
            command.ExecuteNonQuery();
            // Keep a consistent older receipt; a changed cookie alone must not trigger repair.
            command.CommandText = "PRAGMA schema_version;";
            var priorReceipt = FormattableString.Invariant($"4:{command.ExecuteScalar()}");
            command.CommandText = "UPDATE app_settings SET value = $stamp WHERE key = 'storage.desktop-initialization';";
            command.Parameters.AddWithValue("$stamp", priorReceipt);
            Assert.Equal(1, command.ExecuteNonQuery());
            command.CommandText = "PRAGMA journal_mode;";
            Assert.Equal("wal", command.ExecuteScalar());
        }
        Assert.Equal(DatabaseSchemaStatus.Current, SqliteOrchestrationEngine.ReadSchemaPreflight(Database).Status);
        using (var upgraded = new SqliteOrchestrationEngine(Database))
        {
            using var connection = Connect();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'table' AND name = 'pending_thread_schedule_delete';";
            Assert.Equal(1L, Assert.IsType<long>(command.ExecuteScalar()));
            upgraded.DeleteThread(threadId);
        }
        using (var reopened = new SqliteOrchestrationEngine(Database))
        using (var connection = Connect())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT project_id, intent_id FROM pending_thread_schedule_delete p
                WHERE thread_id = $thread AND NOT EXISTS (SELECT 1 FROM threads t WHERE t.thread_id = p.thread_id);
                """;
            command.Parameters.AddWithValue("$thread", threadId);
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal("fixture-project", reader.GetString(0));
            Assert.True(Guid.TryParseExact(reader.GetString(1), "N", out _));
            Assert.False(reader.Read());
        }
    }

    [Fact]
    public void DesktopDiagnosticMappingWritesStructuredNumbersWithoutSqlPathsOrWorkspaceValues()
    {
        SeedLegacy();
        var logDirectory = Directory.CreateDirectory(Path.Combine(_fixture.FullName, "test-logs"));
        var log = new LocalDiagnosticLog(logDirectory.FullName);
        using var engine = new SqliteOrchestrationEngine(Database, evt =>
            log.Write(evt.DiagnosticCode, value: evt.Current, phase: "database-open"));

        var observed = File.ReadAllLines(Assert.Single(logDirectory.GetFiles("*.log")).FullName);
        var events = observed.Select(line => line[(line.IndexOf(' ') + 1)..]).ToArray();
        Assert.Equal(new[] {
            "database.migration.started phase=database-open",
            "database.migration.step-of-4 phase=database-open value=1",
            "database.migration.step-of-4 phase=database-open value=2",
            "database.migration.step-of-4 phase=database-open value=3",
            "database.migration.step-of-4 phase=database-open value=4",
            "database.migration.committed phase=database-open",
        }, events);
        Assert.DoesNotContain(observed, line => line.Contains("private-fixture-", StringComparison.Ordinal) ||
            line.Contains("CREATE TABLE", StringComparison.Ordinal) || line.Contains("composer_stash", StringComparison.Ordinal));
    }

    [Fact]
    public void AFailedFourthStepHasNoFinishAndCanReportARealCompletionAfterRetry()
    {
        SeedLegacy(duplicateReceipts: true);
        var observed = new List<DatabaseMigrationObservation>();
        var failed = Assert.Throws<SqliteException>(() => new SqliteOrchestrationEngine(Database, observed.Add));
        Assert.Equal(19, failed.SqliteErrorCode);
        Assert.Equal(DatabaseMigrationStage.Failed, observed[^1].Stage);
        Assert.Null(observed[^1].Current);
        Assert.Null(observed[^1].Total);
        Assert.DoesNotContain(observed, evt => evt.Stage == DatabaseMigrationStage.Committed);
        Assert.Equal(4, observed.Last(evt => evt.Stage == DatabaseMigrationStage.Step).Current);
        Assert.Equal(DatabaseSchemaStatus.Pending, SqliteOrchestrationEngine.ReadSchemaPreflight(Database).Status);

        using (var conn = Connect())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE composer_stash SET entry_token = '' WHERE stash_id = 2;";
            cmd.ExecuteNonQuery();
        }
        observed.Clear();
        using (var engine = new SqliteOrchestrationEngine(Database, observed.Add)) { }
        Assert.Equal(DatabaseMigrationStage.Committed, observed[^1].Stage);
        Assert.Null(observed[^1].Current);
        Assert.Null(observed[^1].Total);
        Assert.Equal(DatabaseSchemaStatus.Current, SqliteOrchestrationEngine.ReadSchemaPreflight(Database).Status);
        observed.Clear();
        using var reopened = new SqliteOrchestrationEngine(Database, observed.Add);
        Assert.Empty(observed);
    }

    [Fact]
    public void ObserverFailuresDoNotAffectTheActualCommitOrLegacyData()
    {
        SeedLegacy();
        using (var engine = new SqliteOrchestrationEngine(Database, _ => throw new IOException("fixture"))) { }
        Assert.Equal(DatabaseSchemaStatus.Current, SqliteOrchestrationEngine.ReadSchemaPreflight(Database).Status);
        using var conn = Connect();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT body FROM composer_stash WHERE stash_id = 1;";
        Assert.Equal("private-fixture-data", cmd.ExecuteScalar());
    }

    private void SeedLegacy(bool duplicateReceipts = false)
    {
        using var conn = Connect();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE composer_stash (
                stash_id INTEGER PRIMARY KEY, thread_id TEXT NOT NULL, body TEXT NOT NULL, entry_token TEXT NOT NULL
            );
            INSERT INTO composer_stash VALUES (1, 'legacy', 'private-fixture-data', '11111111111111111111111111111111');
            """;
        cmd.ExecuteNonQuery();
        if (!duplicateReceipts) return;
        cmd.CommandText = """
            INSERT INTO composer_stash VALUES (2, 'legacy', 'private-fixture-other', '11111111111111111111111111111111');
            """;
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection Connect()
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
        conn.Open();
        return conn;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _fixture.Delete(recursive: true);
    }
}
