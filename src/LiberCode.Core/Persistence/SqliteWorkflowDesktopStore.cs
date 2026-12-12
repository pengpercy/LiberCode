using LiberCode.Core.Automation;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record WorkflowDesktopRun(Guid Id, string State, DateTimeOffset StartedAt, string Definition,
    IReadOnlyList<WorkflowStepObservation> Observations);

/// <summary>One editable local workflow and bounded display of read-only past runs. No enqueue or auto-resume.</summary>
public sealed class SqliteWorkflowDesktopStore
{
    private readonly string _connectionString;
    public SqliteWorkflowDesktopStore(string workflowDatabase)
    {
        if (string.IsNullOrWhiteSpace(workflowDatabase) || workflowDatabase.StartsWith("//", StringComparison.Ordinal)
            || workflowDatabase.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("The workflow database must be local.", nameof(workflowDatabase));
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(workflowDatabase), DefaultTimeout = 5, Pooling = false
        }.ToString();
        Write("""
            CREATE TABLE IF NOT EXISTS workflow_editor (
                id INTEGER PRIMARY KEY CHECK(id=1), definition TEXT NOT NULL CHECK(length(definition)<=16384)
            );
            CREATE TABLE IF NOT EXISTS workflow_runs (
                id TEXT PRIMARY KEY NOT NULL, definition TEXT NOT NULL CHECK(length(definition)<=16384),
                started INTEGER NOT NULL, state TEXT NOT NULL
                  CHECK(state IN ('Running','Succeeded','Failed','Cancelled','TimedOut','Interrupted'))
            );
            CREATE INDEX IF NOT EXISTS workflow_runs_recent ON workflow_runs(started DESC, id);
            CREATE UNIQUE INDEX IF NOT EXISTS workflow_runs_single_active ON workflow_runs(state) WHERE state='Running';
            CREATE TABLE IF NOT EXISTS workflow_observations (
                run_id TEXT NOT NULL REFERENCES workflow_runs(id) ON DELETE CASCADE,
                step_id TEXT NOT NULL, outcome INTEGER NOT NULL CHECK(outcome BETWEEN 0 AND 3),
                PRIMARY KEY(run_id,step_id)
            );
            """);
    }

    public string? ReadDefinition()
    {
        using var connection = Open();
        using var command = Command(connection, "SELECT definition FROM workflow_editor WHERE id=1");
        return command.ExecuteScalar() as string;
    }

    public void SaveDefinition(string definition)
    {
        RequirePlan(definition);
        Write("""
            INSERT INTO workflow_editor(id,definition) VALUES(1,$text)
            ON CONFLICT(id) DO UPDATE SET definition=excluded.definition
            """, ("$text", definition));
    }

    // A missing definition and an existing definition need distinct guards:
    // neither a concurrent first save nor a deleted row may be overwritten.
    public bool TrySaveDefinition(string? baseline, string definition)
    {
        RequirePlan(definition);
        return baseline is null
            ? Write("INSERT INTO workflow_editor(id,definition) VALUES(1,$text) ON CONFLICT(id) DO NOTHING",
                ("$text", definition)) == 1
            : Write("UPDATE workflow_editor SET definition=$text WHERE id=1 AND definition=$baseline",
                ("$text", definition), ("$baseline", baseline)) == 1;
    }

    public Guid BeginRun(string definition)
    {
        RequirePlan(definition);
        var id = Guid.NewGuid();
        Write("INSERT INTO workflow_runs VALUES($id,$text,$at,'Running')",
            ("$id", id.ToString("N")), ("$text", definition), ("$at", DateTimeOffset.UtcNow.UtcTicks));
        return id;
    }

    public bool Record(Guid run, WorkflowStepObservation observation) => Write("""
        INSERT INTO workflow_observations(run_id,step_id,outcome)
        SELECT id,$step,$outcome FROM workflow_runs WHERE id=$id AND state='Running'
        ON CONFLICT(run_id,step_id) DO NOTHING
        """, ("$id", run.ToString("N")), ("$step", observation.StepId), ("$outcome", (int)observation.Outcome)) == 1;

    public bool Finish(Guid run, WorkflowManualRunStatus status)
    {
        if (status is not (WorkflowManualRunStatus.Succeeded or WorkflowManualRunStatus.Failed or
            WorkflowManualRunStatus.Cancelled or WorkflowManualRunStatus.TimedOut)) return false;
        return Write("UPDATE workflow_runs SET state=$state WHERE id=$id AND state='Running'",
            ("$id", run.ToString("N")), ("$state", status.ToString())) == 1;
    }

    public int MarkInterrupted() => Write("UPDATE workflow_runs SET state='Interrupted' WHERE state='Running'");

    public IReadOnlyList<WorkflowDesktopRun> ReadRecent()
    {
        using var connection = Open();
        // Filter unreadable metadata before the cap so it cannot displace
        // good history. Do not repair or remove old rows on a history read.
        using var query = Command(connection, """
            SELECT id,state,started,definition FROM workflow_runs
            WHERE typeof(id) = 'text' AND length(CAST(id AS BLOB)) = 32 AND length(id) = 32
              AND id NOT GLOB '*[^0-9a-fA-F]*'
              AND id <> '00000000000000000000000000000000'
              AND typeof(started) = 'integer' AND started BETWEEN 0 AND $maxTicks
            ORDER BY started DESC,id LIMIT 30
            """, ("$maxTicks", DateTimeOffset.MaxValue.UtcTicks));
        var entries = new List<(string Key, WorkflowDesktopRun Run)>();
        using (var rows = query.ExecuteReader())
        {
            while (rows.Read())
            {
                var key = rows.GetString(0);
                entries.Add((key, new(Guid.ParseExact(key, "N"), rows.GetString(1),
                    new DateTimeOffset(rows.GetInt64(2), TimeSpan.Zero), rows.GetString(3), [])));
            }
        }
        var list = new List<WorkflowDesktopRun>(entries.Count);
        foreach (var (key, run) in entries)
        {
            // The foreign key is case-sensitive; keep the spelling actually
            // stored in an older row rather than normalizing it through Guid.
            using var observations = Command(connection, """
                SELECT step_id,outcome FROM workflow_observations WHERE run_id=$id ORDER BY step_id LIMIT 128
                """, ("$id", key));
            using var rows = observations.ExecuteReader();
            var values = new List<WorkflowStepObservation>();
            while (rows.Read()) values.Add(new(rows.GetString(0), (WorkflowStepOutcome)rows.GetInt32(1)));
            list.Add(run with { Observations = values.AsReadOnly() });
        }
        return list.AsReadOnly();
    }

    private static void RequirePlan(string text)
    {
        if (!WorkflowLocalPlan.TryParse(text, out _, out var error)) throw new ArgumentException(error, nameof(text));
    }

    private int Write(string sql, params (string Name, object Value)[] values)
    {
        using var connection = Open();
        using var command = Command(connection, sql, values);
        return command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            using var command = Command(connection, "PRAGMA foreign_keys=ON");
            command.ExecuteNonQuery();
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object Value)[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
        return command;
    }
}
