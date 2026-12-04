using LiberCode.Contracts;

namespace LiberCode.Core.Projects;

public enum ExecutionEnvironmentError
{
    None,
    ProviderMissing,
    HostMismatch,
    EnvironmentMissing
}

public readonly record struct ExecutionEnvironmentRoute(ProviderInstanceInfo? Provider, ExecutionEnvironmentError Error)
{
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
        if (!string.IsNullOrEmpty(providerHost) &&
            !devices.Any(device => string.Equals(device.Host, providerHost, StringComparison.Ordinal)))
            return new(null, ExecutionEnvironmentError.EnvironmentMissing);
        return new(provider, ExecutionEnvironmentError.None);
    }
}
