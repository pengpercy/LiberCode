using System.Globalization;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Automation;

public sealed partial class ScheduledTaskService
{
    private sealed class LocalStore
    {
        private const string Fields = """
            task_id, title, prompt, trigger_kind, enabled, interval_ms, time_of_day,
            run_at, last_run_at, next_at, processed_due_at, zone_id, definition_revision,
            weekdays, project_id, provider_id, model_id, provider_driver, destination_thread_id, last_thread_id, last_run_status,
            environment_host, workspace_mode, workspace_base_branch, workspace_checkout, allow_background, allow_linux_background, reasoning_effort
            """;

        private readonly string _connectionString;
        private readonly string _zoneId;
        public string Identity { get; }

        public LocalStore(string databasePath, string zoneId)
        {
            var file = Path.GetFullPath(databasePath);
            Identity = file;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            _connectionString = new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString();
            _zoneId = zoneId;
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS pending_deleted_task_webhooks (
                    task_id TEXT NOT NULL,
                    definition_revision TEXT NOT NULL,
                    PRIMARY KEY(task_id, definition_revision)
                );

                CREATE TABLE IF NOT EXISTS local_scheduled_tasks (
                    task_id TEXT NOT NULL PRIMARY KEY,
                    title TEXT NOT NULL,
                    prompt TEXT NOT NULL,
                    trigger_kind INTEGER NOT NULL CHECK(trigger_kind IN (0, 1, 2)),
                    enabled INTEGER NOT NULL CHECK(enabled IN (0, 1)),
                    interval_ms INTEGER,
                    time_of_day TEXT,
                    run_at TEXT,
                    last_run_at TEXT,
                    next_at TEXT,
                    processed_due_at TEXT,
                    zone_id TEXT NOT NULL,
                    definition_revision TEXT NOT NULL DEFAULT '',
                    weekdays INTEGER, project_id TEXT, provider_id TEXT, model_id TEXT, provider_driver TEXT,
                    destination_thread_id TEXT, last_thread_id TEXT, last_run_status TEXT,
                    environment_host TEXT, workspace_mode TEXT, workspace_base_branch TEXT, workspace_checkout TEXT,
                    allow_background INTEGER CHECK(allow_background IN (0, 1)),
                    allow_linux_background INTEGER CHECK(allow_linux_background IN (0, 1)),
                    reasoning_effort TEXT
                );
                """;
            command.ExecuteNonQuery();

            // Backfill old rows exactly once under a SQLite write reservation.
            // Restart and concurrent constructors preserve the same revision.
            using var migration = connection.BeginTransaction(deferred: false);
            command.Transaction = migration;
            command.CommandText = "SELECT count(*) FROM pragma_table_info('local_scheduled_tasks') WHERE name = 'definition_revision';";
            if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
            {
                command.CommandText = "ALTER TABLE local_scheduled_tasks ADD COLUMN definition_revision TEXT NOT NULL DEFAULT '';";
                command.ExecuteNonQuery();
            }
            command.CommandText = "UPDATE local_scheduled_tasks SET definition_revision = lower(hex(randomblob(16))) WHERE definition_revision = '';";
            command.ExecuteNonQuery();
            foreach (var (name, type) in new (string, string)[]
            {
                ("weekdays", "INTEGER"), ("project_id", "TEXT"), ("provider_id", "TEXT"), ("model_id", "TEXT"),
                ("provider_driver", "TEXT"), ("destination_thread_id", "TEXT"), ("last_thread_id", "TEXT"), ("last_run_status", "TEXT"),
                ("environment_host", "TEXT"), ("workspace_mode", "TEXT"),
                ("workspace_base_branch", "TEXT"), ("workspace_checkout", "TEXT"),
                ("allow_background", "INTEGER CHECK(allow_background IN (0, 1))"),
                ("allow_linux_background", "INTEGER CHECK(allow_linux_background IN (0, 1))"),
                ("reasoning_effort", "TEXT")
            })
            {
                // Both identifiers come exclusively from the migration's fixed list.
                command.CommandText = $"SELECT count(*) FROM pragma_table_info('local_scheduled_tasks') WHERE name = '{name}';";
                if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0) continue;
                command.CommandText = $"ALTER TABLE local_scheduled_tasks ADD COLUMN {name} {type};";
                command.ExecuteNonQuery();
            }
            migration.Commit();
        }

        public ScheduleState? Read(string taskId)
        {
            using var connection = Open();
            return Read(connection, null, taskId);
        }

        public IReadOnlyList<ScheduleState> ReadAll()
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {Fields} FROM local_scheduled_tasks;";
            using var reader = command.ExecuteReader();
            var rows = DecodeMany(reader, out var corrupt);
            if (corrupt > 0)
                System.Diagnostics.Trace.TraceWarning("Skipped {0} unreadable schedule records; stored data was not modified.", corrupt);
            return rows;
        }

        public IReadOnlyList<ScheduleState> ReadDue(DateTimeOffset now, bool fixedOnly = false)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            // Only decode candidate rows. All persisted timestamps use UTC round-trip text.
            command.CommandText = $"""
                SELECT {Fields} FROM local_scheduled_tasks
                WHERE enabled = 1 AND next_at IS NOT NULL AND next_at <= $now
                    AND last_run_status IS NOT 'running'
                    AND ($fixedOnly = 0 OR trigger_kind = $fixed);
                """;
            command.Parameters.AddWithValue("$now", StoreDate(now));
            command.Parameters.AddWithValue("$fixedOnly", fixedOnly);
            command.Parameters.AddWithValue("$fixed", (int)ScheduleTriggerKind.FixedTime);
            using var reader = command.ExecuteReader();
            var rows = DecodeMany(reader, out var corrupt);
            if (corrupt > 0 && !fixedOnly)
                System.Diagnostics.Trace.TraceWarning("Skipped {0} unreadable due schedule records; stored data was not modified.", corrupt);
            return rows;
        }

        private IReadOnlyList<ScheduleState> DecodeMany(SqliteDataReader reader, out int corrupt)
        {
            var rows = new List<ScheduleState>();
            corrupt = 0;
            while (reader.Read())
            {
                try { rows.Add(Decode(reader)); }
                catch (Exception error) when (error is InvalidDataException or InvalidOperationException or
                    FormatException or OverflowException)
                { corrupt++; }
            }
            return rows;
        }

        public int MarkOrphanedRunsInterrupted()
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            // Recovery owns only the last-run marker. It must not requeue consumed occurrences
            // or rewrite definitions; otherwise a provider prompt could be delivered twice.
            command.CommandText = """
                UPDATE local_scheduled_tasks SET last_run_status = 'interrupted'
                WHERE last_run_status = 'running' AND last_run_at IS NOT NULL AND length(last_thread_id) > 0;
                """;
            return command.ExecuteNonQuery();
        }

        public T Mutate<T>(string taskId, Func<ScheduleState?, (ScheduleState? State, T Result)> apply)
        {
            using var connection = Open();
            // Across processes, only one claimant can read and advance a due slot.
            using var tx = connection.BeginTransaction(deferred: false);
            var previous = Read(connection, tx, taskId);
            var (updated, result) = apply(previous);
            if (updated != previous)
            {
                if (updated is null)
                {
                    using var command = connection.CreateCommand();
                    command.Transaction = tx;
                    command.CommandText = "DELETE FROM local_scheduled_tasks WHERE task_id = $id;";
                    command.Parameters.AddWithValue("$id", taskId);
                    command.ExecuteNonQuery();
                }
                else Write(connection, tx, updated);
            }
            tx.Commit();
            return result;
        }

        public void RemoveBoundTasks(string threadId, string projectId)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = 1;
            command.CommandText = """
                INSERT OR IGNORE INTO pending_deleted_task_webhooks(task_id, definition_revision)
                SELECT task_id, definition_revision FROM local_scheduled_tasks
                WHERE destination_thread_id = $thread AND project_id = $project
                    AND coalesce(environment_host, '') = '';
                DELETE FROM local_scheduled_tasks
                WHERE destination_thread_id = $thread AND project_id = $project
                    AND coalesce(environment_host, '') = '';
                """;
            command.Parameters.AddWithValue("$thread", threadId);
            command.Parameters.AddWithValue("$project", projectId);
            command.ExecuteNonQuery();
            transaction.Commit();
        }

        public IReadOnlyList<DeletedScheduleWebhook> ReadDeletedWebhooks()
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandTimeout = 1;
            command.CommandText = "SELECT task_id, definition_revision FROM pending_deleted_task_webhooks ORDER BY task_id LIMIT 64;";
            using var reader = command.ExecuteReader();
            var result = new List<DeletedScheduleWebhook>();
            while (reader.Read()) result.Add(new(reader.GetString(0), reader.GetString(1)));
            return result;
        }

        public void CompleteDeletedWebhook(DeletedScheduleWebhook removed)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandTimeout = 1;
            command.CommandText = """
                DELETE FROM pending_deleted_task_webhooks WHERE task_id = $task AND definition_revision = $version;
                """;
            command.Parameters.AddWithValue("$task", removed.TaskId);
            command.Parameters.AddWithValue("$version", removed.DefinitionVersion);
            command.ExecuteNonQuery();
        }

        private ScheduleState? Read(SqliteConnection connection, SqliteTransaction? tx, string taskId)
        {
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = $"SELECT {Fields} FROM local_scheduled_tasks WHERE task_id = $id;";
            command.Parameters.AddWithValue("$id", taskId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? Decode(reader) : null;
        }

        private ScheduleState Decode(SqliteDataReader reader)
        {
            var record = new ScheduledTaskRecord(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                (ScheduleTriggerKind)reader.GetInt32(3), reader.GetBoolean(4),
                ReadInteger(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), ReadDate(reader, 7), LastRunAt: ReadDate(reader, 8),
                WeekdayMask: reader.IsDBNull(13) ? null : reader.GetInt32(13), ProjectId: ReadText(14), ProviderId: ReadText(15),
                ModelId: ReadText(16), ProviderDriver: ReadText(17), DestinationThreadId: ReadText(18),
                LastThreadId: ReadText(19), LastRunStatus: ReadText(20), EnvironmentHost: ReadText(21),
                WorkspaceMode: ReadText(22), WorkspaceBaseBranch: ReadText(23), WorkspaceCheckout: ReadText(24),
                AllowBackground: !reader.IsDBNull(25) && reader.GetInt64(25) == 1,
                AllowLinuxBackground: !reader.IsDBNull(26) && reader.GetInt64(26) == 1, ReasoningEffort: ReadText(27));
            string? ReadText(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
            long? ReadInteger(int column) => reader.GetValue(column) switch
            {
                DBNull => null,
                long value => value,
                _ => throw new InvalidDataException("Invalid stored schedule integer.")
            };
            try { ValidateLocalDefinition(record); }
            catch (ArgumentException error) { throw new InvalidDataException("Invalid stored schedule definition.", error); }
            if (record.TriggerKind == ScheduleTriggerKind.FixedTime && reader.GetString(11) != _zoneId)
                throw new InvalidDataException("Open the schedule store with the timezone used for its fixed-time schedules.");

            // A disabled legacy row may retain a slot from before it was
            // disabled. It is inert and must not block the rest of the scan.
            var nextAt = record.Enabled ? ReadDate(reader, 9) : null;
            var processedDueAt = ReadDate(reader, 10);
            if ((nextAt is { } next && processedDueAt is { } processed && next <= processed) ||
                (record.TriggerKind == ScheduleTriggerKind.Once &&
                 ((nextAt is not null && nextAt != record.RunAt) || (processedDueAt is not null && processedDueAt != record.RunAt))))
                throw new InvalidDataException("Invalid stored schedule due state.");
            if (!Guid.TryParseExact(reader.GetString(12), "N", out var revision) || revision == Guid.Empty)
                throw new InvalidDataException("Invalid stored schedule definition revision.");
            return new(record, nextAt, processedDueAt, DefinitionRevision: revision);
        }

        private void Write(SqliteConnection connection, SqliteTransaction tx, ScheduleState state)
        {
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = $"""
                INSERT INTO local_scheduled_tasks ({Fields})
                VALUES ($id, $title, $prompt, $kind, $enabled, $interval, $time, $run, $last, $next, $processed, $zone, $revision,
                        $days, $project, $provider, $model, $driver, $destination, $lastThread, $runStatus,
                        $environment, $workspaceMode, $workspaceBaseBranch, $workspaceCheckout, $allowBackground, $allowLinuxBackground, $reasoningEffort)
                ON CONFLICT(task_id) DO UPDATE SET title = excluded.title, prompt = excluded.prompt, trigger_kind = excluded.trigger_kind,
                    enabled = excluded.enabled, interval_ms = excluded.interval_ms, time_of_day = excluded.time_of_day,
                    run_at = excluded.run_at, last_run_at = excluded.last_run_at, next_at = excluded.next_at,
                    processed_due_at = excluded.processed_due_at, zone_id = excluded.zone_id,
                    definition_revision = excluded.definition_revision,
                    weekdays = excluded.weekdays, project_id = excluded.project_id, provider_id = excluded.provider_id,
                    model_id = excluded.model_id, provider_driver = excluded.provider_driver,
                    destination_thread_id = excluded.destination_thread_id, last_thread_id = excluded.last_thread_id,
                    last_run_status = excluded.last_run_status, environment_host = excluded.environment_host,
                    workspace_mode = excluded.workspace_mode, workspace_base_branch = excluded.workspace_base_branch,
                    workspace_checkout = excluded.workspace_checkout, allow_background = excluded.allow_background,
                    allow_linux_background = excluded.allow_linux_background, reasoning_effort = excluded.reasoning_effort;
                """;
            var record = state.Record;
            command.Parameters.AddWithValue("$id", record.TaskId);
            command.Parameters.AddWithValue("$title", record.Title);
            command.Parameters.AddWithValue("$prompt", record.Prompt);
            command.Parameters.AddWithValue("$kind", (int)record.TriggerKind);
            command.Parameters.AddWithValue("$enabled", record.Enabled ? 1 : 0);
            command.Parameters.AddWithValue("$interval", (object?)record.IntervalMs ?? DBNull.Value);
            command.Parameters.AddWithValue("$time", (object?)record.TimeOfDay ?? DBNull.Value);
            command.Parameters.AddWithValue("$run", StoreDate(record.RunAt));
            command.Parameters.AddWithValue("$last", StoreDate(record.LastRunAt));
            command.Parameters.AddWithValue("$next", StoreDate(state.NextAt));
            command.Parameters.AddWithValue("$processed", StoreDate(state.ProcessedDueAt));
            command.Parameters.AddWithValue("$zone", _zoneId);
            if (state.DefinitionRevision == Guid.Empty)
                throw new InvalidDataException("A stored schedule requires a definition revision.");
            command.Parameters.AddWithValue("$revision", state.DefinitionRevision.ToString("N"));
            command.Parameters.AddWithValue("$days", (object?)record.WeekdayMask ?? DBNull.Value);
            command.Parameters.AddWithValue("$project", (object?)record.ProjectId ?? DBNull.Value);
            command.Parameters.AddWithValue("$provider", (object?)record.ProviderId ?? DBNull.Value);
            command.Parameters.AddWithValue("$model", (object?)record.ModelId ?? DBNull.Value);
            command.Parameters.AddWithValue("$driver", (object?)record.ProviderDriver ?? DBNull.Value);
            command.Parameters.AddWithValue("$destination", (object?)record.DestinationThreadId ?? DBNull.Value);
            command.Parameters.AddWithValue("$lastThread", (object?)record.LastThreadId ?? DBNull.Value);
            command.Parameters.AddWithValue("$runStatus", (object?)record.LastRunStatus ?? DBNull.Value);
            command.Parameters.AddWithValue("$environment", (object?)record.EnvironmentHost ?? DBNull.Value);
            command.Parameters.AddWithValue("$workspaceMode", (object?)record.WorkspaceMode ?? DBNull.Value);
            command.Parameters.AddWithValue("$workspaceBaseBranch", (object?)record.WorkspaceBaseBranch ?? DBNull.Value);
            command.Parameters.AddWithValue("$workspaceCheckout", (object?)record.WorkspaceCheckout ?? DBNull.Value);
            command.Parameters.AddWithValue("$allowBackground", record.AllowBackground ? 1 : 0);
            command.Parameters.AddWithValue("$allowLinuxBackground", record.AllowLinuxBackground ? 1 : 0);
            command.Parameters.AddWithValue("$reasoningEffort", (object?)record.ReasoningEffort ?? DBNull.Value);
            command.ExecuteNonQuery();
        }

        private static object StoreDate(DateTimeOffset? date) =>
            (object?)date?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value;

        private static DateTimeOffset? ReadDate(SqliteDataReader reader, int column) =>
            reader.IsDBNull(column) ? null :
            DateTimeOffset.TryParseExact(reader.GetString(column), "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date.ToUniversalTime() : throw new InvalidDataException("Invalid stored schedule timestamp.");

        private SqliteConnection Open()
        {
            var connection = new SqliteConnection(_connectionString);
            try { connection.Open(); return connection; }
            catch { connection.Dispose(); throw; }
        }
    }
}
