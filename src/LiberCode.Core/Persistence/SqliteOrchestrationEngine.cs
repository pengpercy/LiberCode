using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed class SqliteOrchestrationEngine : IOrchestrationEngine, IDisposable
{
    private readonly string _connectionString;
    private readonly Lock _sync = new();

    public SqliteOrchestrationEngine(string dbPath)
    {
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
    }

    private void InitializeSchema()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;

            CREATE TABLE IF NOT EXISTS threads (
                thread_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                title TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                is_pinned INTEGER NOT NULL DEFAULT 0,
                is_settled INTEGER NOT NULL DEFAULT 0,
                payload_json TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS events (
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                thread_id TEXT NOT NULL,
                event_type TEXT NOT NULL,
                occurred_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_events_thread_seq ON events(thread_id, sequence);

            CREATE VIRTUAL TABLE IF NOT EXISTS threads_fts USING fts5(
                thread_id UNINDEXED,
                title,
                content
            );
            """;
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    public IReadOnlyList<ThreadRecord> ListThreads()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT payload_json FROM threads ORDER BY is_pinned DESC, updated_at DESC;";
            using var reader = cmd.ExecuteReader();
            var list = new List<ThreadRecord>();
            while (reader.Read())
            {
                var record = JsonSerializer.Deserialize(reader.GetString(0), LiberCodeJsonContext.Default.ThreadRecord);
                if (record is not null)
                    list.Add(record);
            }
            return list;
        }
    }

    public ThreadRecord? GetThread(string threadId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT payload_json FROM threads WHERE thread_id = $id;";
            cmd.Parameters.AddWithValue("$id", threadId);
            var json = cmd.ExecuteScalar() as string;
            return json is null ? null : JsonSerializer.Deserialize(json, LiberCodeJsonContext.Default.ThreadRecord);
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
            var safeToken = query.Replace("\"", string.Empty).Trim();
            cmd.CommandText = """
                SELECT t.payload_json
                FROM threads_fts f
                JOIN threads t ON t.thread_id = f.thread_id
                WHERE threads_fts MATCH $q
                ORDER BY t.updated_at DESC
                LIMIT 50;
                """;
            cmd.Parameters.AddWithValue("$q", $"\"{safeToken}\"*");
            using var reader = cmd.ExecuteReader();
            var results = new List<ThreadRecord>();
            while (reader.Read())
            {
                var rec = JsonSerializer.Deserialize(reader.GetString(0), LiberCodeJsonContext.Default.ThreadRecord);
                if (rec is not null)
                    results.Add(rec);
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
        var id = $"thread:{Guid.NewGuid():N}";
        var monogram = projectName.Length >= 2 ? projectName[..2].ToUpperInvariant() : projectName.ToUpperInvariant();
        var record = new ThreadRecord(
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
            InteractionMode: InteractionMode.Default,
            IsPinned: false,
            IsSettled: false,
            ParticipatingDrivers: [selection.Driver],
            Turns: []);

        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            var json = JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ThreadRecord);
            UpsertThreadInternal(conn, tx, record, json);
            AppendEventInternal(conn, tx, id, "thread.created", json);
            RebuildFtsInternal(conn, tx, record);
            tx.Commit();
        }
        return record;
    }

    public ChatTurnRecord AppendTurn(
        string threadId,
        string userPrompt,
        string assistantReply,
        ModelSelection selection,
        IReadOnlyList<TurnActivityItem>? activities = null,
        IReadOnlyList<InlineFileReference>? files = null)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            var existing = LoadThreadInternal(conn, tx, threadId)
                ?? throw new KeyNotFoundException($"Thread not found: {threadId}");

            var turn = new ChatTurnRecord(
                TurnId: $"turn:{Guid.NewGuid():N}",
                UserMessage: userPrompt,
                AssistantMarkdown: assistantReply,
                ProviderLabel: selection.Driver.ToString(),
                ModelLabel: $"{selection.ModelId} · {selection.Effort}",
                WorkedDurationLabel: "工作了 18 秒",
                Timestamp: DateTime.Now.ToString("HH:mm"),
                Activities: activities ?? [],
                ReferencedFiles: files ?? []);

            var drivers = existing.ParticipatingDrivers.Contains(selection.Driver)
                ? existing.ParticipatingDrivers
                : [.. existing.ParticipatingDrivers, selection.Driver];

            var updated = existing with
            {
                Selection = selection,
                Status = ThreadStatus.Completed,
                UpdatedRelative = "刚刚",
                ParticipatingDrivers = drivers,
                Turns = [.. existing.Turns, turn]
            };

            var threadJson = JsonSerializer.Serialize(updated, LiberCodeJsonContext.Default.ThreadRecord);
            var turnJson = JsonSerializer.Serialize(turn, LiberCodeJsonContext.Default.ChatTurnRecord);
            UpsertThreadInternal(conn, tx, updated, threadJson);
            AppendEventInternal(conn, tx, threadId, "turn.completed", turnJson);
            RebuildFtsInternal(conn, tx, updated);
            tx.Commit();
            return turn;
        }
    }

    public ThreadRecord SwitchModel(string threadId, ModelSelection newSelection)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            var existing = LoadThreadInternal(conn, tx, threadId)
                ?? throw new KeyNotFoundException($"Thread not found: {threadId}");
            var updated = existing with { Selection = newSelection };
            var threadJson = JsonSerializer.Serialize(updated, LiberCodeJsonContext.Default.ThreadRecord);
            UpsertThreadInternal(conn, tx, updated, threadJson);
            AppendEventInternal(conn, tx, threadId, "thread.model_switched",
                JsonSerializer.Serialize(newSelection, LiberCodeJsonContext.Default.ModelSelection));
            tx.Commit();
            return updated;
        }
    }

    public ThreadRecord SetRuntimeMode(string threadId, RuntimeMode mode)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            var existing = LoadThreadInternal(conn, tx, threadId)
                ?? throw new KeyNotFoundException($"Thread not found: {threadId}");
            var updated = existing with { RuntimeMode = mode };
            var threadJson = JsonSerializer.Serialize(updated, LiberCodeJsonContext.Default.ThreadRecord);
            UpsertThreadInternal(conn, tx, updated, threadJson);
            AppendEventInternal(conn, tx, threadId, "thread.runtime_mode_changed", $"\"{mode}\"");
            tx.Commit();
            return updated;
        }
    }

    public ThreadRecord ForkThread(string sourceThreadId, string newTitle)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            var source = LoadThreadInternal(conn, tx, sourceThreadId)
                ?? throw new KeyNotFoundException($"Thread not found: {sourceThreadId}");

            var forkedId = $"thread:{Guid.NewGuid():N}";
            var forked = source with
            {
                ThreadId = forkedId,
                Title = newTitle,
                UpdatedRelative = "刚刚",
                Status = ThreadStatus.Idle
            };
            var json = JsonSerializer.Serialize(forked, LiberCodeJsonContext.Default.ThreadRecord);
            UpsertThreadInternal(conn, tx, forked, json);
            AppendEventInternal(conn, tx, forkedId, "thread.forked", json);
            RebuildFtsInternal(conn, tx, forked);
            tx.Commit();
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
        cmd.CommandText = "SELECT payload_json FROM threads WHERE thread_id = $id;";
        cmd.Parameters.AddWithValue("$id", threadId);
        var json = cmd.ExecuteScalar() as string;
        return json is null ? null : JsonSerializer.Deserialize(json, LiberCodeJsonContext.Default.ThreadRecord);
    }

    private static void UpsertThreadInternal(SqliteConnection conn, SqliteTransaction tx, ThreadRecord record, string json)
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
        cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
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

        var content = string.Join("\n", record.Turns.Select(t => $"{t.UserMessage}\n{t.AssistantMarkdown}"));
        using var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = "INSERT INTO threads_fts (thread_id, title, content) VALUES ($id, $title, $content);";
        ins.Parameters.AddWithValue("$id", record.ThreadId);
        ins.Parameters.AddWithValue("$title", record.Title);
        ins.Parameters.AddWithValue("$content", content);
        ins.ExecuteNonQuery();
    }

    public void Dispose() => SqliteConnection.ClearAllPools();
}
