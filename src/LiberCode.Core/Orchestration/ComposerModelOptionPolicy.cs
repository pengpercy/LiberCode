using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Separates unverified live options from a saved preference for the same model.</summary>
public static class ComposerModelOptionPolicy
{
    public static bool RequiresLiveOptions(ProviderDriverKind driver) =>
        driver is ProviderDriverKind.AcpRegistry or ProviderDriverKind.Antigravity;

    public static bool OptionsUnknown(ProviderDriverKind driver, bool hasLiveOptions) =>
        RequiresLiveOptions(driver) && !hasLiveOptions;

    public static ModelSelection ForDispatch(ModelSelection selection, bool optionsUnknown) =>
        optionsUnknown ? selection with { Effort = "", ServiceTier = null } : selection;

    public static ModelSelection? ValidateCatalogSelection(ModelSelection selection, ModelDescriptor model, bool restore = true)
    {
        if (selection.Driver != model.Driver || selection.ModelId != model.Id) return null;
        var legacyUltracode = restore && model.Driver == ProviderDriverKind.Claude && model.SupportsUltracode &&
            string.Equals(selection.Effort, "ultracode", StringComparison.OrdinalIgnoreCase) &&
            model.EffortLevels.Contains("xhigh", StringComparer.Ordinal);
        var effort = legacyUltracode ? "xhigh" :
            model.EffortLevels.FirstOrDefault(level => string.Equals(level, selection.Effort, StringComparison.OrdinalIgnoreCase))
            ?? (restore ? model.DefaultEffort : "");
        return selection with
        {
            Effort = effort,
            ServiceTier = selection.ServiceTier is { } tier &&
                (model.ServiceTiers?.Any(option => option.Id == tier) == true ||
                 model.Driver == ProviderDriverKind.Codex && tier == "default") ? tier : null,
            Thinking = model.SupportsThinkingToggle ? selection.Thinking : null,
            Ultracode = model.Driver == ProviderDriverKind.Claude && model.SupportsUltracode ?
                selection.Ultracode ?? (legacyUltracode ? true : null) : null,
            ContextWindow = model.Driver == ProviderDriverKind.Claude && selection.ContextWindow is { } window &&
                model.ContextWindows?.Contains(window) == true ? window : null
        };
    }

    public static ModelSelection ForPersistence(ModelSelection effective, ModelSelection? saved, bool optionsUnknown) =>
        optionsUnknown && saved is not null && effective.InstanceId == saved.InstanceId &&
        effective.Driver == saved.Driver && effective.ModelId == saved.ModelId
            ? effective with { Effort = saved.Effort, ServiceTier = saved.ServiceTier }
            : effective;
}
