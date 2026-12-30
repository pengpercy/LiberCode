using System.Globalization;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record ThreadUiState(
    bool IsPinned, bool IsSettled, bool IsArchived, DateTimeOffset? SnoozedUntil,
    bool AutoSettleEnabled, int? SortIndex, string? Branch, string? WorktreePath)
{
    public DateTimeOffset? SettledAt { get; init; }
    internal DateTimeOffset? PersistableSettledAt => IsSettled || IsArchived ? SettledAt : null;
}

public sealed partial class SqliteOrchestrationEngine : IOrchestrationEngine, IDisposable
{
    // Connection initialization (especially changing journal mode) is not a
    // normal concurrent writer operation. Use a bounded number of process-local
    // gates; SQLite still arbitrates work between processes and outside startup.
    private static readonly Lock[] SchemaInitializationGates = Enumerable.Range(0, 64)
        .Select(_ => new Lock()).ToArray();
    private static readonly StringComparer DatabasePathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly string _connectionString;
    public string DatabasePath { get; }
    public ComposerQueueFiles QueuedFiles { get; }
    private readonly Lock _sync = new();

    public SqliteOrchestrationEngine(string dbPath) : this(dbPath, allowMigration: true, allowCreate: true) { }

    public SqliteOrchestrationEngine(string dbPath, Action<DatabaseMigrationObservation> observeMigration)
        : this(dbPath, allowMigration: true, allowCreate: true, observeMigration) { }

    private SqliteOrchestrationEngine(string dbPath, bool allowMigration, bool allowCreate,
        Action<DatabaseMigrationObservation>? observeMigration = null)
    {
        DatabasePath = Path.GetFullPath(dbPath);
        QueuedFiles = new ComposerQueueFiles(DatabasePath + ".queue-files");
        var dir = Path.GetDirectoryName(DatabasePath);
        if (allowCreate && !string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = allowCreate ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        var index = (uint)DatabasePathComparer.GetHashCode(DatabasePath) % (uint)SchemaInitializationGates.Length;
        lock (SchemaInitializationGates[index])
        {
            var (schema, desktopInitialized) = allowMigration && allowCreate
                ? ReadDesktopInitializationPreflight(DatabasePath)
                : (ReadSchemaPreflight(DatabasePath), false);
            if (!allowMigration || schema.Status == DatabaseSchemaStatus.Unsupported)
            {
                RequireCurrentSchema(schema);
                return;
            }
            if (!allowCreate)
            {
                // A worker can migrate an existing verified legacy DB only, never
                // replace a disappeared database or repair a current one.
                if (schema.Status == DatabaseSchemaStatus.Current) return;
                if (schema.Status != DatabaseSchemaStatus.Pending) RequireCurrentSchema(schema);
            }
            if (desktopInitialized)
                return;
            if (InitializeSchema(legacyWorker: !allowCreate, observeMigration))
                EnsureJournalMode();
        }
    }

    private bool InitializeSchema(bool legacyWorker, Action<DatabaseMigrationObservation>? observeMigration)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        // Own one write reservation for the whole schema upgrade. A failed
        // column/index step must not leave an earlier CREATE or migration receipt behind.
        using var migration = conn.BeginTransaction(deferred: false);
        cmd.Transaction = migration;
        // Another desktop process could have committed after our read-only preflight.
        var schema = CheckSchemaVersion(cmd);
        if (schema.Status != DatabaseSchemaStatus.Pending) RequireCurrentSchema(schema);
        if (legacyWorker)
        {
            if (schema.Status == DatabaseSchemaStatus.Current) return false;
            RequireKnownWorkspace(cmd);
        }
        else if (schema.Status == DatabaseSchemaStatus.Current)
        {
            // Recheck on the same connection and write reservation used for DDL.
            RequireKnownWorkspace(cmd, schema.Version);
        }
        var upgrading = schema.Status == DatabaseSchemaStatus.Pending;
        // Report actual in-transaction work, not preflight guesses or progress
        // on a current database. Observer failures cannot fail or roll back SQLite.
        void Report(DatabaseMigrationObservation observation)
        {
            if (!upgrading || observeMigration is null) return;
            try { observeMigration(observation); }
            catch (Exception) { /* diagnostics must not change persistence behavior */ }
        }

        Report(new(DatabaseMigrationStage.Started));
        try
        {
            ApplySchemaChanges(cmd, upgrading, Report);
            RefreshVisibleSearchIndex(cmd, conn, migration);
            RefreshNativeFileCitationSearchIndex(cmd, conn, migration);
            RestoreInheritedForkTurns(cmd, conn, migration);
            RememberDesktopInitialization(cmd);
            migration.Commit();
        }
        catch
        {
            // The transaction is disposed on this failure path and never
            // reports 4/4 as proof of a committed schema receipt.
            Report(new(DatabaseMigrationStage.Failed));
            throw;
        }

        Report(new(DatabaseMigrationStage.Committed));
        return true;
    }

