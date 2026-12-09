using LiberCode.Core.Lifecycle;

namespace LiberCode.Core.Automation;

public enum WorkflowManualRunStatus { Rejected, Succeeded, Failed, Cancelled, TimedOut }
public enum WorkflowLocalStepResult { Succeeded, Failed }

public sealed record WorkflowManualStep(Guid RunId, string Id, WorkflowStepKind Kind, IReadOnlyList<string> DependsOn);
public delegate ValueTask<WorkflowLocalStepResult> WorkflowLocalStepBackend(
    WorkflowManualStep step, CancellationToken cancellationToken);

public sealed record WorkflowManualRunResult(Guid RunId, WorkflowManualRunStatus Status,
    WorkflowDryRunResult Plan, IReadOnlyList<WorkflowStepObservation> Observations,
    IReadOnlyList<string> UnavailableStepIds);

/// <summary>
/// One explicit caller-owned run against registered local step handlers. No
/// scheduler, shell, agent, queue, prompt, or network transport is supplied.
/// </summary>
public sealed class WorkflowManualRunner
{
    private readonly Dictionary<string, WorkflowStepKind> _registeredSteps;
    private readonly WorkflowLocalStepBackend _backend;
    private readonly TimeSpan _stepTimeout;

    public WorkflowManualRunner(IReadOnlyDictionary<string, WorkflowStepKind> registeredSteps,
        WorkflowLocalStepBackend backend, TimeSpan stepTimeout)
    {
        ArgumentNullException.ThrowIfNull(registeredSteps);
        ArgumentNullException.ThrowIfNull(backend);
        if (stepTimeout <= TimeSpan.Zero || stepTimeout > TimeSpan.FromMinutes(10))
            throw new ArgumentOutOfRangeException(nameof(stepTimeout));
        _registeredSteps = new Dictionary<string, WorkflowStepKind>(registeredSteps, StringComparer.Ordinal);
        _backend = backend;
        _stepTimeout = stepTimeout;
    }

    public Task<WorkflowManualRunResult> RunAsync(IReadOnlyList<WorkflowStepDefinition> definitions,
        CancellationToken cancellationToken = default) => RunAsync(definitions, Guid.NewGuid(), null, cancellationToken);

    internal async Task<WorkflowManualRunResult> RunAsync(IReadOnlyList<WorkflowStepDefinition> definitions, Guid runId,
        Action<WorkflowStepObservation>? observe, CancellationToken cancellationToken)
    {
        if (runId == Guid.Empty) throw new ArgumentException("An explicit run identity is required.", nameof(runId));
        var plan = WorkflowDryRun.Validate(definitions);
        if (!plan.IsValid)
            return new(runId, WorkflowManualRunStatus.Rejected, plan, [], []);

        var unavailable = plan.Steps.Where(step =>
                step.Kind is not (WorkflowStepKind.Step or WorkflowStepKind.Wait or WorkflowStepKind.Sleep) ||
                !_registeredSteps.TryGetValue(step.Id, out var supported) || supported != step.Kind)
            .Select(step => step.Id).ToArray();
        if (unavailable.Length != 0)
            return new(runId, WorkflowManualRunStatus.Rejected, plan, [], Array.AsReadOnly(unavailable));

        var observed = new List<WorkflowStepObservation>(plan.Steps.Count);
        var successful = new HashSet<string>(StringComparer.Ordinal);
        var failed = false;
        foreach (var step in plan.Steps)
        {
            if (cancellationToken.IsCancellationRequested)
                return Result(WorkflowManualRunStatus.Cancelled);
            // Failures block successors only. Independent ready steps can still run.
            if (!step.DependsOn.All(successful.Contains)) continue;

            var outcome = await DispatchAsync(new(runId, step.Id, step.Kind, step.DependsOn), cancellationToken)
                .ConfigureAwait(false);
            var observation = new WorkflowStepObservation(step.Id, outcome);
            observed.Add(observation);
            observe?.Invoke(observation);
            switch (outcome)
            {
                case WorkflowStepOutcome.Succeeded:
                    successful.Add(step.Id);
                    break;
                case WorkflowStepOutcome.Failed:
                    failed = true;
                    break;
                case WorkflowStepOutcome.Cancelled:
                    return Result(WorkflowManualRunStatus.Cancelled);
                case WorkflowStepOutcome.TimedOut:
                    // A noncooperative backend may still be exiting. Never start
                    // another step after the deadline or publish its late result.
                    return Result(WorkflowManualRunStatus.TimedOut);
            }
        }
        return Result(failed ? WorkflowManualRunStatus.Failed : WorkflowManualRunStatus.Succeeded);

        WorkflowManualRunResult Result(WorkflowManualRunStatus status) =>
            new(runId, status, plan, observed.AsReadOnly(), []);
    }

    private async Task<WorkflowStepOutcome> DispatchAsync(WorkflowManualStep step, CancellationToken callerToken)
    {
        if (callerToken.IsCancellationRequested) return WorkflowStepOutcome.Cancelled;

        using var deadline = new CancellationTokenSource(_stepTimeout);
        using var stepCancellation = new CancellationTokenSource();
        // Dispose these registrations before the owned source. Only the
        // owned token reaches the backend; its callback failures cannot
        // escape through the caller's cancellation or the deadline timer.
        using var callerRegistration = callerToken.UnsafeRegister(static state =>
            BackgroundCancellation.Request((CancellationTokenSource)state!), stepCancellation);
        using var deadlineRegistration = deadline.Token.UnsafeRegister(static state =>
            BackgroundCancellation.Request((CancellationTokenSource)state!), stepCancellation);
        var token = stepCancellation.Token;
        var execution = Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            return await _backend(step, token).ConfigureAwait(false);
        }, token);

        WorkflowStepOutcome outcome;
        try
        {
            var result = await execution.WaitAsync(token).ConfigureAwait(false);
            outcome = result == WorkflowLocalStepResult.Succeeded ? WorkflowStepOutcome.Succeeded : WorkflowStepOutcome.Failed;
        }
        catch (Exception)
        {
            // No backend exception text or payload belongs in a workflow receipt.
            outcome = WorkflowStepOutcome.Failed;
        }

        if (callerToken.IsCancellationRequested || deadline.IsCancellationRequested)
        {
            // WaitAsync may have returned before the backend finished. Observe a
            // late fault without retaining its text or changing the run outcome.
            _ = execution.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return callerToken.IsCancellationRequested ? WorkflowStepOutcome.Cancelled : WorkflowStepOutcome.TimedOut;
        }
        return outcome;
    }
}
