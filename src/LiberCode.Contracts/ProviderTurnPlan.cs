using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace LiberCode.Contracts;

public enum ProviderTurnPlanKind { TodoList, Proposal }
public enum ProviderPlanStepStatus { Pending, InProgress, Completed }

public sealed record ProviderPlanStep(string Text, ProviderPlanStepStatus Status)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Id { get; init; }
    [JsonIgnore] public bool IsPending => Status == ProviderPlanStepStatus.Pending;
    [JsonIgnore] public bool IsInProgress => Status == ProviderPlanStepStatus.InProgress;
    [JsonIgnore] public bool IsCompleted => Status == ProviderPlanStepStatus.Completed;
}

/// <summary>A provider's visible plan artifact. It conveys no authority to start work.</summary>
public sealed record ProviderTurnPlan(ProviderTurnPlanKind Kind, string ItemId, string Explanation,
    ImmutableArray<ProviderPlanStep> Steps, string ProposedMarkdown)
{
    [JsonIgnore] public ImmutableArray<ProviderPlanStep> DisplaySteps => Steps.IsDefault ? [] : Steps;
    [JsonIgnore] public bool IsTodoList => Kind == ProviderTurnPlanKind.TodoList;
    [JsonIgnore] public bool HasSteps => IsTodoList && !Steps.IsDefaultOrEmpty;
    [JsonIgnore] public bool HasExplanation => HasSteps && !string.IsNullOrEmpty(Explanation);
    [JsonIgnore] public bool HasProposal => Kind == ProviderTurnPlanKind.Proposal && !string.IsNullOrEmpty(ProposedMarkdown);
}
