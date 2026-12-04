using LiberCode.Core.Automation;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorkflowTerminalJournalTests : IDisposable
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.FromHours(8)).AddTicks(17);
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-workflow-terminal-");
    private string Database => Path.Combine(_root.FullName, "outcomes.sqlite");
    private static readonly Guid Workflow = Guid.Parse("80b6e65b-943b-4050-9f58-e64eafbafa35");

    [Theory]
    [InlineData(WorkflowManualRunStatus.Succeeded, WorkflowTerminalOutcome.Succeeded)]
    [InlineData(WorkflowManualRunStatus.Failed, WorkflowTerminalOutcome.Failed)]
    [InlineData(WorkflowManualRunStatus.Cancelled, WorkflowTerminalOutcome.Cancelled)]
    [InlineData(WorkflowManualRunStatus.TimedOut, WorkflowTerminalOutcome.TimedOut)]
    public void TerminalReceiptReopensWithoutReplacingOutcomeOrTimestamp(
        WorkflowManualRunStatus state, WorkflowTerminalOutcome expected)
    {
        var first = new SqliteWorkflowTerminalJournal(Database);
        var run = Result(Guid.NewGuid(), state);
        Assert.Equal(WorkflowJournalWrite.Recorded, first.RecordOnce(Workflow, run, Now));

        var reopened = new SqliteWorkflowTerminalJournal(Database);
        Assert.Equal(WorkflowJournalWrite.AlreadyRecorded, reopened.RecordOnce(Workflow, run, Now.AddMinutes(1)));
        var differentOutcome = state == WorkflowManualRunStatus.Succeeded
            ? WorkflowManualRunStatus.Failed : WorkflowManualRunStatus.Succeeded;
        Assert.Equal(WorkflowJournalWrite.Conflict, reopened.RecordOnce(Workflow, run with { Status = differentOutcome }, Now.AddMinutes(2)));
        Assert.Equal(WorkflowJournalWrite.Conflict, reopened.RecordOnce(Guid.NewGuid(), run, Now.AddMinutes(3)));
        var receipt = Assert.IsType<WorkflowTerminalReceipt>(reopened.Read(Workflow, run.RunId));
        Assert.Equal(new(Workflow, run.RunId, expected, Now.ToUniversalTime()), receipt);
        Assert.Equal(TimeSpan.Zero, receipt.CompletedAtUtc.Offset);
        Assert.Null(reopened.Read(Guid.NewGuid(), run.RunId));
        Assert.Null(reopened.Read(Workflow, Guid.NewGuid()));
        Assert.Equal(receipt, Assert.Single(reopened.ReadRecent(Workflow)));
    }

    [Fact]
    public async Task ManualLocalFixtureWinsOneReceiptAndReopeningDoesNotInvokeIt()
    {
        int calls = 0;
        var runner = new WorkflowManualRunner(new Dictionary<string, WorkflowStepKind> { ["only"] = WorkflowStepKind.Step },
            (_, _) => { calls++; return ValueTask.FromResult(WorkflowLocalStepResult.Succeeded); }, TimeSpan.FromSeconds(1));
        var observed = await runner.RunAsync([new("only", WorkflowStepKind.Step)]);
        Assert.Equal(WorkflowManualRunStatus.Succeeded, observed.Status);

        var owner = new SqliteWorkflowTerminalJournal(Database);
        var second = new SqliteWorkflowTerminalJournal(Database);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var one = Task.Run(async () => { await gate.Task; return owner.RecordOnce(Workflow, observed, Now); });
        var two = Task.Run(async () => { await gate.Task; return second.RecordOnce(Workflow, observed, Now.AddSeconds(1)); });
        gate.SetResult();
        var statuses = await Task.WhenAll(one, two);
        Assert.Contains(WorkflowJournalWrite.Recorded, statuses);
        Assert.Contains(WorkflowJournalWrite.AlreadyRecorded, statuses);

        var after = new SqliteWorkflowTerminalJournal(Database);
        Assert.Equal(observed.RunId, Assert.Single(after.ReadRecent(Workflow)).RunId);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void RejectedOrForgedTerminalCannotCreateAReceiptAndNoPlanPayloadIsStored()
    {
        const string privateMarker = "synthetic-secret-marker-never-stored";
        var owner = new SqliteWorkflowTerminalJournal(Database);
        var run = Result(Guid.NewGuid(), WorkflowManualRunStatus.Cancelled) with
        {
            Plan = new([new(privateMarker, WorkflowStepKind.Ask, [])], []),
            Observations = [new(privateMarker, WorkflowStepOutcome.Cancelled)],
            UnavailableStepIds = [privateMarker]
        };
        Assert.Equal(WorkflowJournalWrite.Invalid, owner.RecordOnce(Workflow, run with { Status = WorkflowManualRunStatus.Rejected }, Now));
        Assert.Equal(WorkflowJournalWrite.Invalid, owner.RecordOnce(Workflow, run with { Status = (WorkflowManualRunStatus)1000 }, Now));
        Assert.Equal(WorkflowJournalWrite.Invalid, owner.RecordOnce(Workflow, run with { RunId = Guid.Empty }, Now));
        Assert.Equal(WorkflowJournalWrite.Invalid, owner.RecordOnce(Guid.Empty, run, Now));
        Assert.Equal(WorkflowJournalWrite.Invalid, owner.RecordOnce(Workflow, run, default));
        Assert.Empty(owner.ReadRecent(Workflow));

        Assert.Equal(WorkflowJournalWrite.Recorded, owner.RecordOnce(Workflow, run, Now));
        Assert.DoesNotContain(privateMarker, System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Database)));
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Database, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        connection.Open();
        using var inspect = connection.CreateCommand();
        inspect.CommandText = "SELECT name FROM pragma_table_info('workflow_terminal_receipts') ORDER BY cid;";
        using var fields = inspect.ExecuteReader();
        var names = new List<string>();
        while (fields.Read()) names.Add(fields.GetString(0));
        Assert.Equal(["run_id", "workflow_id", "outcome", "completed_utc_ticks"], names);
    }

    [Fact]
    public void RecentResultsAreBoundedScopedAndStableAtSameTimestamp()
    {
        var owner = new SqliteWorkflowTerminalJournal(Database);
        var first = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var second = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var older = Guid.NewGuid();
        owner.RecordOnce(Workflow, Result(second, WorkflowManualRunStatus.Failed), Now);
        owner.RecordOnce(Workflow, Result(first, WorkflowManualRunStatus.Cancelled), Now);
        owner.RecordOnce(Workflow, Result(older, WorkflowManualRunStatus.TimedOut), Now.AddMinutes(-1));
        owner.RecordOnce(Guid.NewGuid(), Result(Guid.NewGuid(), WorkflowManualRunStatus.Succeeded), Now.AddMinutes(1));
        Assert.Equal([first, second], owner.ReadRecent(Workflow, 2).Select(record => record.RunId));
        Assert.Empty(owner.ReadRecent(Workflow, 0));
        for (int number = 0; number < SqliteWorkflowTerminalJournal.MaximumReadCount; number++)
            owner.RecordOnce(Workflow, Result(Guid.NewGuid(), WorkflowManualRunStatus.Cancelled), Now.AddMinutes(-2));
        Assert.Equal(SqliteWorkflowTerminalJournal.MaximumReadCount, owner.ReadRecent(Workflow, int.MaxValue).Count);
    }

    private static WorkflowManualRunResult Result(Guid run, WorkflowManualRunStatus status) => new(run, status, new([], []), [], []);
    public void Dispose() => _root.Delete(recursive: true);
}
