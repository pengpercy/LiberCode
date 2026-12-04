using LiberCode.Contracts;

namespace LiberCode.Core.Projects;

public enum ExecutionEnvironmentError
{
    None,
    ProviderMissing,
    HostMismatch,
    EnvironmentMissing
}

public readonly record struct ExecutionEnvironmentRoute(ProviderInstanceInfo? Provider, ExecutionEnvironmentError Error,
    ProviderDevice? Registration = null)
{
    // A registration is leased by object identity, not display label/SSH alias.
    // Re-registering the same alias creates a new object even with identical fields.
    // A lease also belongs to the exact provider instance and launch configuration,
    // not to any other instance on that machine. Health/catalog refreshes may
    // replace the provider row but do not change the admitted route.
    public bool IsSameRegistration(ExecutionEnvironmentRoute current) =>
        Error == ExecutionEnvironmentError.None && current.Error == ExecutionEnvironmentError.None &&
        Provider is { } before && current.Provider is { } after &&
        before.InstanceId == after.InstanceId && before.Driver == after.Driver &&
        (before.Configuration ?? new ProviderConfiguration()) == (after.Configuration ?? new ProviderConfiguration()) &&
        ReferenceEquals(Registration, current.Registration);

    // Resolve against the current inventories; never substitute a different
    // instance, driver, or machine for the requested selection.
    public static ExecutionEnvironmentRoute Resolve(ModelSelection selection, string? projectHost,
        IEnumerable<ProviderInstanceInfo> providers, IEnumerable<ProviderDevice> devices)
    {
        var provider = providers.FirstOrDefault(candidate => candidate.InstanceId == selection.InstanceId &&
            candidate.Driver == selection.Driver);
        if (provider is null) return new(null, ExecutionEnvironmentError.ProviderMissing);
        var providerHost = provider.Configuration?.RemoteHost;
        if (!string.IsNullOrEmpty(projectHost) && !string.Equals(projectHost, providerHost, StringComparison.Ordinal))
            return new(null, ExecutionEnvironmentError.HostMismatch);
        var registration = string.IsNullOrEmpty(providerHost) ? null :
            devices.FirstOrDefault(device => string.Equals(device.Host, providerHost, StringComparison.Ordinal));
        if (!string.IsNullOrEmpty(providerHost) && registration is null)
            return new(null, ExecutionEnvironmentError.EnvironmentMissing);
        return new(provider, ExecutionEnvironmentError.None, registration);
    }
}
