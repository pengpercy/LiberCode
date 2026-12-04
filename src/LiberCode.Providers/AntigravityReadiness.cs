using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    /// <summary>Check installation/configuration without spawning agy or staging its profile.</summary>
    public static ProviderDetection InspectLocalAntigravityReadiness(ProviderInstanceInfo instance, string secret, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (instance.Driver != ProviderDriverKind.Antigravity)
            throw new ArgumentException("Expected an Antigravity provider.", nameof(instance));

        var config = instance.Configuration ?? new();
        if (config.RemoteHost.Length > 0) return Result(ProviderHealth.Unverified);
        try
        {
            if (Validate(instance.Driver, config, secret) is not null) return Result(ProviderHealth.Misconfigured);
            var executable = FindExecutable(instance.Driver, config.BinaryPath);
            return executable is null ? Result(ProviderHealth.Missing) : Result(ProviderHealth.Unverified, executable);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Result(ProviderHealth.Unverified);
        }

        ProviderDetection Result(ProviderHealth health, string executable = "") => new(instance with
        {
            IsAvailable = executable.Length > 0,
            IsAuthenticated = false,
            Models = [],
            ModelUpdateRequirements = null,
            ModelUpdateChannel = null,
            NewModelIds = null,
        }, health, executable);
    }
}
