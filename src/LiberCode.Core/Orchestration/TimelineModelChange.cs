using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>A presentation-only divider for model or reasoning changes on a continuing harness.</summary>
public sealed record TimelineModelChange(string FromLabel, string ToLabel, bool ModelChanged, bool EffortChanged)
{
    /// <remarks><paramref name="shareVerifiedContinuation"/> must be true only for a verified shared continuation scope.
    /// This method neither discovers a scope nor authorizes using a native session.</remarks>
    public static TimelineModelChange? Resolve(ModelSelection from, ModelSelection to,
        IReadOnlyList<ProviderInstanceInfo>? providers = null, bool shareVerifiedContinuation = false)
    {
        if (from.Driver != to.Driver || (from.InstanceId != to.InstanceId && !shareVerifiedContinuation))
            return null;

        var fromModel = FindModel(from);
        var toModel = FindModel(to);
        var fromEffort = ResolveEffort(from, fromModel);
        var toEffort = ResolveEffort(to, toModel);
        var modelChanged = from.ModelId != to.ModelId;
        var effortChanged = fromEffort is { } before && toEffort is { } after && before.Id != after.Id;
        if (!modelChanged && !effortChanged) return null;

        return new(Describe(from, fromModel, fromEffort), Describe(to, toModel, toEffort), modelChanged, effortChanged);

        ModelDescriptor? FindModel(ModelSelection selection) =>
            providers?.FirstOrDefault(p => p.InstanceId == selection.InstanceId && p.Driver == selection.Driver)
                ?.Models.FirstOrDefault(model => model.Id == selection.ModelId && model.Driver == selection.Driver);

        string Describe(ModelSelection selection, ModelDescriptor? model, (string Id, string Label)? effort)
        {
            if (!modelChanged) return effort!.Value.Label;
            var modelLabel = LabelOrId(model?.Label, selection.ModelId);
            return effortChanged ? modelLabel + " " + effort!.Value.Label : modelLabel;
        }
    }

    private static (string Id, string Label)? ResolveEffort(ModelSelection selection, ModelDescriptor? model)
    {
        // If a present catalog explicitly has no reasoning selector, do not turn
        // a stale stored value into a visible reasoning change.
        if (model is not null && model.EffortLevels.Count == 0 && model.EffortOptions is not { Count: > 0 })
            return null;

        var id = string.IsNullOrWhiteSpace(selection.Effort) ? model?.DefaultEffort : selection.Effort;
        if (string.IsNullOrWhiteSpace(id)) return null;
        var label = model?.EffortOptions?.FirstOrDefault(option => option.Id == id)?.Label;
        return (id, LabelOrId(label, id));
    }

    private static string LabelOrId(string? label, string id) =>
        string.IsNullOrWhiteSpace(label) ? id : label;
}
