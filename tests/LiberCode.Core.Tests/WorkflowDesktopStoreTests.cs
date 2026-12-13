using LiberCode.Core.Automation;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorkflowDesktopStoreTests
{
    [Fact]
    public void ConditionalDefinitionSaveRejectsAStaleFirstWriterAndExistingWriter()
    {
        using var temp = new LocalFixture();
        var first = temp.Open();
        var second = temp.Open();
        const string original = "one | delay | 1", external = "two | delay | 2", mine = "mine | delay | 0";
        Assert.True(first.TrySaveDefinition(null, original));
        Assert.False(second.TrySaveDefinition(null, mine));
        Assert.Equal(original, second.ReadDefinition());
        Assert.True(second.TrySaveDefinition(original, external));
        Assert.False(first.TrySaveDefinition(original, mine));
        Assert.False(first.TrySaveDefinition(external.ToUpperInvariant(), mine));
        Assert.Equal(external, first.ReadDefinition());
        Assert.Throws<ArgumentException>(() => first.TrySaveDefinition(external, "not a plan"));
        Assert.True(first.TrySaveDefinition(external, mine));
        Assert.Equal(mine, second.ReadDefinition());
        Assert.Empty(second.ReadRecent());
    }

    [Fact]
    public async Task ExecutesAndRestoresFailureAndBlockedSuccessorWithoutRerun()
    {
        using var temp = new LocalFixture();
        var incorrectPlatform = OperatingSystem.IsMacOS() ? "linux" : "macos";
        var definition = $"platform-check | platform | {incorrectPlatform}\nblocked | delay | 0 | platform-check\nindependent | delay | 0";
        var store = temp.Open();
        store.SaveDefinition(definition);
        Assert.True(WorkflowLocalPlan.TryParse(definition, out var plan, out _));
        Assert.Empty(store.ReadRecent());
        var run = store.BeginRun(definition);
        var result = await plan!.RunAsync(run, observation => Assert.True(store.Record(run, observation)), default);
        Assert.Equal(WorkflowManualRunStatus.Failed, result.Status);
        Assert.True(store.Finish(run, result.Status));
        Assert.False(store.Finish(run, WorkflowManualRunStatus.Succeeded));
        Assert.False(store.Record(run, new("blocked", WorkflowStepOutcome.Succeeded)));

        store = temp.Open();
        Assert.Equal(0, store.MarkInterrupted());
        Assert.Equal(definition, store.ReadDefinition());
        var restored = Assert.Single(store.ReadRecent());
        Assert.Equal(run, restored.Id);
        Assert.Equal("Failed", restored.State);
        var rows = WorkflowStepProjection.Project(plan.Definitions, restored.Observations).Steps;
        Assert.Equal(new[] { WorkflowProjectedStatus.Failed, WorkflowProjectedStatus.Blocked, WorkflowProjectedStatus.Succeeded },
            rows.Select(row => row.Status));
    }

    [Fact]
    public async Task CancelsBoundedActionAndRecoversOrphanWithoutRestartingIt()
    {
        using var temp = new LocalFixture();
        const string definition = "first | delay | 0\nlong | delay | 30000 | first\nnever | delay | 0 | long";
        var store = temp.Open();
        var run = store.BeginRun(definition);
        Assert.True(WorkflowLocalPlan.TryParse(definition, out var plan, out _));
        using var cancellation = new CancellationTokenSource();
        var result = await plan!.RunAsync(run, observation =>
        {
            Assert.True(store.Record(run, observation));
            if (observation.StepId == "first") cancellation.Cancel();
        }, cancellation.Token);
        Assert.Equal(WorkflowManualRunStatus.Cancelled, result.Status);
        Assert.True(store.Finish(run, result.Status));

        var old = store.BeginRun(definition);
        Assert.True(store.Record(old, new("first", WorkflowStepOutcome.Succeeded)));
        store = temp.Open();
        Assert.Equal(1, store.MarkInterrupted());
        Assert.Equal(0, store.MarkInterrupted());
        var history = store.ReadRecent();
        Assert.Equal(2, history.Count);
        Assert.Single(history.Single(entry => entry.State == "Interrupted").Observations);
        Assert.False(store.Finish(old, WorkflowManualRunStatus.Succeeded));
    }

    [Fact]
    public void RecentWorkflowHistoryRetainsReadableRunsAndTheirNamedStepsBesideDamagedRows()
    {
        using var temp = new LocalFixture();
        var store = temp.Open();
        const string definition = "check | delay | 0";
        var current = store.BeginRun(definition);
        Assert.True(store.Record(current, new("check", WorkflowStepOutcome.Failed)));
        Assert.True(store.Finish(current, WorkflowManualRunStatus.Failed));

        var legacyId = Guid.ParseExact("ABCDEFABCDEFABCD0123456789ABCDEF", "N");
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = temp.Database, Pooling = false }.ToString());
        connection.Open();
        using var add = connection.CreateCommand();
        add.CommandText = """
            INSERT INTO workflow_runs VALUES ($legacy, $definition, $then, 'Interrupted');
            INSERT INTO workflow_observations VALUES ($legacy, 'check', $outcome);
            WITH RECURSIVE rows(n) AS (VALUES(1) UNION ALL SELECT n + 1 FROM rows WHERE n < 35)
                INSERT INTO workflow_runs
                SELECT 'unreadable-' || n, $definition, 9223372036854770000 - n, 'Failed' FROM rows;
            INSERT INTO workflow_runs VALUES ('ABCDABCDABCDABCDABCDABCDABCDABCD', $definition, 9223372036854775807, 'Failed');
            INSERT INTO workflow_runs VALUES ('BCDEBCDEBCDEBCDEBCDEBCDEBCDEBCDE', $definition, 'not-an-instant', 'Failed');
            """;
        add.Parameters.AddWithValue("$legacy", legacyId.ToString("N").ToUpperInvariant());
        add.Parameters.AddWithValue("$definition", definition);
        add.Parameters.AddWithValue("$then", DateTimeOffset.UnixEpoch.UtcTicks);
        add.Parameters.AddWithValue("$outcome", (int)WorkflowStepOutcome.Succeeded);
        add.ExecuteNonQuery();

        var history = temp.Open().ReadRecent();
        Assert.Equal(new[] { current, legacyId }, history.Select(run => run.Id));
        Assert.Equal("Failed", history[0].State);
        Assert.Equal(new WorkflowStepObservation("check", WorkflowStepOutcome.Failed), Assert.Single(history[0].Observations));
        Assert.Equal("Interrupted", history[1].State);
        Assert.Equal(new WorkflowStepObservation("check", WorkflowStepOutcome.Succeeded), Assert.Single(history[1].Observations));

        using var count = connection.CreateCommand();
        count.CommandText = "SELECT count(*) FROM workflow_runs;";
        Assert.Equal(39L, count.ExecuteScalar());
    }

    [Theory]
    [InlineData("exec | shell | touch /tmp/unexpected")]
    [InlineData("one | delay | 30001")]
    [InlineData("a | delay | 1 | b\nb | delay | 0 | a")]
    [InlineData("a | platform | remotely")]
    public void UnsupportedActionsNeverBecomeExecutable(string text)
    {
        using var temp = new LocalFixture();
        Assert.False(WorkflowLocalPlan.TryParse(text, out _, out _));
        var store = temp.Open();
        Assert.Throws<ArgumentException>(() => store.BeginRun(text));
        Assert.Null(store.ReadDefinition());
        Assert.Empty(store.ReadRecent());
    }

    private sealed class LocalFixture : IDisposable
    {
        private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("workflow-desktop-");
        internal string Database => Path.Combine(_temp.FullName, "workflows.db");
        internal SqliteWorkflowDesktopStore Open() => new(Database);
        public void Dispose() => _temp.Delete(recursive: true);
    }
}
