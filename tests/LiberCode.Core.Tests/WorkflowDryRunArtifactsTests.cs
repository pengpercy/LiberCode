using LiberCode.Core.Automation;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorkflowDryRunArtifactsTests
{
    private static readonly WorkflowStepDefinition[] SameGraph =
    [
        new("join", WorkflowStepKind.Step, ["left", "right"]),
        new("right", WorkflowStepKind.Agent),
        new("left", WorkflowStepKind.Ask)
    ];

    [Fact]
    public async Task ParallelRunsNeverShareIdenticalStepOrArtifactIds()
    {
        var one = WorkflowDryRunArtifacts.Create(SameGraph);
        var two = WorkflowDryRunArtifacts.Create(SameGraph);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Collect(one, "preview generated for run one");
        var second = Collect(two, "preview generated for run two");
        release.SetResult();
        var snapshots = await Task.WhenAll(first, second);

        Assert.NotEqual(snapshots[0].RunId, snapshots[1].RunId);
        Assert.Equal(new WorkflowPreviewArtifact("left", "preview", "preview generated for run one"),
            Assert.Single(snapshots[0].Artifacts));
        Assert.Equal(new WorkflowPreviewArtifact("left", "preview", "preview generated for run two"),
            Assert.Single(snapshots[1].Artifacts));
        Assert.Equal(one.RunId, snapshots[0].RunId);
        Assert.Equal(two.RunId, snapshots[1].RunId);
        Assert.Equal(WorkflowArtifactWriteResult.Added, one.TryAddArtifact("right", "preview", "additional run one data"));
        Assert.Single(snapshots[0].Artifacts); // Point-in-time result is not mutated by a later write.
        Assert.Equal(2, one.Snapshot().Artifacts.Count);
        Assert.Single(two.Snapshot().Artifacts);

        async Task<WorkflowArtifactPreview> Collect(WorkflowDryRunArtifacts run, string text)
        {
            await release.Task;
            Assert.Equal(WorkflowArtifactWriteResult.Added, run.TryAddArtifact("left", "preview", text));
            return run.Snapshot();
        }
    }

    [Fact]
    public void ArtifactSnapshotRespectsDeclaredOrRankedPlanWithoutUsingArrivalOrder()
    {
        var declared = WorkflowDryRunArtifacts.Create(SameGraph);
        var ranked = WorkflowDryRunArtifacts.CreateCandidates(SameGraph.Select(step => new WorkflowCandidateStep(step, Rank: 1)).ToArray());
        foreach (var run in new[] { declared, ranked })
        {
            Assert.Equal(WorkflowArtifactWriteResult.Added, run.TryAddArtifact("join", "one", "join fixture"));
            Assert.Equal(WorkflowArtifactWriteResult.Added, run.TryAddArtifact("left", "z", "left / late ID"));
            Assert.Equal(WorkflowArtifactWriteResult.Added, run.TryAddArtifact("right", "one", "right fixture"));
            Assert.Equal(WorkflowArtifactWriteResult.Added, run.TryAddArtifact("left", "a", "left / early ID"));
        }

        var declaredPreview = declared.Snapshot();
        var rankedPreview = ranked.Snapshot();
        Assert.Equal(["right", "left", "join"], declaredPreview.Plan.Steps.Select(step => step.Id));
        Assert.Equal(["left", "right", "join"], rankedPreview.Plan.Steps.Select(step => step.Id));
        Assert.Equal([("right", "one"), ("left", "a"), ("left", "z"), ("join", "one")],
            declaredPreview.Artifacts.Select(artifact => (artifact.StepId, artifact.ArtifactId)));
        Assert.Equal([("left", "a"), ("left", "z"), ("right", "one"), ("join", "one")],
            rankedPreview.Artifacts.Select(artifact => (artifact.StepId, artifact.ArtifactId)));
    }

    [Fact]
    public async Task ConcurrentDuplicateWritesInSameRunNeverReplaceExistingArtifact()
    {
        var run = WorkflowDryRunArtifacts.Create(SameGraph);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Write("first fixture");
        var second = Write("second fixture");
        release.SetResult();

        var results = await Task.WhenAll(first, second);
        Assert.Single(results, result => result == WorkflowArtifactWriteResult.Added);
        Assert.Single(results, result => result == WorkflowArtifactWriteResult.DuplicateArtifact);
        Assert.Equal(results[0] == WorkflowArtifactWriteResult.Added ? "first fixture" : "second fixture",
            Assert.Single(run.Snapshot().Artifacts).Text);

        async Task<WorkflowArtifactWriteResult> Write(string text)
        {
            await release.Task;
            return run.TryAddArtifact("left", "shared", text);
        }
    }

    [Fact]
    public void InvalidOperationsHaveNoPartialArtifactsAndBudgetsArePerRun()
    {
        var invalid = WorkflowDryRunArtifacts.Create([new("cycle", WorkflowStepKind.Step, ["cycle"])]);
        Assert.Equal(WorkflowArtifactWriteResult.InvalidPlan, invalid.TryAddArtifact("cycle", "fixture", "inert"));
        Assert.False(invalid.Snapshot().Plan.IsValid);
        Assert.Empty(invalid.Snapshot().Artifacts);

        var run = WorkflowDryRunArtifacts.Create(SameGraph);
        Assert.Equal(WorkflowArtifactWriteResult.UnknownStep, run.TryAddArtifact("Left", "fixture", "inert"));
        Assert.Equal(WorkflowArtifactWriteResult.InvalidArtifactId, run.TryAddArtifact("left", "../fixture", "inert"));
        Assert.Equal(WorkflowArtifactWriteResult.ArtifactTooLarge,
            run.TryAddArtifact("left", "oversize", new('x', WorkflowDryRunArtifacts.MaximumArtifactCharacters + 1)));
        Assert.Empty(run.Snapshot().Artifacts);

        var text = new string('x', WorkflowDryRunArtifacts.MaximumArtifactCharacters);
        var chunks = WorkflowDryRunArtifacts.MaximumRunCharacters / text.Length;
        for (var i = 0; i < chunks; i++)
            Assert.Equal(WorkflowArtifactWriteResult.Added, run.TryAddArtifact("left", $"chunk-{i}", text));
        Assert.Equal(WorkflowArtifactWriteResult.RunCapacityExceeded, run.TryAddArtifact("right", "over", "x"));
        Assert.Equal(chunks, run.Snapshot().Artifacts.Count);

        var different = WorkflowDryRunArtifacts.Create(SameGraph);
        for (int i = 0; i < WorkflowDryRunArtifacts.MaximumArtifacts; i++)
            Assert.Equal(WorkflowArtifactWriteResult.Added, different.TryAddArtifact("left", $"item-{i}", ""));
        Assert.Equal(WorkflowArtifactWriteResult.RunCapacityExceeded, different.TryAddArtifact("right", "over", ""));
        Assert.Equal(WorkflowDryRunArtifacts.MaximumArtifacts, different.Snapshot().Artifacts.Count);
        Assert.Equal(chunks, run.Snapshot().Artifacts.Count);
    }
}
