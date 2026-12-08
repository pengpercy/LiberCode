using LiberCode.Core.Automation;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorkflowDesktopStoreTests
{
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
        internal SqliteWorkflowDesktopStore Open() => new(Path.Combine(_temp.FullName, "workflows.db"));
        public void Dispose() => _temp.Delete(recursive: true);
    }
}
