namespace LiberCode.Core.Automation;

// Descriptor kinds mirror what a T3 run can present. They carry no executable
// handler, command, agent input, or external resource in this preflight model.
public enum WorkflowStepKind { Step, Wait, Agent, Ask, Sleep, Queue }

public sealed record WorkflowStepDefinition(string Id, WorkflowStepKind Kind, IReadOnlyList<string>? DependsOn = null);
public sealed record WorkflowCandidateStep(WorkflowStepDefinition Definition, int Rank);
public sealed record WorkflowPreviewStep(string Id, WorkflowStepKind Kind, IReadOnlyList<string> DependsOn);

public enum WorkflowPlanProblemCode
{
    EmptyWorkflow, StepLimit, InvalidStepId, ReservedStepId, DuplicateStepId, InvalidStepKind,
    DependencyLimit, DuplicateDependency, MissingDependency, SelfDependency, Cycle
}

public sealed record WorkflowPlanProblem(WorkflowPlanProblemCode Code, string Message,
    string? StepId = null, IReadOnlyList<string>? CyclePath = null);

public sealed record WorkflowDryRunResult(IReadOnlyList<WorkflowPreviewStep> Steps, IReadOnlyList<WorkflowPlanProblem> Problems)
{
    public bool IsValid => Problems.Count == 0;
}

/// <summary>Validates declarative workflow metadata and returns one stable topological order.
/// Successful validation does not create a run, schedule anything, or approve an action.</summary>
public static class WorkflowDryRun
{
    public const int MaximumSteps = 128;
    public const int MaximumDependenciesPerStep = 32;
    public const int MaximumDependencies = 1_024;
    public const int MaximumIdLength = 64;

    private sealed record Node(int Position, WorkflowPreviewStep Step);

    /// <summary>
    /// Plans candidates discovered in an arbitrary collection order. Among
    /// simultaneously ready steps, lower rank wins, then ordinal step ID.
    /// Explicitly ordered workflow definitions should use <see cref="Validate"/>.
    /// </summary>
    public static WorkflowDryRunResult ValidateCandidates(IReadOnlyList<WorkflowCandidateStep> candidates)
    {
        if (candidates.Count > MaximumSteps)
            return Error(WorkflowPlanProblemCode.StepLimit, $"A workflow can declare at most {MaximumSteps} steps.");

        var ordered = candidates.OrderBy(candidate => candidate?.Rank ?? int.MinValue)
            .ThenBy(candidate => candidate?.Definition?.Id is { } id && IsValidId(id) ? id : null, StringComparer.Ordinal)
            .Select(candidate => (candidate?.Definition)!)
            .ToArray();
        return Validate(ordered);
    }

    public static WorkflowDryRunResult Validate(IReadOnlyList<WorkflowStepDefinition> steps)
    {
        if (steps.Count == 0)
            return Error(WorkflowPlanProblemCode.EmptyWorkflow, "A workflow must declare at least one step.");
        if (steps.Count > MaximumSteps)
            return Error(WorkflowPlanProblemCode.StepLimit, $"A workflow can declare at most {MaximumSteps} steps.");

        var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
        var problems = new List<WorkflowPlanProblem>();
        var totalDependencies = 0;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step is null || string.IsNullOrEmpty(step.Id))
            {
                problems.Add(new(WorkflowPlanProblemCode.InvalidStepId, $"Step {i + 1} has no valid ID."));
                continue;
            }
            if (step.Id is "onEnd" || step.Id.StartsWith("@pool:", StringComparison.Ordinal))
            {
                problems.Add(new(WorkflowPlanProblemCode.ReservedStepId, $"Step {i + 1} uses a reserved ID."));
                continue;
            }
            if (!IsValidId(step.Id))
            {
                problems.Add(new(WorkflowPlanProblemCode.InvalidStepId, $"Step {i + 1} has an invalid ID."));
                continue;
            }
            if (nodes.ContainsKey(step.Id))
            {
                problems.Add(new(WorkflowPlanProblemCode.DuplicateStepId, $"Step ID '{step.Id}' is declared more than once.", step.Id));
                continue;
            }
            if (!Enum.IsDefined(step.Kind))
                problems.Add(new(WorkflowPlanProblemCode.InvalidStepKind, $"Step '{step.Id}' has an unknown kind.", step.Id));

