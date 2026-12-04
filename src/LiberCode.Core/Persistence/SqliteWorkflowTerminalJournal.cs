using LiberCode.Core.Automation;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public enum WorkflowTerminalOutcome { Succeeded = 1, Failed, Cancelled, TimedOut }
public enum WorkflowJournalWrite { Recorded, AlreadyRecorded, Conflict, Invalid }

public sealed record WorkflowTerminalReceipt(Guid WorkflowId, Guid RunId, WorkflowTerminalOutcome Outcome,
    DateTimeOffset CompletedAtUtc);

/// <summary>
/// Local audit receipts for explicitly invoked manual runs. This journal has no pending work,
/// executable definitions, output, or restart path. Opening it cannot run or retry a workflow.
/// </summary>
public sealed class SqliteWorkflowTerminalJournal
{
    public const int MaximumReadCount = 100;
    private readonly string _connectionString;

    public SqliteWorkflowTerminalJournal(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        if (databasePath.StartsWith("//", StringComparison.Ordinal) || databasePath.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("The workflow journal needs a local database path.", nameof(databasePath));
        var path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString();

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS workflow_terminal_receipts (
                run_id TEXT NOT NULL PRIMARY KEY CHECK(length(run_id) = 32),
                workflow_id TEXT NOT NULL CHECK(length(workflow_id) = 32),
                outcome INTEGER NOT NULL CHECK(outcome IN (1, 2, 3, 4)),
                completed_utc_ticks INTEGER NOT NULL CHECK(completed_utc_ticks BETWEEN 1 AND 3155378975999999999)
            );
            CREATE INDEX IF NOT EXISTS workflow_terminal_receipts_recent
                ON workflow_terminal_receipts(workflow_id, completed_utc_ticks DESC, run_id ASC);
            """;
        command.ExecuteNonQuery();
    }

    public WorkflowJournalWrite RecordOnce(Guid workflowId, WorkflowManualRunResult result, DateTimeOffset completedAt)
    {
        ArgumentNullException.ThrowIfNull(result);
        // Import no executable plan, inputs, step IDs, observations or artifacts from the result.
        WorkflowTerminalOutcome? outcome = result.Status switch
        {
            WorkflowManualRunStatus.Succeeded => WorkflowTerminalOutcome.Succeeded,
            WorkflowManualRunStatus.Failed => WorkflowTerminalOutcome.Failed,
            WorkflowManualRunStatus.Cancelled => WorkflowTerminalOutcome.Cancelled,
            WorkflowManualRunStatus.TimedOut => WorkflowTerminalOutcome.TimedOut,
            _ => null
        };
        if (workflowId == Guid.Empty || result.RunId == Guid.Empty || outcome is not { } terminal || completedAt.UtcTicks == 0)
            return WorkflowJournalWrite.Invalid;
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        WorkflowJournalWrite written;
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO workflow_terminal_receipts (run_id, workflow_id, outcome, completed_utc_ticks)
                VALUES ($run, $workflow, $outcome, $at)
                ON CONFLICT (run_id) DO NOTHING;
                """;
            BindIdentity(insert, workflowId, result.RunId);
            insert.Parameters.AddWithValue("$outcome", (int)terminal);
            insert.Parameters.AddWithValue("$at", completedAt.UtcTicks);
            written = insert.ExecuteNonQuery() == 1 ? WorkflowJournalWrite.Recorded
                : Read(connection, transaction, workflowId, result.RunId)?.Outcome == terminal
                    ? WorkflowJournalWrite.AlreadyRecorded : WorkflowJournalWrite.Conflict;
        }
        transaction.Commit();
        return written;
    }

    public WorkflowTerminalReceipt? Read(Guid workflowId, Guid runId)
    {
        if (workflowId == Guid.Empty || runId == Guid.Empty) return null;
        using var connection = Open();
        return Read(connection, null, workflowId, runId);
    }

    public IReadOnlyList<WorkflowTerminalReceipt> ReadRecent(Guid workflowId, int count = 20)
    {
        if (workflowId == Guid.Empty || count <= 0) return [];
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT run_id, workflow_id, outcome, completed_utc_ticks
            FROM workflow_terminal_receipts
            WHERE workflow_id = $workflow
            ORDER BY completed_utc_ticks DESC, run_id ASC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$workflow", workflowId.ToString("N"));
        command.Parameters.AddWithValue("$limit", Math.Min(count, MaximumReadCount));
        using var reader = command.ExecuteReader();
        var results = new List<WorkflowTerminalReceipt>();
        while (reader.Read())
            if (ProjectReceipt(reader) is { } receipt) results.Add(receipt);
        return results.AsReadOnly();
    }

    private static WorkflowTerminalReceipt? Read(SqliteConnection connection, SqliteTransaction? transaction,
        Guid workflowId, Guid runId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT run_id, workflow_id, outcome, completed_utc_ticks
            FROM workflow_terminal_receipts WHERE run_id = $run AND workflow_id = $workflow;
            """;
        BindIdentity(command, workflowId, runId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ProjectReceipt(reader) : null;
    }

    private static void BindIdentity(SqliteCommand command, Guid workflowId, Guid runId)
    {
        command.Parameters.AddWithValue("$run", runId.ToString("N"));
        command.Parameters.AddWithValue("$workflow", workflowId.ToString("N"));
    }

    private static WorkflowTerminalReceipt? ProjectReceipt(SqliteDataReader reader)
    {
        var outcome = (WorkflowTerminalOutcome)reader.GetInt32(2);
        long ticks = reader.GetInt64(3);
        if (!Guid.TryParseExact(reader.GetString(0), "N", out var run) || run == Guid.Empty ||
            !Guid.TryParseExact(reader.GetString(1), "N", out var owner) || owner == Guid.Empty ||
            !Enum.IsDefined(outcome) || ticks <= 0 || ticks > DateTimeOffset.MaxValue.Ticks) return null;
        return new(owner, run, outcome, new DateTimeOffset(ticks, TimeSpan.Zero));
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }
}
