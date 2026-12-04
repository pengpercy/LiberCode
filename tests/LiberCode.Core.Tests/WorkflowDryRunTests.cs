using LiberCode.Core.Automation;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorkflowDryRunTests
{
    [Fact]
    public void DryRunUsesDeclarationOrderAmongReadyStepsAndCopiesInputDependencies()
    {
        string[] dependencies = ["prepare"];
        WorkflowStepDefinition[] fixture =
        [
            new("review", WorkflowStepKind.Agent, dependencies),
            new("prepare", WorkflowStepKind.Step),
            new("ask", WorkflowStepKind.Ask, ["review"]),
            new("pause", WorkflowStepKind.Sleep),
            new("final", WorkflowStepKind.Step, ["ask", "pause"])
        ];

        var first = WorkflowDryRun.Validate(fixture);
        var second = WorkflowDryRun.Validate(fixture);
        Assert.True(first.IsValid);
        Assert.Empty(first.Problems);
        Assert.Equal(["prepare", "review", "ask", "pause", "final"], first.Steps.Select(step => step.Id));
        Assert.Equal(first.Steps.Select(step => step.Id), second.Steps.Select(step => step.Id));
        Assert.Equal(WorkflowStepKind.Agent, first.Steps[1].Kind);
        Assert.Equal(WorkflowStepKind.Ask, first.Steps[2].Kind);
        dependencies[0] = "would-be-late-change";
        Assert.Equal(["prepare"], first.Steps[1].DependsOn);
        Assert.Equal(["ask", "pause"], first.Steps[^1].DependsOn);
        Assert.False(WorkflowDryRun.Validate(fixture).IsValid);
    }

    [Fact]
    public void StructuralErrorsAreStableAndNeverReturnAPartialPlan()
    {
        var result = WorkflowDryRun.Validate([
            new("ok", WorkflowStepKind.Step),
            new("ok", WorkflowStepKind.Wait),
            new("onEnd", WorkflowStepKind.Step),
            new("@pool:busy", WorkflowStepKind.Queue),
            new("contains blanks", WorkflowStepKind.Step),
            new("wrong-kind", (WorkflowStepKind)999),
            new("next", WorkflowStepKind.Ask, ["ok", "absent", "ok", "next"])
        ]);
        Assert.False(result.IsValid);
        Assert.Empty(result.Steps);
        Assert.Equal([
            WorkflowPlanProblemCode.DuplicateStepId,
            WorkflowPlanProblemCode.ReservedStepId,
            WorkflowPlanProblemCode.ReservedStepId,
            WorkflowPlanProblemCode.InvalidStepId,
            WorkflowPlanProblemCode.InvalidStepKind,
            WorkflowPlanProblemCode.MissingDependency,
            WorkflowPlanProblemCode.DuplicateDependency,
            WorkflowPlanProblemCode.SelfDependency
        ], result.Problems.Select(problem => problem.Code));
        var missing = Assert.Single(result.Problems.Where(problem => problem.Code == WorkflowPlanProblemCode.MissingDependency));
        Assert.Equal("next", missing.StepId);
        Assert.Contains("absent", missing.Message);
    }

    [Fact]
    public void CycleShowsActualClosedPathRatherThanBlamingBlockedDownstreamStep()
    {
        var result = WorkflowDryRun.Validate([
            new("publish", WorkflowStepKind.Step, ["a"]),
            new("ready", WorkflowStepKind.Wait),
            new("a", WorkflowStepKind.Step, ["b"]),
            new("b", WorkflowStepKind.Step, ["c"]),
            new("c", WorkflowStepKind.Step, ["a"])
        ]);
        Assert.False(result.IsValid);
        Assert.Empty(result.Steps);
        var cycle = Assert.Single(result.Problems);
        Assert.Equal(WorkflowPlanProblemCode.Cycle, cycle.Code);
        Assert.Equal(["a", "b", "c", "a"], cycle.CyclePath);
        Assert.DoesNotContain("publish", cycle.Message);
    }

    [Fact]
    public void StepAndDependencyBudgetsRejectBeforeConstructingAPlan()
    {
        var empty = WorkflowDryRun.Validate([]);
        Assert.Equal(WorkflowPlanProblemCode.EmptyWorkflow, Assert.Single(empty.Problems).Code);
        var tooMany = WorkflowDryRun.Validate(Enumerable.Range(0, WorkflowDryRun.MaximumSteps + 1)
            .Select(i => new WorkflowStepDefinition($"step-{i}", WorkflowStepKind.Step)).ToArray());
        Assert.Equal(WorkflowPlanProblemCode.StepLimit, Assert.Single(tooMany.Problems).Code);
        var tooWide = WorkflowDryRun.Validate([new("root", WorkflowStepKind.Step,
            Enumerable.Range(0, WorkflowDryRun.MaximumDependenciesPerStep + 1).Select(i => $"other-{i}").ToArray())]);
        Assert.Equal(WorkflowPlanProblemCode.DependencyLimit, Assert.Single(tooWide.Problems).Code);
        var prerequisiteIds = Enumerable.Range(0, WorkflowDryRun.MaximumDependenciesPerStep).Select(i => $"root-{i}").ToArray();
        WorkflowStepDefinition[] dense = [
            .. prerequisiteIds.Select(id => new WorkflowStepDefinition(id, WorkflowStepKind.Step)),
            .. Enumerable.Range(0, WorkflowDryRun.MaximumDependencies / prerequisiteIds.Length + 1)
                .Select(i => new WorkflowStepDefinition($"leaf-{i}", WorkflowStepKind.Agent, prerequisiteIds))
        ];
        Assert.Equal(WorkflowPlanProblemCode.DependencyLimit, Assert.Single(WorkflowDryRun.Validate(dense).Problems).Code);
        Assert.All(new[] { empty, tooMany, tooWide }, result => Assert.Empty(result.Steps));
    }

    [Fact]
    public void LongAllowedChainProducesAStablePlanWithoutExecution()
    {
        var chain = Enumerable.Range(0, WorkflowDryRun.MaximumSteps).Reverse()
            .Select(i => new WorkflowStepDefinition($"step-{i}", WorkflowStepKind.Step, i == 0 ? [] : [$"step-{i - 1}"]))
            .ToArray();
        var result = WorkflowDryRun.Validate(chain);
        Assert.True(result.IsValid);
        Assert.Equal(Enumerable.Range(0, WorkflowDryRun.MaximumSteps).Select(i => $"step-{i}"),
            result.Steps.Select(step => step.Id));
    }

    [Fact]
    public void CandidatePlanningPreservesStableRanksAndOrdinalTiesUnderReordering()
    {
        WorkflowCandidateStep[] candidates =
        [
            new(new("later", WorkflowStepKind.Sleep), int.MaxValue),
            new(new("a", WorkflowStepKind.Agent), 3),
            new(new("result", WorkflowStepKind.Step, ["B", "a"]), int.MinValue),
            new(new("B", WorkflowStepKind.Wait), 3),
            new(new("earliest-ready", WorkflowStepKind.Step), 2)
        ];

        var expected = new[] { "earliest-ready", "B", "a", "result", "later" };
        foreach (var collection in new[] { candidates, candidates.Reverse().ToArray(),
            new[] { candidates[1], candidates[4], candidates[3], candidates[0], candidates[2] } })
        {
            var plan = WorkflowDryRun.ValidateCandidates(collection);
            Assert.True(plan.IsValid);
            Assert.Equal(expected, plan.Steps.Select(step => step.Id));
            Assert.Equal(["B", "a"], plan.Steps[3].DependsOn);
        }
        // The original ordered plan still follows the user's declaration order.
        Assert.Equal("later", WorkflowDryRun.Validate(candidates.Select(candidate => candidate.Definition).ToArray()).Steps[0].Id);
    }

    [Fact]
    public void CandidateTiesCannotHideDuplicateIdsOrReturnPartialPlan()
    {
        var sameRank = new[]
        {
            new WorkflowCandidateStep(new("same", WorkflowStepKind.Agent), 4),
            new WorkflowCandidateStep(new("same", WorkflowStepKind.Wait), 4)
        };
        foreach (var collection in new[] { sameRank, sameRank.Reverse().ToArray() })
        {
            var plan = WorkflowDryRun.ValidateCandidates(collection);
            Assert.False(plan.IsValid);
            Assert.Empty(plan.Steps);
            Assert.Equal(WorkflowPlanProblemCode.DuplicateStepId, Assert.Single(plan.Problems).Code);
        }
        var tooMany = WorkflowDryRun.ValidateCandidates(Enumerable.Repeat(sameRank[0], WorkflowDryRun.MaximumSteps + 1).ToArray());
        Assert.Equal(WorkflowPlanProblemCode.StepLimit, Assert.Single(tooMany.Problems).Code);
        Assert.Empty(tooMany.Steps);
    }
}
