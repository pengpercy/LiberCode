namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    internal static ProviderLaunch PrepareMuseLaunch(ProviderLaunch launch)
    {
        if (launch.Remote is not null) return launch;
        const string apiKey = "META_API_KEY";
        // Muse must use its own sign-in, not a parent process's unrelated Meta key.
        // Preserve POSIX spellings so even non-canonical inherited names are removed.
        static bool IsMetaKey(string key) => key.Equals(apiKey, StringComparison.OrdinalIgnoreCase);
        var removed = launch.RemovedEnvironment.Concat(Environment.GetEnvironmentVariables().Keys
            .OfType<string>().Where(IsMetaKey)).Append(apiKey).Distinct(StringComparer.Ordinal).ToArray();
        var environment = new Dictionary<string, string>(launch.Environment.Where(item => !IsMetaKey(item.Key)
                && !item.Key.Equals("MUSE_NO_AUTO_UPDATE", StringComparison.OrdinalIgnoreCase)),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        {
            ["MUSE_NO_AUTO_UPDATE"] = "1"
        };
        return launch with { Environment = environment, RemovedEnvironment = removed };
    }
}
