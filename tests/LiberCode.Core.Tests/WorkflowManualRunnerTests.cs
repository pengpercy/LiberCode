using System.Collections.Concurrent;
using LiberCode.Core.Automation;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorkflowManualRunnerTests
{
    [Fact]
    public async Task ExplicitRunDispatchesRegisteredStepsInStableDagOrder()
    {
        WorkflowStepDefinition[] definition =
        [
            new("join", WorkflowStepKind.Step, ["a", "b"]),
            new("a", WorkflowStepKind.Wait, ["root"]),
            new("b", WorkflowStepKind.Sleep, ["root"]),
            new("root", WorkflowStepKind.Step),
        ];
        var dispatches = new ConcurrentQueue<WorkflowManualStep>();
        var registrations = Register(definition);
        var runner = new WorkflowManualRunner(registrations, (step, _) =>
        {
            dispatches.Enqueue(step);
            return ValueTask.FromResult(WorkflowLocalStepResult.Succeeded);
        }, TimeSpan.FromSeconds(5));
        Assert.Empty(dispatches);
        // Caller edits after registration cannot change the runner's allowlist.
        registrations["join"] = WorkflowStepKind.Queue;

        var result = await runner.RunAsync(definition);
        Assert.Equal(WorkflowManualRunStatus.Succeeded, result.Status);
        Assert.Empty(result.UnavailableStepIds);
        Assert.Equal(new[] { "root", "a", "b", "join" }, dispatches.Select(step => step.Id));
        Assert.All(dispatches, step => Assert.Equal(result.RunId, step.RunId));
        Assert.All(result.Observations, observation => Assert.Equal(WorkflowStepOutcome.Succeeded, observation.Outcome));
        Assert.Equal(new[] { "a", "b" }, dispatches.Last().DependsOn);
        Assert.NotEqual(Guid.Empty, result.RunId);
    }

    [Fact]
    public async Task InvalidOrUnavailablePlanNeverDispatchesEvenIndependentRegisteredSteps()
    {
        var calls = 0;
        var runner = new WorkflowManualRunner(new Dictionary<string, WorkflowStepKind>
        {
            ["registered"] = WorkflowStepKind.Step, ["different-kind"] = WorkflowStepKind.Wait,
            ["provider"] = WorkflowStepKind.Agent
        }, (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return ValueTask.FromResult(WorkflowLocalStepResult.Succeeded);
        }, TimeSpan.FromSeconds(5));

        var invalid = await runner.RunAsync([
            new("registered", WorkflowStepKind.Step), new("loop-a", WorkflowStepKind.Step, ["loop-b"]),
            new("loop-b", WorkflowStepKind.Step, ["loop-a"])
        ]);
        Assert.Equal(WorkflowManualRunStatus.Rejected, invalid.Status);
        Assert.Equal(WorkflowPlanProblemCode.Cycle, Assert.Single(invalid.Plan.Problems).Code);
        Assert.Empty(invalid.Observations);

        var unavailable = await runner.RunAsync([
            new("registered", WorkflowStepKind.Step), new("missing", WorkflowStepKind.Step),
            new("different-kind", WorkflowStepKind.Sleep), new("provider", WorkflowStepKind.Agent)
        ]);
        Assert.True(unavailable.Plan.IsValid);
        Assert.Equal(WorkflowManualRunStatus.Rejected, unavailable.Status);
        Assert.Equal(new[] { "missing", "different-kind", "provider" }, unavailable.UnavailableStepIds);
        Assert.Empty(unavailable.Observations);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task FailureBlocksDependentsButOtherBranchesCanFinish()
    {
        WorkflowStepDefinition[] definition =
        [
            new("fail", WorkflowStepKind.Step),
            new("dependent", WorkflowStepKind.Step, ["fail"]),
            new("side", WorkflowStepKind.Step),
            new("side-next", WorkflowStepKind.Step, ["side"]),
            new("join", WorkflowStepKind.Step, ["dependent", "side-next"]),
        ];
        var runner = new WorkflowManualRunner(Register(definition), (step, _) =>
            step.Id == "fail" ? throw new IOException("not for the run receipt") :
            ValueTask.FromResult(WorkflowLocalStepResult.Succeeded), TimeSpan.FromSeconds(5));

        var result = await runner.RunAsync(definition);
        Assert.Equal(WorkflowManualRunStatus.Failed, result.Status);
        Assert.Equal(new WorkflowStepObservation[]
        {
            new("fail", WorkflowStepOutcome.Failed),
            new("side", WorkflowStepOutcome.Succeeded),
            new("side-next", WorkflowStepOutcome.Succeeded),
        }, result.Observations);
        var projected = WorkflowStepProjection.Project(definition, result.Observations);
        Assert.Equal(WorkflowProjectedStatus.Blocked, projected.Steps.Single(step => step.Id == "join").Status);
        Assert.DoesNotContain("not for the run receipt", result.ToString());
    }

    [Fact]
    public async Task CancellationDoesNotWaitForLateBackendOrStartIndependentStep()
    {
        WorkflowStepDefinition[] definition =
        [
            new("active", WorkflowStepKind.Wait), new("child", WorkflowStepKind.Step, ["active"]),
            new("independent", WorkflowStepKind.Step),
        ];
        var called = new ConcurrentQueue<string>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<WorkflowLocalStepResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken backendToken = default;
        var runner = new WorkflowManualRunner(Register(definition), (step, token) =>
        {
            called.Enqueue(step.Id);
            backendToken = token;
            started.TrySetResult();
            return new(late.Task);
        }, TimeSpan.FromSeconds(10));
        using var cancel = new CancellationTokenSource();
        var running = runner.RunAsync(definition, cancel.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancel.Cancel();
            var result = await running.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(WorkflowManualRunStatus.Cancelled, result.Status);
            Assert.Equal(new WorkflowStepObservation("active", WorkflowStepOutcome.Cancelled), Assert.Single(result.Observations));
            Assert.True(backendToken.IsCancellationRequested);
            Assert.Equal("active", Assert.Single(called));
            late.TrySetResult(WorkflowLocalStepResult.Succeeded);
            Assert.Equal(WorkflowStepOutcome.Cancelled, Assert.Single(result.Observations).Outcome);
        }
        finally { late.TrySetResult(WorkflowLocalStepResult.Succeeded); }
    }

    [Fact]
    public async Task TimeoutStopsEvenIndependentDispatchAndLateResultIsNotRecorded()
    {
        WorkflowStepDefinition[] definition =
        [
            new("slow", WorkflowStepKind.Sleep), new("unstarted", WorkflowStepKind.Step),
        ];
        var called = new ConcurrentQueue<string>();
        var late = new TaskCompletionSource<WorkflowLocalStepResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new WorkflowManualRunner(Register(definition), (step, _) =>
        {
            called.Enqueue(step.Id);
            return new(late.Task);
        }, TimeSpan.FromMilliseconds(350));

        try
        {
            var result = await runner.RunAsync(definition).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(WorkflowManualRunStatus.TimedOut, result.Status);
            Assert.Equal(new WorkflowStepObservation("slow", WorkflowStepOutcome.TimedOut), Assert.Single(result.Observations));
            Assert.DoesNotContain("unstarted", called);
            late.TrySetException(new IOException("too late"));
            Assert.Equal(WorkflowStepOutcome.TimedOut, Assert.Single(result.Observations).Outcome);
        }
        finally { late.TrySetResult(WorkflowLocalStepResult.Succeeded); }
    }

    [Fact]
    public async Task AlreadyCancelledInvocationDoesNotDispatch()
    {
        WorkflowStepDefinition[] definition = [new("only", WorkflowStepKind.Step)];
        var runner = new WorkflowManualRunner(Register(definition), (_, _) => throw new InvalidOperationException("No dispatch"),
            TimeSpan.FromSeconds(5));
        var result = await runner.RunAsync(definition, new CancellationToken(canceled: true));
        Assert.Equal(WorkflowManualRunStatus.Cancelled, result.Status);
        Assert.Empty(result.Observations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThrowingBackendCancellationCallbackCannotPoisonCallerOrDeadline(bool timeout)
    {
        WorkflowStepDefinition[] definition = [new("only", WorkflowStepKind.Wait)];
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thrown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new WorkflowManualRunner(Register(definition), async (_, token) =>
        {
            using var callback = token.Register(() =>
            {
                thrown.TrySetResult();
                throw new InvalidOperationException("backend callback failure");
            });
            registered.TrySetResult();
            await late.Task;
            return WorkflowLocalStepResult.Succeeded;
        }, timeout ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(10));
        using var caller = new CancellationTokenSource();
        var running = runner.RunAsync(definition, caller.Token);
        try
        {
            await registered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (!timeout)
                Assert.Null(Record.Exception(() => caller.Cancel()));
            await thrown.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var result = await running.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(timeout ? WorkflowManualRunStatus.TimedOut : WorkflowManualRunStatus.Cancelled, result.Status);
            Assert.Equal(timeout ? WorkflowStepOutcome.TimedOut : WorkflowStepOutcome.Cancelled,
                Assert.Single(result.Observations).Outcome);
        }
        finally { late.TrySetResult(); }
    }

    private static Dictionary<string, WorkflowStepKind> Register(IEnumerable<WorkflowStepDefinition> steps) =>
        steps.ToDictionary(step => step.Id, step => step.Kind, StringComparer.Ordinal);
}
