using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>
/// Native behavioral mapping of apps/server/src/persistence/Sqlite.test.ts
/// at 15a3ce8d56336fe98a388f7582830cbb60511b99, not the Node worker options, T3
/// schema manifest, or T3 server-home/CLI ownership handshake.
/// </summary>
public sealed class T3ServerSqlitePersistenceTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-t3-sqlite-");
    private string Database => Path.Combine(_fixture.FullName, "legacy.db");
    private readonly ModelSelection _selection = new("fixture", ProviderDriverKind.Codex, "local-model", "");

    [Fact(DisplayName = "T3 SQLite: upgrades an existing database on a read-write connection")]
    public void LegacyWalDatabaseUpgradesThroughProductionAndRemainsWritable()
    {
        SeedLegacy();
        using (var old = Connect())
        {
            Assert.False(HasColumn(old, "composer_drafts", "reply_turn_id"));
            Assert.False(HasColumn(old, "composer_drafts", "attachments_json"));
            Assert.False(HasColumn(old, "thread_ui_state", "settled_at"));
            Assert.False(HasColumn(old, "new_thread_drafts", "preferences_json"));
        }

        string stashToken;
        string writtenThread;
        using (var upgraded = new SqliteOrchestrationEngine(Database))
        {
            AssertLegacyValues(upgraded);
            var entry = Assert.Single(upgraded.ListThreadComposerStash("legacy-thread"));
            Assert.Equal("legacy stash", entry.Preview);
            stashToken = entry.Token;
            Assert.True(Guid.TryParseExact(stashToken, "N", out _));

            // Use a real post-migration production write rather than only checking table metadata.
            writtenThread = upgraded.CreateThread("new-project", "Project", "Conversation", _selection).ThreadId;
            var turn = upgraded.AppendTurn(writtenThread, "question", "answer", _selection);
            upgraded.WriteComposerDraft(writtenThread, "post-upgrade", turn.TurnId);
            Assert.Equal(("post-upgrade", turn.TurnId), upgraded.ReadComposerDraftState(writtenThread));
        }

        using var reopened = new SqliteOrchestrationEngine(Database);
        AssertLegacyValues(reopened);
        Assert.Equal(stashToken, Assert.Single(reopened.ListThreadComposerStash("legacy-thread")).Token);
        Assert.Equal("post-upgrade", reopened.ReadComposerDraft(writtenThread));
        Assert.Equal("answer", Assert.Single(reopened.GetThread(writtenThread)!.Turns).AssistantMarkdown);
        using var connection = Connect();
        Assert.Equal("wal", Value(connection, "PRAGMA journal_mode;"));
        Assert.Equal("ok", Value(connection, "PRAGMA integrity_check;"));
        AssertCurrentColumns(connection);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoConcurrentWritableInitializersShareOneCompletedLegacyUpgrade(bool alternatePath)
    {
        SeedLegacy();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<string> OpenAsync(string path)
        {
            await start.Task;
            using var engine = new SqliteOrchestrationEngine(path);
            AssertLegacyValues(engine);
            return Assert.Single(engine.ListThreadComposerStash("legacy-thread")).Token;
        }

        var sibling = alternatePath ? Path.Combine(_fixture.FullName, ".", Path.GetFileName(Database)) : Database;
        var first = Task.Run(() => OpenAsync(Database));
        var second = Task.Run(() => OpenAsync(sibling));
        start.SetResult();
        var tokens = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(tokens[0], tokens[1]);
        Assert.True(Guid.TryParseExact(tokens[0], "N", out _));

        using var current = Connect();
        AssertCurrentColumns(current);
        Assert.Equal(1L, Value(current, "SELECT COUNT(*) FROM composer_stash;"));
        Assert.Equal("ok", Value(current, "PRAGMA integrity_check;"));
    }

    [Fact]
    public void FailingSchemaStepRollsBackEarlierWritesAndKeepsTheLegacyDatabaseRecoverable()
    {
        SeedLegacy(duplicateTokens: true);

        // A corrupt pre-existing token causes the final unique index migration
        // to fail, after baseline tables and several additive columns already ran.
        var failure = Assert.Throws<SqliteException>(() => new SqliteOrchestrationEngine(Database));
        Assert.Equal(19, failure.SqliteErrorCode);
        Assert.Equal(new(DatabaseSchemaStatus.Pending, 0), SqliteOrchestrationEngine.ReadSchemaPreflight(Database));
        using (var unchanged = Connect())
        {
            Assert.Equal("legacy draft", Value(unchanged, "SELECT body FROM composer_drafts WHERE thread_id='legacy-thread';"));
            Assert.Equal(2L, Value(unchanged, "SELECT COUNT(*) FROM composer_stash WHERE entry_token='321abcde0123456789abcdef01234567';"));
            Assert.False(HasColumn(unchanged, "composer_drafts", "reply_turn_id"));
            Assert.False(HasColumn(unchanged, "new_thread_drafts", "preferences_json"));
            Assert.Equal(0L, Value(unchanged, "SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('events','app_settings');"));
            Assert.Equal("ok", Value(unchanged, "PRAGMA integrity_check;"));

            // Correct only our disposable fixture and demonstrate the real upgrade can be rerun.
            Execute(unchanged, "UPDATE composer_stash SET entry_token='' WHERE stash_id=2;");
        }
        using var repaired = new SqliteOrchestrationEngine(Database);
        AssertLegacyValues(repaired);
        Assert.Equal(2, repaired.ListThreadComposerStash("legacy-thread").Select(item => item.Token).Distinct().Count());
    }

    [Fact(DisplayName = "T3 SQLite current-home behavioral subset: a read-only consumer observes committed data during an active WAL write")]
    public void LocalUsageOpensReadOnlyDuringAnActiveWriteAndDoesNotMigrate()
    {
        using var engine = new SqliteOrchestrationEngine(Database);
        var thread = engine.CreateThread("p", "Fixture", "Conversation", _selection);
        engine.AppendTurn(thread.ThreadId, "input", "output", _selection,
            execution: new(_selection, null, null), workLog: new("", 1250, [], "output"));
        var committed = new LocalUsageSummary(1, 1, 1250);
        Assert.Equal(committed, engine.ReadLocalUsage());

        using var writer = Connect();
        var schema = Value(writer, "PRAGMA schema_version;");
        using (var tx = writer.BeginTransaction(deferred: false))
        {
            Execute(writer, "DELETE FROM events WHERE event_type='turn.completed';", tx);
            Assert.Equal(0L, Value(writer, "SELECT COUNT(*) FROM events WHERE event_type='turn.completed';", tx));
            // This is the production separate read-only connection used by Settings,
            // not a mock or a second writable engine initialization.
            Assert.Equal(committed, engine.ReadLocalUsage());
            Assert.Equal(schema, Value(writer, "PRAGMA schema_version;", tx));
            tx.Rollback();
        }
        Assert.Equal(committed, engine.ReadLocalUsage());
        Assert.Equal(schema, Value(writer, "PRAGMA schema_version;"));
    }

    [Fact]
    public void CurrentOnlyPreflightDoesNotCreateMissingDatabaseOrParentDirectory()
    {
        var missing = Path.Combine(_fixture.FullName, "not-created", "missing.db");
        Assert.Equal(new(DatabaseSchemaStatus.Missing), SqliteOrchestrationEngine.ReadSchemaPreflight(missing));
        Assert.Throws<InvalidOperationException>(() => SqliteOrchestrationEngine.OpenCurrentSchema(missing));
        Assert.False(Directory.Exists(Path.GetDirectoryName(missing)));
    }

    // Behavioral subset of T3 Sqlite.test.ts:108–124. SQLite writer reservation,
    // not T3's CLI/server-home process ownership handshake.
    [Fact]
    public void PendingDatabaseRefusesCurrentOnlyOpenWithoutWritingOrMigrating()
    {
        SeedLegacy();
        using var writer = Connect();
        using (var owned = writer.BeginTransaction(deferred: false))
        {
            Execute(writer, "UPDATE composer_drafts SET body = 'uncommitted';", owned);
            Assert.Equal(new(DatabaseSchemaStatus.Pending, 0), SqliteOrchestrationEngine.ReadSchemaPreflight(Database));
            Assert.Throws<InvalidOperationException>(() => SqliteOrchestrationEngine.OpenCurrentSchema(Database));
            Assert.Equal(0L, Value(writer, "PRAGMA user_version;", owned));
            Assert.Equal(0L, Value(writer, "SELECT COUNT(*) FROM sqlite_schema WHERE name='events';", owned));
            owned.Rollback();
        }

        using var desktop = new SqliteOrchestrationEngine(Database);
        AssertLegacyValues(desktop);
        Assert.Equal(new(DatabaseSchemaStatus.Current, SqliteOrchestrationEngine.CurrentSchemaVersion),
            SqliteOrchestrationEngine.ReadSchemaPreflight(Database));
    }

    // Behavioral subset of T3 Sqlite.test.ts:127–133.
    [Fact]
    public void VersionedDatabaseOpensWithoutSchemaWritesEvenWithAnActiveOwner()
    {
        using var desktop = new SqliteOrchestrationEngine(Database);
        desktop.WriteSetting("fixture", "committed");
        using var writer = Connect();
        using (var owned = writer.BeginTransaction(deferred: false))
        {
            Execute(writer, "UPDATE app_settings SET value='uncommitted' WHERE key='fixture';", owned);
            var initial = Value(writer, "PRAGMA schema_version;", owned);
            using var current = SqliteOrchestrationEngine.OpenCurrentSchema(Database);
            Assert.Equal("committed", current.ReadSetting("fixture"));
            Assert.Equal(initial, Value(writer, "PRAGMA schema_version;", owned));
            owned.Rollback();
        }
        using var currentWriter = SqliteOrchestrationEngine.OpenCurrentSchema(Database);
        currentWriter.WriteSetting("fixture", "still writable");
        Assert.Equal("still writable", desktop.ReadSetting("fixture"));
    }

    [Fact]
    public void FutureReceiptRefusesBothOpenModesWithoutDdlOrJournalChange()
    {
        using (var fixture = Connect())
            Execute(fixture, "CREATE TABLE keep(value TEXT); INSERT INTO keep VALUES ('retained'); PRAGMA user_version=125;");
        var before = File.ReadAllBytes(Database);

        Assert.Equal(new(DatabaseSchemaStatus.Unsupported, 125), SqliteOrchestrationEngine.ReadSchemaPreflight(Database));
        Assert.Throws<InvalidOperationException>(() => SqliteOrchestrationEngine.OpenCurrentSchema(Database));
        Assert.Throws<InvalidOperationException>(() => new SqliteOrchestrationEngine(Database));
        Assert.Equal(before, File.ReadAllBytes(Database));
        using var check = Connect();
        Assert.Equal("retained", Value(check, "SELECT value FROM keep;"));
        Assert.Equal("delete", Value(check, "PRAGMA journal_mode;"));
        Assert.Equal(0L, Value(check, "SELECT COUNT(*) FROM sqlite_schema WHERE name='events';"));
    }

    [Fact]
    public void DesktopRefusesAnUnrelatedDatabaseWithTheSameSchemaNumberWithoutRewritingIt()
    {
        var version = SqliteOrchestrationEngine.CurrentSchemaVersion;
        using (var unrelated = Connect())
            Execute(unrelated, FormattableString.Invariant($"""
                CREATE TABLE unrelated(data TEXT);
                INSERT INTO unrelated VALUES ('preserve');
                PRAGMA user_version={version};
                """));
        var before = File.ReadAllBytes(Database);
        Assert.Equal(new(DatabaseSchemaStatus.Current, version), SqliteOrchestrationEngine.ReadSchemaPreflight(Database));

        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            using var unexpected = new SqliteOrchestrationEngine(Database);
        });
        Assert.Contains(FormattableString.Invariant($"schema receipt {version}"), error.Message);
        Assert.Equal(before, File.ReadAllBytes(Database));
        using var check = Connect();
        Assert.Equal("preserve", Value(check, "SELECT data FROM unrelated;"));
        Assert.Equal("delete", Value(check, "PRAGMA journal_mode;"));
        Assert.Equal(0L, Value(check, "SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('threads','events','app_settings');"));
    }

    [Fact]
    public void RegisteredWorkerCurrentPathMayWriteDataButDoesNotRepairOrRunMigrationSql()
    {
        using (var desktop = new SqliteOrchestrationEngine(Database))
            desktop.WriteSetting("fixture", "before");
        using var connection = Connect();
        Execute(connection, "INSERT INTO composer_stash(thread_id,body,entry_token) VALUES('marker','fixture','');");
        var schema = Value(connection, "PRAGMA schema_version;");

        using (var worker = SqliteOrchestrationEngine.OpenRegisteredWorkerSchema(Database))
        {
            Assert.Equal("before", worker.ReadSetting("fixture"));
            worker.WriteSetting("fixture", "after");
        }
        Assert.Equal(schema, Value(connection, "PRAGMA schema_version;"));
        // The ordinary constructor migrates this row even if IF NOT EXISTS DDL is a no-op.
        Assert.Equal("", Value(connection, "SELECT entry_token FROM composer_stash WHERE thread_id='marker';"));
        Assert.Equal("after", Value(connection, "SELECT value FROM app_settings WHERE key='fixture';"));
    }

    [Fact]
    public void RegisteredWorkerStillUpgradesRecognizedUnversionedWorkspace()
    {
        using (var desktop = new SqliteOrchestrationEngine(Database))
            desktop.WriteSetting("fixture", "preserve");
        using (var legacy = Connect())
            Execute(legacy, "PRAGMA user_version=0; ALTER TABLE composer_drafts DROP COLUMN reply_turn_id;");
        using var worker = SqliteOrchestrationEngine.OpenRegisteredWorkerSchema(Database);
        using var check = Connect();
        Assert.Equal("preserve", worker.ReadSetting("fixture"));
        AssertCurrentColumns(check);
        Assert.Equal((long)SqliteOrchestrationEngine.CurrentSchemaVersion, Value(check, "PRAGMA user_version;"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(99)]
    public void RegisteredWorkerRefusesUnknownWorkspaceWithoutRewritingIt(int version)
    {
        using (var unrelated = Connect())
            Execute(unrelated, FormattableString.Invariant($"CREATE TABLE unrelated(data TEXT); INSERT INTO unrelated VALUES('preserve'); PRAGMA user_version={version};"));
        var before = File.ReadAllBytes(Database);
        Assert.Throws<InvalidOperationException>(() => SqliteOrchestrationEngine.OpenRegisteredWorkerSchema(Database));
        Assert.Equal(before, File.ReadAllBytes(Database));
    }

    private void SeedLegacy(bool duplicateTokens = false)
    {
        using var connection = Connect();
        Execute(connection, """
            PRAGMA journal_mode = WAL;
            CREATE TABLE threads (
                thread_id TEXT PRIMARY KEY, project_id TEXT NOT NULL, title TEXT NOT NULL, updated_at TEXT NOT NULL,
                is_pinned INTEGER NOT NULL DEFAULT 0, is_settled INTEGER NOT NULL DEFAULT 0, payload_json TEXT NOT NULL);
            CREATE TABLE composer_drafts (thread_id TEXT PRIMARY KEY, body TEXT NOT NULL);
            CREATE TABLE project_composer_drafts (project_id TEXT PRIMARY KEY, body TEXT NOT NULL, reply_turn_id TEXT);
            CREATE TABLE new_thread_drafts (project_id TEXT PRIMARY KEY, body TEXT NOT NULL, revision TEXT NOT NULL);
            CREATE TABLE composer_stash (stash_id INTEGER PRIMARY KEY, thread_id TEXT NOT NULL, body TEXT NOT NULL);
            CREATE TABLE thread_ui_state (
                thread_id TEXT PRIMARY KEY, is_pinned INTEGER NOT NULL, is_settled INTEGER NOT NULL, is_archived INTEGER NOT NULL,
                snoozed_until TEXT, auto_settle INTEGER NOT NULL, sort_index INTEGER, branch TEXT, worktree_path TEXT);
            INSERT INTO threads VALUES ('legacy-thread','legacy-project','Legacy conversation','2026-07-01T00:00:00.0000000+00:00',
                1,1,'{"threadId":"legacy-thread","projectId":"legacy-project","title":"Legacy conversation","turns":[]}');
            INSERT INTO composer_drafts VALUES ('legacy-thread','legacy draft');
            INSERT INTO project_composer_drafts VALUES ('legacy-project','legacy project draft',NULL);
            INSERT INTO new_thread_drafts VALUES ('legacy-project','legacy new draft','stable-revision');
            INSERT INTO composer_stash VALUES (1,'legacy-thread','legacy stash');
            INSERT INTO thread_ui_state VALUES ('legacy-thread',1,1,0,NULL,1,7,'legacy-branch',NULL);
            """);
        if (duplicateTokens)
            Execute(connection, """
                ALTER TABLE composer_stash ADD COLUMN entry_token TEXT NOT NULL DEFAULT '321abcde0123456789abcdef01234567';
                INSERT INTO composer_stash(stash_id, thread_id, body) VALUES (2,'legacy-thread','legacy stash two');
                """);
    }

    private static void AssertLegacyValues(SqliteOrchestrationEngine engine)
    {
        var draft = engine.ReadFullComposerDraftState("legacy-thread");
        Assert.NotNull(draft);
        Assert.Equal("legacy draft", draft.Value.Body);
        Assert.Null(draft.Value.ReplyTurnId);
        Assert.Empty(draft.Value.Attachments);
        Assert.Equal(new NewThreadDraftState("legacy new draft", "stable-revision", null, "stable-revision"),
            engine.ReadNewThreadDraft("legacy-project"));
        var state = engine.ReadThreadUiStates()["legacy-thread"];
        Assert.True(state.IsPinned);
        Assert.True(state.IsSettled);
        Assert.Equal(7, state.SortIndex);
        Assert.Equal("legacy-branch", state.Branch);
        Assert.Null(state.SettledAt);
    }

    private static void AssertCurrentColumns(SqliteConnection db)
    {
        foreach (var (table, column) in new[]
        {
            ("thread_ui_state","settled_at"), ("composer_drafts","reply_turn_id"), ("composer_drafts","attachments_json"),
            ("project_composer_drafts","attachments_json"), ("new_thread_drafts","preferences_json"),
            ("composer_stash","entry_token"), ("composer_stash","reply_turn_id"), ("composer_stash","attachments_json")
        }) Assert.True(HasColumn(db, table, column), $"{table}.{column}");
    }

    private static bool HasColumn(SqliteConnection db, string table, string name) =>
        Convert.ToInt64(Value(db, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{name}';"),
            CultureInfo.InvariantCulture) == 1;

    private SqliteConnection Connect()
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Database, Mode = SqliteOpenMode.ReadWriteCreate, Cache = SqliteCacheMode.Private, Pooling = false,
            DefaultTimeout = 2
        }.ToString());
        conn.Open();
        return conn;
    }

    private static object? Value(SqliteConnection conn, string sql, SqliteTransaction? tx = null)
    {
        using var command = conn.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void Execute(SqliteConnection conn, string sql, SqliteTransaction? tx = null)
    {
        using var command = conn.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
