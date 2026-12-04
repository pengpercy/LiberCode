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

    public static ModelSelection ForPersistence(ModelSelection effective, ModelSelection? saved, bool optionsUnknown) =>
        optionsUnknown && saved is not null && effective.InstanceId == saved.InstanceId &&
        effective.Driver == saved.Driver && effective.ModelId == saved.ModelId
            ? effective with { Effort = saved.Effort, ServiceTier = saved.ServiceTier }
            : effective;
}