            var dependencies = step.DependsOn ?? [];
            if (dependencies.Count > MaximumDependenciesPerStep)
                return Error(WorkflowPlanProblemCode.DependencyLimit,
                    $"Step '{step.Id}' can require at most {MaximumDependenciesPerStep} dependencies.", step.Id);
            totalDependencies += dependencies.Count;
            if (totalDependencies > MaximumDependencies)
                return Error(WorkflowPlanProblemCode.DependencyLimit,
                    $"A workflow can declare at most {MaximumDependencies} dependencies.");

            nodes.Add(step.Id, new(i, new(step.Id, step.Kind, Array.AsReadOnly(dependencies.ToArray()))));
        }

        var reverse = nodes.Keys.ToDictionary(id => id, _ => new List<string>(), StringComparer.Ordinal);
        var remaining = nodes.Keys.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        foreach (var node in nodes.Values.OrderBy(node => node.Position))
        {
            var step = node.Step;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dependency in step.DependsOn)
            {
                if (!IsValidId(dependency) || !nodes.ContainsKey(dependency))
                {
                    var label = IsValidId(dependency) ? $"'{dependency}'" : "an invalid ID";
                    problems.Add(new(WorkflowPlanProblemCode.MissingDependency, $"Step '{step.Id}' requires {label}, which is not declared.", step.Id));
                    continue;
                }
                if (dependency == step.Id)
                {
                    problems.Add(new(WorkflowPlanProblemCode.SelfDependency, $"Step '{step.Id}' cannot depend on itself.", step.Id));
                    continue;
                }
                if (!seen.Add(dependency))
                {
                    problems.Add(new(WorkflowPlanProblemCode.DuplicateDependency, $"Step '{step.Id}' requires '{dependency}' more than once.", step.Id));
                    continue;
                }
                reverse[dependency].Add(step.Id);
                remaining[step.Id]++;
            }
        }
        if (problems.Count > 0) return new([], problems.AsReadOnly());

        var ready = new PriorityQueue<string, int>();
        foreach (var (id, node) in nodes)
            if (remaining[id] == 0) ready.Enqueue(id, node.Position);
        var plan = new List<WorkflowPreviewStep>(nodes.Count);
        while (ready.TryDequeue(out var id, out _))
        {
            plan.Add(nodes[id].Step);
            foreach (var dependent in reverse[id])
                if (--remaining[dependent] == 0)
                    ready.Enqueue(dependent, nodes[dependent].Position);
        }
        if (plan.Count == nodes.Count) return new(plan.AsReadOnly(), []);

        // Topological leftovers include innocent dependents of a cycle.
        // Walk their dependency edges to show one actual closed cycle.
        var cycle = FindCycle(nodes, remaining);
        return new([], Array.AsReadOnly<WorkflowPlanProblem>(
            [new(WorkflowPlanProblemCode.Cycle, "Workflow contains a dependency cycle: " + string.Join(" → ", cycle),
                CyclePath: Array.AsReadOnly(cycle))]));
    }

    private static string[] FindCycle(Dictionary<string, Node> nodes, Dictionary<string, int> remaining)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var inPath = new Dictionary<string, int>(StringComparer.Ordinal);
        var path = new List<string>();
        foreach (var node in nodes.Values.OrderBy(node => node.Position))
            if (remaining[node.Step.Id] > 0 && Visit(node.Step.Id) is { } foundCycle)
                return foundCycle;
        return [];

        string[]? Visit(string id)
        {
            if (inPath.TryGetValue(id, out var index)) return [.. path.Skip(index), id];
            if (!visited.Add(id)) return null;
            inPath.Add(id, path.Count);
            path.Add(id);
            foreach (var dependency in nodes[id].Step.DependsOn)
                if (remaining[dependency] > 0 && Visit(dependency) is { } loop)
                    return loop;
            path.RemoveAt(path.Count - 1);
            inPath.Remove(id);
            return null;
        }
    }

    private static bool IsValidId(string? id) => id is { Length: > 0 and <= MaximumIdLength } &&
        char.IsAsciiLetterOrDigit(id[0]) && id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.');

    private static WorkflowDryRunResult Error(WorkflowPlanProblemCode code, string message, string? stepId = null) =>
        new([], Array.AsReadOnly<WorkflowPlanProblem>([new(code, message, stepId)]));
}