    private static void ApplySchemaChanges(SqliteCommand cmd, bool upgrading, Action<DatabaseMigrationObservation> report)
    {
        const int total = 4;
        report(new(DatabaseMigrationStage.Step, 1, total)); // base schema
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS threads (
                thread_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                title TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                is_pinned INTEGER NOT NULL DEFAULT 0,
                is_settled INTEGER NOT NULL DEFAULT 0,
                payload_json TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS pending_thread_schedule_delete (
                thread_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                intent_id TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS composer_drafts (
                thread_id TEXT PRIMARY KEY,
                body TEXT NOT NULL,
                reply_turn_id TEXT
            );

            CREATE TABLE IF NOT EXISTS composer_terminal_references (
                thread_id TEXT NOT NULL,
                reference_id TEXT NOT NULL,
                marker TEXT NOT NULL,
                line_start INTEGER NOT NULL,
                line_end INTEGER NOT NULL,
                snapshot TEXT NOT NULL,
                PRIMARY KEY (thread_id, reference_id)
            );

            CREATE TRIGGER IF NOT EXISTS prune_composer_terminal_refs_on_edit
            AFTER UPDATE OF body ON composer_drafts BEGIN
                DELETE FROM composer_terminal_references
                  WHERE thread_id = NEW.thread_id AND instr(NEW.body, marker) = 0;
            END;

            CREATE TRIGGER IF NOT EXISTS prune_composer_terminal_refs_on_clear
            AFTER DELETE ON composer_drafts BEGIN
                DELETE FROM composer_terminal_references WHERE thread_id = OLD.thread_id;
            END;

            CREATE TABLE IF NOT EXISTS composer_review_draft_references (
                thread_id TEXT NOT NULL,
                reference_id TEXT NOT NULL,
                scope_key TEXT NOT NULL,
                marker TEXT NOT NULL,
                relative_path TEXT NOT NULL,
                hunk_header TEXT NOT NULL,
                note TEXT NOT NULL,
                diff TEXT NOT NULL,
                added_leading_space INTEGER NOT NULL CHECK(added_leading_space IN (0, 1)),
                revision INTEGER NOT NULL CHECK(revision > 0),
                PRIMARY KEY (thread_id, reference_id),
                UNIQUE (thread_id, scope_key),
                UNIQUE (thread_id, marker)
            );

            CREATE TRIGGER IF NOT EXISTS prune_composer_review_refs_on_edit
            AFTER UPDATE OF body ON composer_drafts BEGIN
                DELETE FROM composer_review_draft_references
                  WHERE thread_id = NEW.thread_id AND instr(NEW.body, marker) = 0;
            END;

            CREATE TRIGGER IF NOT EXISTS prune_composer_review_refs_on_clear
            AFTER DELETE ON composer_drafts BEGIN
                DELETE FROM composer_review_draft_references WHERE thread_id = OLD.thread_id;
            END;

            CREATE TABLE IF NOT EXISTS sent_review_comments (
                thread_id TEXT NOT NULL, turn_id TEXT NOT NULL, run_id TEXT NOT NULL, prompt_hash TEXT NOT NULL,
                ordinal INTEGER NOT NULL CHECK(ordinal BETWEEN 0 AND 31),
                relative_path TEXT NOT NULL, hunk_header TEXT NOT NULL, note TEXT NOT NULL, diff TEXT NOT NULL,
                PRIMARY KEY (thread_id, turn_id, ordinal)
            );
            CREATE TRIGGER IF NOT EXISTS drop_sent_reviews_on_delete
            AFTER DELETE ON threads BEGIN
                DELETE FROM sent_review_comments WHERE thread_id = OLD.thread_id;
            END;

            CREATE TABLE IF NOT EXISTS new_thread_drafts (
                project_id TEXT PRIMARY KEY,
                body TEXT NOT NULL,
                revision TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS project_composer_drafts (
                project_id TEXT PRIMARY KEY,
                body TEXT NOT NULL,
                revision TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS composer_model_drafts (
                thread_id TEXT PRIMARY KEY,
                base_json TEXT NOT NULL,
                pick_json TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS composer_stash (
                stash_id INTEGER PRIMARY KEY,
                thread_id TEXT NOT NULL,
                body TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_composer_stash_thread ON composer_stash(thread_id, stash_id);

            CREATE TABLE IF NOT EXISTS composer_queue (
                prompt_id TEXT PRIMARY KEY,
                thread_id TEXT NOT NULL,
                queue_order INTEGER NOT NULL,
                claimed INTEGER NOT NULL,
                payload_json TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_composer_queue_thread ON composer_queue(thread_id, queue_order);

            CREATE TABLE IF NOT EXISTS thread_deliveries (
                run_id TEXT PRIMARY KEY,
                payload_json TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_deliveries_by_status
                ON thread_deliveries(json_extract(payload_json, '$.status'));
            CREATE INDEX IF NOT EXISTS idx_deliveries_by_target
                ON thread_deliveries(json_extract(payload_json, '$.threadId'));

            CREATE TABLE IF NOT EXISTS delegated_tasks (
                task_id TEXT PRIMARY KEY,
                parent_id TEXT NOT NULL,
                child_id TEXT,
                payload_json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_delegated_tasks_parent ON delegated_tasks(parent_id);
            CREATE UNIQUE INDEX IF NOT EXISTS idx_delegated_tasks_child ON delegated_tasks(child_id);

            CREATE TABLE IF NOT EXISTS thread_ui_state (
                thread_id TEXT PRIMARY KEY,
                is_pinned INTEGER NOT NULL,
                is_settled INTEGER NOT NULL,
                is_archived INTEGER NOT NULL,
                snoozed_until TEXT,
                auto_settle INTEGER NOT NULL,
                sort_index INTEGER,
                branch TEXT,
                worktree_path TEXT,
                settled_at TEXT
            );

            CREATE TABLE IF NOT EXISTS managed_worktrees (
                workspace_path TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS managed_worktrees_project ON managed_worktrees(project_id);

            CREATE TABLE IF NOT EXISTS app_settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS events (
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                thread_id TEXT NOT NULL,
                event_type TEXT NOT NULL,
                occurred_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_events_thread_seq ON events(thread_id, sequence);
            CREATE INDEX IF NOT EXISTS idx_events_type_time ON events(event_type, occurred_at);

            CREATE VIRTUAL TABLE IF NOT EXISTS threads_fts USING fts5(
                thread_id UNINDEXED,
                title,
                content
            );
            """;
        cmd.ExecuteNonQuery();

        report(new(DatabaseMigrationStage.Step, 2, total)); // feature tables and receipts
        cmd.CommandText = ThreadTagsSchema;
        cmd.ExecuteNonQuery();
        cmd.CommandText = ThreadGoalSchema;
        cmd.ExecuteNonQuery();
        cmd.CommandText = UsageLimitRecoverySchema;
        cmd.ExecuteNonQuery();
        cmd.CommandText = ProviderStartupSchema;
        cmd.ExecuteNonQuery();
        InitializeComposerQueueReceipts(cmd);
        report(new(DatabaseMigrationStage.Step, 3, total)); // additive columns
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('thread_ui_state') WHERE name = 'settled_at';";
        if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            cmd.CommandText = "ALTER TABLE thread_ui_state ADD COLUMN settled_at TEXT;";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('thread_ui_state') WHERE name = 'archived_at';";
        if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            cmd.CommandText = "ALTER TABLE thread_ui_state ADD COLUMN archived_at TEXT;";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = LocalIssueLinkSchema;
        cmd.ExecuteNonQuery();
        cmd.CommandText = SidebarSnoozeClaimSchema;
        cmd.ExecuteNonQuery();
        cmd.CommandText = SidebarArchiveIdentitySchema;
        cmd.ExecuteNonQuery();
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('composer_drafts') WHERE name = 'reply_turn_id';";
        if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            cmd.CommandText = "ALTER TABLE composer_drafts ADD COLUMN reply_turn_id TEXT;";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('composer_drafts') WHERE name = 'attachments_json';";
        if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            cmd.CommandText = "ALTER TABLE composer_drafts ADD COLUMN attachments_json TEXT;";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('project_composer_drafts') WHERE name = 'attachments_json';";
        if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            cmd.CommandText = "ALTER TABLE project_composer_drafts ADD COLUMN attachments_json TEXT;";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('project_composer_drafts') WHERE name = 'draft_id';";
        if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            cmd.CommandText = "ALTER TABLE project_composer_drafts ADD COLUMN draft_id TEXT;";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('project_composer_drafts') WHERE name = 'model_json';";
        if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            cmd.CommandText = "ALTER TABLE project_composer_drafts ADD COLUMN model_json TEXT;";
            cmd.ExecuteNonQuery();
        }
        if (!HasProjectComposerWorkspaceChoiceColumn(cmd))
        {
            cmd.CommandText = "ALTER TABLE project_composer_drafts ADD COLUMN workspace_choice_json TEXT;";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('new_thread_drafts') WHERE name = 'preferences_json';";
        if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            cmd.CommandText = "ALTER TABLE new_thread_drafts ADD COLUMN preferences_json TEXT;";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('new_thread_drafts') WHERE name = 'draft_id';";
        if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            cmd.CommandText = """
                ALTER TABLE new_thread_drafts ADD COLUMN draft_id TEXT;
                UPDATE new_thread_drafts SET draft_id = revision;
                """;
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('composer_stash') WHERE name = 'entry_token';";
        if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            cmd.CommandText = "ALTER TABLE composer_stash ADD COLUMN entry_token TEXT NOT NULL DEFAULT '';";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('composer_stash') WHERE name = 'reply_turn_id';";
        if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            cmd.CommandText = "ALTER TABLE composer_stash ADD COLUMN reply_turn_id TEXT;";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('composer_stash') WHERE name = 'attachments_json';";
        if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            cmd.CommandText = "ALTER TABLE composer_stash ADD COLUMN attachments_json TEXT;";
            cmd.ExecuteNonQuery();
        }
        report(new(DatabaseMigrationStage.Step, 4, total)); // validation, backfill, and schema receipt
        cmd.CommandText = """
            UPDATE composer_stash SET entry_token = lower(hex(randomblob(16))) WHERE entry_token = '';
            CREATE UNIQUE INDEX IF NOT EXISTS idx_composer_stash_token ON composer_stash(entry_token) WHERE entry_token <> '';
            """;
        cmd.ExecuteNonQuery();
        if (upgrading)
        {
            cmd.CommandText = FormattableString.Invariant($"PRAGMA user_version = {CurrentSchemaVersion};");
            cmd.ExecuteNonQuery();
        }
    }

    private void EnsureJournalMode()
    {
        // Repair a crash between committed schema and WAL configuration on next open.
        // Use no-create here even for desktop: removal after the schema check must
        // not recreate an empty database.
        var settings = new SqliteConnectionStringBuilder(_connectionString) { Mode = SqliteOpenMode.ReadWrite };
        using var conn = new SqliteConnection(settings.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        RequireCurrentSchema(CheckSchemaVersion(cmd));
        cmd.CommandText = "PRAGMA journal_mode;";
        if (string.Equals(cmd.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase)) return;
        cmd.CommandText = "PRAGMA journal_mode = WAL;";
        _ = cmd.ExecuteScalar();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    public string? ReadSetting(string key)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Apply a bounded, synchronous setting mutation under the database write lock.
    /// Return null from the transform to refuse the update.</summary>
    public bool TryTransformSetting(string key, Func<string?, string?> transform, int? timeoutSeconds = null)
    {
        using var conn = OpenConnection();
        if (timeoutSeconds is { } timeout) conn.DefaultTimeout = timeout;
        using var transaction = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        var current = cmd.ExecuteScalar() as string;
        if (transform(current) is not { } next) return false;
        if (!string.Equals(current, next, StringComparison.Ordinal))
        {
            cmd.CommandText = """
                INSERT INTO app_settings (key, value) VALUES ($key, $value)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            cmd.Parameters.AddWithValue("$value", next);
            cmd.ExecuteNonQuery();
        }
        transaction.Commit();
        return true;
    }

    public void WriteSetting(string key, string value) => WriteSettings([(key, value)]);

    public void WriteSettings(IEnumerable<(string Key, string Value)> settings)
    {
        using var conn = OpenConnection();
        using var transaction = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO app_settings (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        var key = cmd.Parameters.Add("$key", SqliteType.Text);
        var value = cmd.Parameters.Add("$value", SqliteType.Text);
        foreach (var setting in settings)
        {
            key.Value = setting.Key;
            value.Value = setting.Value;
            cmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public IReadOnlyDictionary<string, string> ReadProjectLocations()
    {
        const string prefix = "project.location:";
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT substr(key, $start), value FROM app_settings WHERE substr(key, 1, $length) = $prefix ORDER BY key;";
        cmd.Parameters.AddWithValue("$start", prefix.Length + 1);
        cmd.Parameters.AddWithValue("$length", prefix.Length);
        cmd.Parameters.AddWithValue("$prefix", prefix);
        using var reader = cmd.ExecuteReader();
        var locations = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read())
            locations.Add(reader.GetString(0), reader.GetString(1));
        return locations;
    }

    public IReadOnlyDictionary<string, ThreadUiState> ReadThreadUiStates()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT thread_id, is_pinned, is_settled, is_archived, snoozed_until,
                   auto_settle, sort_index, branch, worktree_path,
                   CASE WHEN is_settled OR is_archived THEN settled_at END FROM thread_ui_state;
            """;
        using var reader = cmd.ExecuteReader();
        var states = new Dictionary<string, ThreadUiState>(StringComparer.Ordinal);
        while (reader.Read())
        {
            states.Add(reader.GetString(0), new ThreadUiState(
                reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3),
                reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
                reader.GetBoolean(5), reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8))
            {
                // This timestamp is auxiliary: an old unreadable value must not
                // erase the explicit settled state or block other sidebar rows.
                SettledAt = !reader.IsDBNull(9) &&
                    DateTimeOffset.TryParse(reader.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.None, out var settledAt)
                    ? settledAt : null
            });
        }
        return states;
    }

    internal IReadOnlySet<string> ReadActiveThreadSnoozes(DateTimeOffset now)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT thread_id, snoozed_until FROM thread_ui_state WHERE is_archived = 0 AND snoozed_until IS NOT NULL;";
        using var reader = cmd.ExecuteReader();
        var active = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
            if (DateTimeOffset.TryParse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.None, out var deadline) &&
                deadline > now)
                active.Add(reader.GetString(0));
        return active;
    }

    public void WriteThreadUiStates(IEnumerable<KeyValuePair<string, ThreadUiState>> states)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            foreach (var (id, state) in states)
                WriteThreadUiState(conn, tx, id, state);
            tx.Commit();
        }
    }

    private static void WriteThreadUiState(SqliteConnection conn, SqliteTransaction tx, string id, ThreadUiState state)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO thread_ui_state (thread_id, is_pinned, is_settled, is_archived, snoozed_until,
                auto_settle, sort_index, branch, worktree_path, settled_at)
            VALUES ($id, $pinned, $settled, $archived, $snoozed, $auto, $sort, $branch, $worktree, $settledAt)
            ON CONFLICT(thread_id) DO UPDATE SET is_pinned = excluded.is_pinned,
                is_settled = excluded.is_settled, is_archived = excluded.is_archived,
                snoozed_until = excluded.snoozed_until, auto_settle = excluded.auto_settle,
                sort_index = excluded.sort_index, branch = excluded.branch, worktree_path = excluded.worktree_path, settled_at = excluded.settled_at;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$pinned", state.IsPinned);
        cmd.Parameters.AddWithValue("$settled", state.IsSettled);
        cmd.Parameters.AddWithValue("$archived", state.IsArchived);
        cmd.Parameters.AddWithValue("$snoozed", (object?)state.SnoozedUntil?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$auto", state.AutoSettleEnabled);
        cmd.Parameters.AddWithValue("$sort", (object?)state.SortIndex ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$branch", (object?)state.Branch ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$worktree", (object?)state.WorktreePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$settledAt", (object?)state.PersistableSettledAt?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public void RenameThread(string threadId, string title)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            if (LoadThreadInternal(conn, tx, threadId) is not { } current)
                return;
            var record = current with { Title = title };
            UpsertThreadInternal(conn, tx, record, JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ThreadRecord));
            RebuildFtsInternal(conn, tx, record);
            tx.Commit();
        }
    }

    public void DeleteThread(string threadId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            using var tx = conn.BeginTransaction();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO pending_thread_schedule_delete(thread_id, project_id, intent_id)
                SELECT thread_id, project_id, $intent FROM threads WHERE thread_id = $id
                ON CONFLICT(thread_id) DO UPDATE SET project_id = excluded.project_id, intent_id = excluded.intent_id;
                DELETE FROM composer_queue WHERE thread_id = $id;
                DELETE FROM composer_drafts WHERE thread_id = $id;
                DELETE FROM composer_model_drafts WHERE thread_id = $id;
                DELETE FROM composer_stash WHERE thread_id = $id;
                DELETE FROM thread_ui_state WHERE thread_id = $id;
                DELETE FROM threads_fts WHERE thread_id = $id;
                DELETE FROM events WHERE thread_id = $id;
                DELETE FROM threads WHERE thread_id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", threadId);
            cmd.Parameters.AddWithValue("$intent", Guid.NewGuid().ToString("N"));
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
    }

    public void DeleteProject(string projectId) => DeleteProjects([projectId]);

    public void DeleteProjects(IReadOnlyCollection<string> projectIds)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                DELETE FROM thread_deliveries WHERE
                    json_extract(payload_json, '$.senderThreadId') IN (SELECT thread_id FROM threads WHERE project_id = $id)
                    OR json_extract(payload_json, '$.threadId') IN (SELECT thread_id FROM threads WHERE project_id = $id);
                DELETE FROM delegated_tasks WHERE parent_id IN (SELECT thread_id FROM threads WHERE project_id = $id)
                    OR child_id IN (SELECT thread_id FROM threads WHERE project_id = $id);
                DELETE FROM composer_queue WHERE thread_id IN (SELECT thread_id FROM threads WHERE project_id = $id);
                DELETE FROM composer_drafts WHERE thread_id IN (SELECT thread_id FROM threads WHERE project_id = $id);
                DELETE FROM composer_model_drafts WHERE thread_id IN (SELECT thread_id FROM threads WHERE project_id = $id);
                DELETE FROM new_thread_drafts WHERE project_id = $id;
                DELETE FROM project_composer_drafts WHERE project_id = $id;
                DELETE FROM composer_stash WHERE thread_id IN (SELECT thread_id FROM threads WHERE project_id = $id);
                DELETE FROM thread_ui_state WHERE thread_id IN (SELECT thread_id FROM threads WHERE project_id = $id);
                DELETE FROM threads_fts WHERE thread_id IN (SELECT thread_id FROM threads WHERE project_id = $id);
                DELETE FROM events WHERE thread_id IN (SELECT thread_id FROM threads WHERE project_id = $id);
                DELETE FROM threads WHERE project_id = $id;
                DELETE FROM managed_worktrees WHERE project_id = $id;
                DELETE FROM app_settings WHERE key IN ('project.location:' || $id, 'project.icon:' || $id, 'project.settings:' || $id, 'guest.local-project:' || $id, 'project.promoted-from:' || $id);
                DELETE FROM app_settings WHERE substr(key, 1, length($offlinePrScope)) = $offlinePrScope;
                DELETE FROM app_settings WHERE key >= $sidebarGroupDraftScope AND key < $sidebarGroupDraftEnd;
                """;
            var id = cmd.Parameters.Add("$id", SqliteType.Text);
            var offlinePrScope = cmd.Parameters.Add("$offlinePrScope", SqliteType.Text);
            var sidebarGroupDraftScope = cmd.Parameters.Add("$sidebarGroupDraftScope", SqliteType.Text);
            var sidebarGroupDraftEnd = cmd.Parameters.Add("$sidebarGroupDraftEnd", SqliteType.Text);
            foreach (var projectId in projectIds)
            {
                id.Value = projectId;
                var groupDraftPrefix = SidebarGroupDraftPrefix(projectId);
                sidebarGroupDraftScope.Value = groupDraftPrefix;
                sidebarGroupDraftEnd.Value = groupDraftPrefix[..^1] + ";";
                offlinePrScope.Value = OfflinePullRequestScope(projectId);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public Task<IReadOnlyList<ThreadRecord>> SearchAsync(string query, CancellationToken cancellationToken = default) =>
        Task.Run(() => SearchThreads(query), cancellationToken);

    public IReadOnlyList<ThreadRecord> ListThreads()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT payload_json, updated_at, thread_id FROM threads ORDER BY is_pinned DESC, updated_at DESC, thread_id COLLATE BINARY;";
            using var reader = cmd.ExecuteReader();
            var list = new List<ThreadRecord>();
            var unreadable = 0;
            while (reader.Read())
            {
                if (ReadThreadProjection(reader) is { } record)
                    list.Add(record);
                else
                    unreadable++;
            }
            // Workspace startup treats a genuinely empty database differently.
            // Do not hide complete history loss behind that empty-state path.
            if (unreadable > 0 && list.Count == 0)
                throw new InvalidDataException("The workspace contains saved conversations, but none could be read.");
            if (unreadable > 0)
                System.Diagnostics.Trace.TraceWarning("Skipped {0} unreadable workspace conversations; stored data was not modified.", unreadable);
            return list;
        }
    }

    public ThreadRecord? GetThread(string threadId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT payload_json, updated_at FROM threads WHERE thread_id = $id;";
            cmd.Parameters.AddWithValue("$id", threadId);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadThread(reader) : null;
        }
    }

    public IReadOnlyList<ThreadRecord> SearchThreads(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return ListThreads();

        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            var safeToken = query.Replace("\"", "\"\"").Trim();
            // Limit and sort narrow rows first. Count each durable thread once,
            // keeping its earliest matching FTS row as the existing tie-breaker.
            // The JSON payload stays out of the FTS grouping and sorting work.
            cmd.CommandText = """
                WITH top_matches AS MATERIALIZED (
                    SELECT t.rowid AS thread_rowid, t.updated_at, MIN(f.rowid) AS match_rowid
                    FROM threads_fts f
                    JOIN threads t ON t.thread_id = f.thread_id
                    WHERE threads_fts MATCH $q AND json_valid(t.payload_json)
                    GROUP BY t.rowid, t.updated_at
                    ORDER BY t.updated_at DESC, match_rowid
                    LIMIT 50
                )
                SELECT t.payload_json, m.updated_at, t.thread_id
                FROM top_matches m
                JOIN threads t ON t.rowid = m.thread_rowid
                ORDER BY m.updated_at DESC, m.match_rowid;
                """;
            cmd.Parameters.AddWithValue("$q", $"\"{safeToken}\"*");
            using var reader = cmd.ExecuteReader();
            var results = new List<ThreadRecord>();
            while (reader.Read())
            {
                if (ReadThreadProjection(reader) is { } record)
                    results.Add(record);
            }
            return results;
        }
    }

    public ThreadRecord CreateThread(
        string projectId,
        string projectName,
        string title,
        ModelSelection selection,
        RuntimeMode defaultMode = RuntimeMode.Auto)
    {
        var record = NewThreadRecord(projectId, projectName, title, selection, defaultMode, InteractionMode.Default);

        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            var json = JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ThreadRecord);
            UpsertThreadInternal(conn, tx, record, json);
            AppendEventInternal(conn, tx, record.ThreadId, "thread.created", json);
            RebuildFtsInternal(conn, tx, record);
            tx.Commit();
        }
        return record;
    }

    private static ThreadRecord NewThreadRecord(string projectId, string projectName, string title,
        ModelSelection selection, RuntimeMode defaultMode, InteractionMode interaction)
    {
        var id = $"thread:{Guid.NewGuid():N}";
        var monogram = projectName.Length >= 2 ? projectName[..2].ToUpperInvariant() : projectName.ToUpperInvariant();
        return new ThreadRecord(
            ThreadId: id,
            ProjectId: projectId,
            ProjectName: projectName,
            ProjectMonogram: monogram,
            Title: title,
            DeviceLabel: Environment.MachineName,
            Status: ThreadStatus.Idle,
            UpdatedRelative: "刚刚",
            Selection: selection,
            RuntimeMode: defaultMode,
            InteractionMode: interaction,
            IsPinned: false,
            IsSettled: false,
            ParticipatingDrivers: [selection.Driver],
            Turns: []) { LastActivityAt = DateTimeOffset.UtcNow };
    }

    // Tests can exercise sustained writer contention without waiting on the normal SQLite timeout.
    internal int? SettlementCommandTimeoutSeconds { get; init; }

    public ChatTurnRecord AppendTurn(
        string threadId,
        string userPrompt,
        string assistantReply,
        ModelSelection selection,
        IReadOnlyList<TurnActivityItem>? activities = null,
        IReadOnlyList<InlineFileReference>? files = null,
        IReadOnlyList<MessageAttachment>? attachments = null, TurnExecutionInfo? execution = null, TurnWorkLog? workLog = null,
        TurnReplyReference? replyTo = null) =>
        AppendOwnedTurnCore(threadId, userPrompt, assistantReply, selection, activities, files, attachments, execution,
            workLog, replyTo, null);

    public ChatTurnRecord AppendProviderStartupTurn(ProviderStartupReceipt startup, string userPrompt, string assistantReply,
        ModelSelection selection, IReadOnlyList<TurnActivityItem>? activities, IReadOnlyList<MessageAttachment>? attachments,
        TurnExecutionInfo execution, TurnWorkLog workLog, TurnReplyReference? replyTo,
        ReviewSubmissionSnapshot? reviews = null) =>
        AppendOwnedTurnCore(startup.ThreadId, userPrompt, assistantReply, selection, activities, null, attachments,
            execution, workLog, replyTo, startup, reviews);

    private ChatTurnRecord AppendOwnedTurnCore(string threadId, string userPrompt, string assistantReply,
        ModelSelection selection, IReadOnlyList<TurnActivityItem>? activities, IReadOnlyList<InlineFileReference>? files,
        IReadOnlyList<MessageAttachment>? attachments, TurnExecutionInfo? execution, TurnWorkLog? workLog,
        TurnReplyReference? replyTo, ProviderStartupReceipt? startup, ReviewSubmissionSnapshot? reviews = null)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            if (SettlementCommandTimeoutSeconds is { } timeout &&
                execution is { Status: ThreadStatus.Completed, ProviderCompletedAt: not null })
                conn.DefaultTimeout = timeout;
            // Serialize settlement and replay checks across engine instances,
            // not just callers sharing this engine's in-process lock.
            using var tx = conn.BeginTransaction(deferred: false);
            var existing = LoadThreadInternal(conn, tx, threadId)
                ?? throw new KeyNotFoundException($"Thread not found: {threadId}");

            if (execution is { DeliveryRunId: { Length: > 0 } runId } &&
                ThreadMailbox.IsTerminal(execution.Status) &&
                ReadThreadDelivery(conn, tx, runId)?.ThreadId == threadId &&
                existing.Turns.LastOrDefault(turn => turn.Execution is { } saved &&
                    saved.DeliveryRunId == runId && ThreadMailbox.IsTerminal(saved.Status)) is { } settled)
            {
                // The saved turn won settlement already. A loss of the caller's
                // acknowledgement is not permission to append a second reply.
                return settled;
            }

            if (execution is { ApplicationRunId: { Length: > 0 } applicationRun, DeliveryRunId: null, ComposerQueueId: null } &&
                ThreadMailbox.IsTerminal(execution.Status) &&
                existing.Turns.LastOrDefault(turn => !turn.IsInherited &&
                    turn.Execution is { DeliveryRunId: null, ComposerQueueId: null } saved &&
                    saved.ApplicationRunId == applicationRun && ThreadMailbox.IsTerminal(saved.Status)) is { } directSettlement)
            {
                // A direct provider result can be retried after the caller
                // loses acknowledgment, without a mailbox or queue receipt.
                return directSettlement;
            }

            var queueId = execution is not null && ThreadMailbox.IsTerminal(execution.Status) ? execution.ComposerQueueId : null;
            if (queueId is { } promptId)
            {
                var receipt = ReadComposerQueueReceipt(conn, tx, promptId);
                if (receipt?.ThreadId is { } owner && owner != threadId)
                    throw new InvalidOperationException("The queued prompt belongs to a different conversation.");
                if (existing.Turns.LastOrDefault(turn => turn.Execution is { } saved &&
                    saved.ComposerQueueId == promptId && ThreadMailbox.IsTerminal(saved.Status) &&
                    (receipt?.TurnId is not { } savedTurnId || turn.TurnId == savedTurnId)) is { } prior)
                    return prior;
                if (receipt is not null || !OwnsClaimedComposerPrompt(conn, tx, threadId, promptId))
                    throw new InvalidOperationException("The queued prompt is no longer available for settlement.");
            }

            execution = ClaudeChecklistLifecycle.ValidateForAppend(existing, execution, activities);
            if (startup is { } startupReceipt &&
                (execution is null || execution.ApplicationRunId != startupReceipt.RunId ||
                 !ThreadMailbox.IsTerminal(execution.Status) ||
                 startupReceipt.Phase == ProviderStartupPhase.WriteMayHaveStarted || !RetireProviderStartup(conn, tx, startupReceipt)))
                throw new InvalidOperationException("The exact provider startup owner was no longer available for settlement.");

            var turn = new ChatTurnRecord(
                TurnId: $"turn:{Guid.NewGuid():N}",
                UserMessage: userPrompt,
                AssistantMarkdown: assistantReply,
                ProviderLabel: selection.Driver.ToString(),
                ModelLabel: $"{selection.ModelId} · {selection.Effort}",
                WorkedDurationLabel: "",
                Timestamp: DateTime.Now.ToString("HH:mm"),
                Activities: activities ?? [],
                ReferencedFiles: files ?? [],
                Attachments: attachments,
                Execution: execution, WorkLog: workLog, ReplyTo: replyTo);

            var drivers = existing.ParticipatingDrivers.Contains(selection.Driver)
                ? existing.ParticipatingDrivers
                : [.. existing.ParticipatingDrivers, selection.Driver];

            var updated = existing with
            {
                Selection = execution is null ? selection : existing.Selection,
                Status = execution?.Status ?? ThreadStatus.Completed,
                UpdatedRelative = "刚刚",
                LastActivityAt = DateTimeOffset.UtcNow,
                ParticipatingDrivers = drivers,
                Turns = [.. existing.Turns, turn]
            };

            var threadJson = JsonSerializer.Serialize(updated, LiberCodeJsonContext.Default.ThreadRecord);
            var turnJson = JsonSerializer.Serialize(turn, LiberCodeJsonContext.Default.ChatTurnRecord);
            UpsertThreadInternal(conn, tx, updated, threadJson);
            AppendEventInternal(conn, tx, threadId, "turn.completed", turnJson);
            if (reviews is not null) SaveSentReviewComments(conn, tx, existing, turn, reviews);
            SettleDeliveryWithTurn(conn, tx, threadId, execution);
            if (queueId is { } settledPrompt)
                SettleComposerQueueWithTurn(conn, tx, threadId, settledPrompt, turn.TurnId);
            RebuildFtsInternal(conn, tx, updated);
            tx.Commit();
            return turn;
        }
    }

    public ThreadRecord SwitchModel(string threadId, ModelSelection newSelection) =>
        SwitchModelCore(threadId, newSelection, expected: null)
            ?? throw new KeyNotFoundException($"Thread not found: {threadId}");

    public ThreadRecord? TryCommitComposerModel(string threadId, ModelSelection expected, ModelSelection newSelection) =>
        SwitchModelCore(threadId, newSelection, expected);

    private ThreadRecord? SwitchModelCore(string threadId, ModelSelection newSelection, ModelSelection? expected)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            if (LoadThreadInternal(conn, tx, threadId) is not { } existing ||
                expected is not null && existing.Selection != expected)
                return null;
            var updated = SetComposerModelInTransaction(conn, tx, existing, newSelection);
            tx.Commit();
            return updated;
        }
    }

    private ThreadRecord SetComposerModelInTransaction(SqliteConnection conn, SqliteTransaction tx, ThreadRecord existing, ModelSelection newSelection)
    {
        var updated = existing with { Selection = newSelection };
        var threadJson = JsonSerializer.Serialize(updated, LiberCodeJsonContext.Default.ThreadRecord);
        UpsertThreadInternal(conn, tx, updated, threadJson);
        AppendEventInternal(conn, tx, existing.ThreadId, "thread.model_switched", SerializeModelSelection(newSelection));
        using var clearDraft = conn.CreateCommand();
        clearDraft.Transaction = tx;
        clearDraft.CommandText = "DELETE FROM composer_model_drafts WHERE thread_id = $thread;";
        clearDraft.Parameters.AddWithValue("$thread", existing.ThreadId);
        clearDraft.ExecuteNonQuery();
        return updated;
    }

    public ThreadRecord SetRuntimeMode(string threadId, RuntimeMode mode)
        => SetMode(threadId, thread => thread with { RuntimeMode = mode }, "thread.runtime_mode_changed", mode.ToString());

    public ThreadRecord SetInteractionMode(string threadId, InteractionMode mode)
        => SetMode(threadId, thread => thread with { InteractionMode = mode }, "thread.interaction_mode_changed", mode.ToString());

    private ThreadRecord SetMode(string threadId, Func<ThreadRecord, ThreadRecord> change, string eventType, string mode)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            var existing = LoadThreadInternal(conn, tx, threadId)
                ?? throw new KeyNotFoundException($"Thread not found: {threadId}");
            var updated = change(existing);
            var threadJson = JsonSerializer.Serialize(updated, LiberCodeJsonContext.Default.ThreadRecord);
            UpsertThreadInternal(conn, tx, updated, threadJson);
            AppendEventInternal(conn, tx, threadId, eventType, $"\"{mode}\"");
            tx.Commit();
            return updated;
        }
    }

    public ThreadRecord ForkThread(ThreadRecord source, string turnId, string title) => ForkThread(source.ThreadId, title, turnId);

    public ThreadRecord ForkThread(string sourceThreadId, string newTitle, string? throughTurnId = null) =>
        ForkThreadCore(sourceThreadId, newTitle, throughTurnId, null, null, null, out _);

    // Only the explicit selected ordinary local response surface opts into
    // the presentation membership. All other callers keep generic forking.
    public ThreadRecord ForkLocalResponseWithSidebarGroup(ThreadRecord source, string turnId, string title,
        string location, string expectedGroupDocument, out bool grouped) =>
        ForkThreadCore(source.ThreadId, title, turnId, source, location, expectedGroupDocument, out grouped);

    private ThreadRecord ForkThreadCore(string sourceThreadId, string newTitle, string? throughTurnId,
        ThreadRecord? groupSource, string? groupLocation, string? expectedGroupDocument, out bool grouped)
    {
        grouped = false;
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            var source = LoadThreadInternal(conn, tx, sourceThreadId)
                ?? throw new KeyNotFoundException($"Thread not found: {sourceThreadId}");

            var forked = ThreadFork.Create(source, throughTurnId, newTitle);
            var groups = groupSource is not null && groupLocation is not null &&
                expectedGroupDocument is not null && throughTurnId is not null
                ? TryPrepareSidebarResponseForkGroup(conn, tx, source, groupSource, forked,
                    throughTurnId, groupLocation, expectedGroupDocument)
                : null;
            var json = JsonSerializer.Serialize(forked, LiberCodeJsonContext.Default.ThreadRecord);
            UpsertThreadInternal(conn, tx, forked, json);
            AppendEventInternal(conn, tx, forked.ThreadId, "thread.forked", json);
            RebuildFtsInternal(conn, tx, forked);
            if (groups is not null)
                WriteSidebarGroupDraftSetting(conn, tx, SidebarActiveGroupDocument.Key, groups);
            tx.Commit();
            grouped = groups is not null;
            return forked;
        }
    }

