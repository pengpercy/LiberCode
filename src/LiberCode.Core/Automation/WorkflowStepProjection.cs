namespace LiberCode.Core.Automation;

public enum WorkflowStepOutcome { Succeeded, Failed, Cancelled, TimedOut }
public enum WorkflowProjectedStatus { Ready, Waiting, Succeeded, Failed, Blocked, Cancelled, TimedOut }
public enum WorkflowObservationProblem { TooMany, UnknownStep, InvalidOutcome, DuplicateStep, UnmetDependency }

public sealed record WorkflowStepObservation(string StepId, WorkflowStepOutcome Outcome);
public sealed record WorkflowProjectedStep(string Id, WorkflowStepKind Kind, WorkflowProjectedStatus Status,
    IReadOnlyList<string> BlockedBy);
public sealed record WorkflowObservationError(WorkflowObservationProblem Code, string? StepId = null);
public sealed record WorkflowProjectionResult(IReadOnlyList<WorkflowProjectedStep> Steps,
    IReadOnlyList<WorkflowPlanProblem> PlanProblems, WorkflowObservationError? ObservationError = null)
{
    public bool IsValid => PlanProblems.Count == 0 && ObservationError is null;
}

/// <summary>Projects an already observed workflow DAG without creating, approving, or executing steps.</summary>
public static class WorkflowStepProjection
{
    public static WorkflowProjectionResult Project(IReadOnlyList<WorkflowStepDefinition> definitions,
        IReadOnlyList<WorkflowStepObservation> observations)
    {
        var plan = WorkflowDryRun.Validate(definitions);
        if (!plan.IsValid) return new([], plan.Problems);
        if (observations.Count > WorkflowDryRun.MaximumSteps) return Error(WorkflowObservationProblem.TooMany);

        var known = plan.Steps.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
        var observedStatuses = new Dictionary<string, WorkflowProjectedStatus>(StringComparer.Ordinal);
        foreach (var observation in observations)
        {
            if (observation is null || observation.StepId is not { } id || !known.Contains(id))
                return Error(WorkflowObservationProblem.UnknownStep);
            WorkflowProjectedStatus? status = observation.Outcome switch
            {
                WorkflowStepOutcome.Succeeded => WorkflowProjectedStatus.Succeeded,
                WorkflowStepOutcome.Failed => WorkflowProjectedStatus.Failed,
                WorkflowStepOutcome.Cancelled => WorkflowProjectedStatus.Cancelled,
                WorkflowStepOutcome.TimedOut => WorkflowProjectedStatus.TimedOut,
                _ => null
            };
            if (status is not { } terminal) return Error(WorkflowObservationProblem.InvalidOutcome, id);
            if (!observedStatuses.TryAdd(id, terminal)) return Error(WorkflowObservationProblem.DuplicateStep, id);
        }

        var statuses = new Dictionary<string, WorkflowProjectedStatus>(StringComparer.Ordinal);
        var projected = new List<WorkflowProjectedStep>(plan.Steps.Count);
        foreach (var step in plan.Steps)
        {
            var blockedBy = step.DependsOn
                .Where(id => statuses[id] is WorkflowProjectedStatus.Failed or WorkflowProjectedStatus.Cancelled
                    or WorkflowProjectedStatus.TimedOut or WorkflowProjectedStatus.Blocked).ToArray();
            var ready = step.DependsOn.All(id => statuses[id] == WorkflowProjectedStatus.Succeeded);
            WorkflowProjectedStatus status;
            if (observedStatuses.TryGetValue(step.Id, out var observed))
            {
                // These are observations of a single consistent run, not an
                // event buffer: never let a child result bypass a prerequisite.
                if (!ready) return Error(WorkflowObservationProblem.UnmetDependency, step.Id);
                status = observed;
            }
            else if (blockedBy.Length > 0) status = WorkflowProjectedStatus.Blocked;
            else status = ready ? WorkflowProjectedStatus.Ready : WorkflowProjectedStatus.Waiting;

            statuses.Add(step.Id, status);
            projected.Add(new(step.Id, step.Kind, status, Array.AsReadOnly(blockedBy)));
        }
        return new(projected.AsReadOnly(), []);
    }

    private static WorkflowProjectionResult Error(WorkflowObservationProblem problem, string? stepId = null) =>
        new([], [], new(problem, stepId));
}
