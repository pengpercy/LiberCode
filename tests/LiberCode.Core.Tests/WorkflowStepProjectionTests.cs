using LiberCode.Core.Automation;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorkflowStepProjectionTests
{
    private static readonly WorkflowStepDefinition[] Graph =
    [
        new("join", WorkflowStepKind.Step, ["broken", "right"]),
        new("prepare", WorkflowStepKind.Step),
        new("broken", WorkflowStepKind.Agent, ["prepare"]),
        new("right", WorkflowStepKind.Ask, ["prepare"]),
        new("tail", WorkflowStepKind.Step, ["join"]),
        new("parallel", WorkflowStepKind.Sleep)
    ];

    [Theory]
    [InlineData(WorkflowStepOutcome.Failed, WorkflowProjectedStatus.Failed)]
    [InlineData(WorkflowStepOutcome.Cancelled, WorkflowProjectedStatus.Cancelled)]
    [InlineData(WorkflowStepOutcome.TimedOut, WorkflowProjectedStatus.TimedOut)]
    public void UnsuccessfulTerminalStepBlocksOnlyDescendantsAndReadyBranchesStayEligible(
        WorkflowStepOutcome outcome, WorkflowProjectedStatus terminal)
    {
        var result = WorkflowStepProjection.Project(Graph,
            [new("broken", outcome), new("prepare", WorkflowStepOutcome.Succeeded)]);
        Assert.True(result.IsValid);
        Assert.Equal(["prepare", "broken", "right", "join", "tail", "parallel"], result.Steps.Select(step => step.Id));
        var steps = result.Steps.ToDictionary(step => step.Id);
        Assert.Equal(terminal, steps["broken"].Status);
        Assert.Equal(WorkflowProjectedStatus.Succeeded, steps["prepare"].Status);
        Assert.Equal(WorkflowProjectedStatus.Ready, steps["right"].Status);
        Assert.Equal(WorkflowProjectedStatus.Ready, steps["parallel"].Status);
        Assert.Equal(WorkflowProjectedStatus.Blocked, steps["join"].Status);
        Assert.Equal(["broken"], steps["join"].BlockedBy);
        Assert.Equal(WorkflowProjectedStatus.Blocked, steps["tail"].Status);
        Assert.Equal(["join"], steps["tail"].BlockedBy);
    }

    [Fact]
    public void JoinPreservesDistinctTerminalCausesAndTheirDependencyOrder()
    {
        var result = WorkflowStepProjection.Project(Graph, [
            new("right", WorkflowStepOutcome.TimedOut),
            new("broken", WorkflowStepOutcome.Cancelled),
            new("prepare", WorkflowStepOutcome.Succeeded)
        ]);

        Assert.True(result.IsValid);
        var steps = result.Steps.ToDictionary(step => step.Id);
        Assert.Equal(WorkflowProjectedStatus.Cancelled, steps["broken"].Status);
        Assert.Equal(WorkflowProjectedStatus.TimedOut, steps["right"].Status);
        Assert.Equal(WorkflowProjectedStatus.Blocked, steps["join"].Status);
        Assert.Equal(["broken", "right"], steps["join"].BlockedBy);
        Assert.Equal(WorkflowProjectedStatus.Blocked, steps["tail"].Status);
        Assert.Equal(["join"], steps["tail"].BlockedBy);
        Assert.Equal(WorkflowProjectedStatus.Ready, steps["parallel"].Status);
        Assert.Empty(steps["parallel"].BlockedBy);
    }

    [Theory]
    [InlineData(WorkflowStepOutcome.Cancelled)]
    [InlineData(WorkflowStepOutcome.TimedOut)]
    public void NewTerminalOutcomesCannotBypassPrerequisitesOrOverwriteAnObservation(WorkflowStepOutcome outcome)
    {
        var unmet = WorkflowStepProjection.Project(Graph, [new("broken", outcome)]);
        Assert.False(unmet.IsValid);
        Assert.Equal(new WorkflowObservationError(WorkflowObservationProblem.UnmetDependency, "broken"), unmet.ObservationError);
        Assert.Empty(unmet.Steps);

        var duplicate = WorkflowStepProjection.Project(Graph,
            [new("prepare", WorkflowStepOutcome.Succeeded), new("prepare", outcome)]);
        Assert.False(duplicate.IsValid);
        Assert.Equal(new WorkflowObservationError(WorkflowObservationProblem.DuplicateStep, "prepare"), duplicate.ObservationError);
        Assert.Empty(duplicate.Steps);
    }

    [Fact]
    public void PendingBranchesWaitWithoutBeingLabelledAsFailed()
    {
        var initial = WorkflowStepProjection.Project(Graph, []);
        Assert.True(initial.IsValid);
        Assert.Equal(["prepare", "parallel"], initial.Steps.Where(step => step.Status == WorkflowProjectedStatus.Ready).Select(step => step.Id));
        Assert.All(initial.Steps, step => Assert.Empty(step.BlockedBy));
        Assert.Equal(4, initial.Steps.Count(step => step.Status == WorkflowProjectedStatus.Waiting));

        var observed = WorkflowStepProjection.Project(Graph, [
            new("right", WorkflowStepOutcome.Succeeded),
            new("prepare", WorkflowStepOutcome.Succeeded),
            new("broken", WorkflowStepOutcome.Succeeded)
        ]);
        Assert.True(observed.IsValid);
        Assert.Equal(WorkflowProjectedStatus.Ready, Assert.Single(observed.Steps, step => step.Id == "join").Status);
        Assert.Equal(WorkflowProjectedStatus.Waiting, Assert.Single(observed.Steps, step => step.Id == "tail").Status);
    }

    [Fact]
    public void InvalidGraphAndInvalidObservationsNeverReturnPartialState()
    {
        var invalidGraph = WorkflowStepProjection.Project([new("loop", WorkflowStepKind.Step, ["loop"])], []);
        Assert.False(invalidGraph.IsValid);
        Assert.Equal(WorkflowPlanProblemCode.SelfDependency, Assert.Single(invalidGraph.PlanProblems).Code);
        Assert.Empty(invalidGraph.Steps);

        Check([new("missing", WorkflowStepOutcome.Failed)], WorkflowObservationProblem.UnknownStep);
        Check([new("prepare", (WorkflowStepOutcome)999)], WorkflowObservationProblem.InvalidOutcome);
        Check([new("prepare", WorkflowStepOutcome.Failed), new("prepare", WorkflowStepOutcome.Succeeded)],
            WorkflowObservationProblem.DuplicateStep);
        Check([new("broken", WorkflowStepOutcome.Succeeded)], WorkflowObservationProblem.UnmetDependency);
        Check([new("prepare", WorkflowStepOutcome.Failed), new("right", WorkflowStepOutcome.Failed)],
            WorkflowObservationProblem.UnmetDependency);
        Check(Enumerable.Repeat(new WorkflowStepObservation("prepare", WorkflowStepOutcome.Failed),
            WorkflowDryRun.MaximumSteps + 1).ToArray(), WorkflowObservationProblem.TooMany);

        static void Check(IReadOnlyList<WorkflowStepObservation> observations, WorkflowObservationProblem expected)
        {
            var result = WorkflowStepProjection.Project(Graph, observations);
            Assert.False(result.IsValid);
            Assert.Empty(result.Steps);
            Assert.Equal(expected, result.ObservationError?.Code);
        }
    }
}