    public IReadOnlyList<OrchestrationEvent> GetEvents(string threadId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT sequence, thread_id, event_type, occurred_at, payload_json FROM events WHERE thread_id = $id ORDER BY sequence ASC;";
            cmd.Parameters.AddWithValue("$id", threadId);
            using var reader = cmd.ExecuteReader();
            var list = new List<OrchestrationEvent>();
            while (reader.Read())
            {
                list.Add(new OrchestrationEvent(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    DateTimeOffset.Parse(reader.GetString(3)),
                    reader.GetString(4)));
            }
            return list;
        }
    }

    private static ThreadRecord? LoadThreadInternal(SqliteConnection conn, SqliteTransaction tx, string threadId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT payload_json, updated_at FROM threads WHERE thread_id = $id;";
        cmd.Parameters.AddWithValue("$id", threadId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadThread(reader) : null;
    }

    // Collection projections isolate unreadable rows. Direct reads/writes
    // still use the strict decoder so corruption cannot look like absence.
    private static ThreadRecord? ReadThreadProjection(SqliteDataReader reader)
    {
        try
        {
            return ReadThread(reader) is { Turns: not null } record && record.ThreadId == reader.GetString(2)
                ? record : null;
        }
        catch (JsonException) { return null; }
    }

    private static ThreadRecord? ReadThread(SqliteDataReader reader)
    {
        var thread = JsonSerializer.Deserialize(reader.GetString(0), LiberCodeJsonContext.Default.ThreadRecord);
        // Older records stored the absolute timestamp in the SQLite row only.
        return thread is { LastActivityAt: null, ImportedConversation: null } &&
            DateTimeOffset.TryParse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.None, out var updatedAt)
            ? thread with { LastActivityAt = updatedAt }
            : thread;
    }

    private static void UpsertThreadInternal(SqliteConnection conn, SqliteTransaction tx, ThreadRecord record, string json,
        bool importingHistory = false)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO threads (thread_id, project_id, title, updated_at, is_pinned, is_settled, payload_json)
            VALUES ($id, $pid, $title, $updated, $pinned, $settled, $json)
            ON CONFLICT(thread_id) DO UPDATE SET
                title = excluded.title,
                updated_at = excluded.updated_at,
                is_pinned = excluded.is_pinned,
                is_settled = excluded.is_settled,
                payload_json = excluded.payload_json;
            """;
        cmd.Parameters.AddWithValue("$id", record.ThreadId);
        cmd.Parameters.AddWithValue("$pid", record.ProjectId);
        cmd.Parameters.AddWithValue("$title", record.Title);
        DateTimeOffset? activityAt = importingHistory || record.ImportedConversation is not null
            ? record.LastActivityAt : DateTimeOffset.UtcNow;
        // Empty sorts after known ISO instants in the NOT NULL column. It
        // deliberately does not parse as an activity date on legacy reads.
        cmd.Parameters.AddWithValue("$updated", activityAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? "");
        cmd.Parameters.AddWithValue("$pinned", record.IsPinned ? 1 : 0);
        cmd.Parameters.AddWithValue("$settled", record.IsSettled ? 1 : 0);
        cmd.Parameters.AddWithValue("$json", json);
        cmd.ExecuteNonQuery();
    }

    private static void AppendEventInternal(SqliteConnection conn, SqliteTransaction tx, string threadId, string eventType, string payloadJson)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO events (thread_id, event_type, occurred_at, payload_json) VALUES ($id, $type, $at, $json);";
        cmd.Parameters.AddWithValue("$id", threadId);
        cmd.Parameters.AddWithValue("$type", eventType);
        cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$json", payloadJson);
        cmd.ExecuteNonQuery();
    }

    private static void RebuildFtsInternal(SqliteConnection conn, SqliteTransaction tx, ThreadRecord record)
    {
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM threads_fts WHERE thread_id = $id;";
            del.Parameters.AddWithValue("$id", record.ThreadId);
            del.ExecuteNonQuery();
        }

        using var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = "INSERT INTO threads_fts (thread_id, title, content) VALUES ($id, $title, $content);";
        ins.Parameters.AddWithValue("$id", record.ThreadId);
        ins.Parameters.AddWithValue("$title", record.Title);
        ins.Parameters.AddWithValue("$content", VisibleSearchContent(record));
        ins.ExecuteNonQuery();
    }

    private static string VisibleSearchContent(ThreadRecord record)
    {
        var importedCount = ThreadSearchQuery.ImportedHistoryLength(record);
        var importedInstance = record.ImportedConversation?.InstanceId;
        return string.Join("\n", record.Turns.Select((turn, index) =>
            $"{(turn.Execution?.IsAgentWake == true ? "" : turn.UserMessage)}\n" +
            ThreadSearchQuery.SearchableAssistantText(turn, index < importedCount ? importedInstance : null)));
    }

    public void Dispose() => SqliteConnection.ClearAllPools();
}
