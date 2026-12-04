namespace LiberCode.Core.Automation;

public sealed record WorkflowPreviewArtifact(string StepId, string ArtifactId, string Text);
public sealed record WorkflowArtifactPreview(Guid RunId, WorkflowDryRunResult Plan, IReadOnlyList<WorkflowPreviewArtifact> Artifacts);

public enum WorkflowArtifactWriteResult
{
    Added, InvalidPlan, UnknownStep, InvalidArtifactId, ArtifactTooLarge, DuplicateArtifact, RunCapacityExceeded
}

/// <summary>
/// Caller-owned, in-memory outputs for one offline workflow preview. Text is
/// inert data, never executed, treated as a path, persisted, or sent elsewhere.
/// The caller keeps its own run object; there is no process-wide registry of step IDs.
/// </summary>
public sealed class WorkflowDryRunArtifacts
{
    public const int MaximumArtifacts = WorkflowDryRun.MaximumSteps;
    public const int MaximumArtifactCharacters = 4_096;
    public const int MaximumRunCharacters = 65_536;

    private readonly WorkflowDryRunResult _plan;
    private readonly Dictionary<string, int> _stepOrder;
    private readonly Dictionary<(string StepId, string ArtifactId), WorkflowPreviewArtifact> _artifacts = [];
    private readonly object _gate = new();
    private int _characters;

    private WorkflowDryRunArtifacts(WorkflowDryRunResult plan)
    {
        _plan = plan;
        _stepOrder = plan.Steps.Select((step, index) => (step.Id, index))
            .ToDictionary(item => item.Id, item => item.index, StringComparer.Ordinal);
    }

    public Guid RunId { get; } = Guid.NewGuid();

    public static WorkflowDryRunArtifacts Create(IReadOnlyList<WorkflowStepDefinition> definitions) =>
        new(WorkflowDryRun.Validate(definitions));

    public static WorkflowDryRunArtifacts CreateCandidates(IReadOnlyList<WorkflowCandidateStep> candidates) =>
        new(WorkflowDryRun.ValidateCandidates(candidates));

    public WorkflowArtifactWriteResult TryAddArtifact(string stepId, string artifactId, string text)
    {
        if (!_plan.IsValid) return WorkflowArtifactWriteResult.InvalidPlan;
        if (stepId is null || !_stepOrder.ContainsKey(stepId)) return WorkflowArtifactWriteResult.UnknownStep;
        if (artifactId is not { Length: > 0 and <= WorkflowDryRun.MaximumIdLength } ||
            !char.IsAsciiLetterOrDigit(artifactId[0]) ||
            !artifactId.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-'))
            return WorkflowArtifactWriteResult.InvalidArtifactId;
        if (text is null || text.Length > MaximumArtifactCharacters) return WorkflowArtifactWriteResult.ArtifactTooLarge;

        lock (_gate)
        {
            var key = (stepId, artifactId);
            if (_artifacts.ContainsKey(key)) return WorkflowArtifactWriteResult.DuplicateArtifact;
            if (_artifacts.Count >= MaximumArtifacts || text.Length > MaximumRunCharacters - _characters)
                return WorkflowArtifactWriteResult.RunCapacityExceeded;

            _artifacts.Add(key, new(stepId, artifactId, text));
            _characters += text.Length;
            return WorkflowArtifactWriteResult.Added;
        }
    }

    public WorkflowArtifactPreview Snapshot()
    {
        lock (_gate)
        {
            var artifacts = _artifacts.Values.OrderBy(artifact => _stepOrder[artifact.StepId])
                .ThenBy(artifact => artifact.ArtifactId, StringComparer.Ordinal).ToArray();
            return new(RunId, _plan, Array.AsReadOnly(artifacts));
        }
    }
}
