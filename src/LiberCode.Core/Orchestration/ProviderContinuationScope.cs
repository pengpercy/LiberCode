using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public static class ProviderContinuationScope
{
    /// <summary>
    /// Native continuation can only use the exact, currently available
    /// provider and its own model roster. Another instance is not a fallback,
    /// even if it has the same model or a previously verified shared scope.
    /// </summary>
    public static bool IsSelectedEndpointReady(ModelSelection selection, ProviderInstanceInfo? admittedProvider) =>
        admittedProvider is { IsAvailable: true } && admittedProvider.InstanceId == selection.InstanceId &&
        admittedProvider.Driver == selection.Driver &&
        admittedProvider.Models.Any(model => model.Id == selection.ModelId && model.Driver == selection.Driver);

    // A transient catalog refresh does not invalidate an already admitted instance.
    // A durable exact-scope anchor may be used only after resolving its route and launch.
    public static bool IsExactEndpoint(ModelSelection selection, ProviderInstanceInfo? admittedProvider) =>
        admittedProvider is not null && admittedProvider.InstanceId == selection.InstanceId &&
        admittedProvider.Driver == selection.Driver;

    // T3 continuation groups for Codex/Claude identify the provider home. Scope
    // reuse more narrowly here: the actual home, machine, workspace and launch
    // footprint must all match. Never derive an identity from a display label.
    public static string? LocalHome(ProviderDriverKind driver, bool remote, string? home,
        string machine, string workspace, IReadOnlyList<string> launchIdentity)
    {
        if (remote || driver is not (ProviderDriverKind.Codex or ProviderDriverKind.Claude) ||
            string.IsNullOrWhiteSpace(home) || !Path.IsPathFullyQualified(home) ||
            string.IsNullOrWhiteSpace(machine) || !Path.IsPathFullyQualified(workspace))
            return null;

        try
        {
            // Do not normalize path traversal across a symlink differently
            // from the native launcher.
            if (HasDotSegments(home) || HasDotSegments(workspace)) return null;
            var literalHome = Path.TrimEndingDirectorySeparator(home);
            var literalWorkspace = Path.TrimEndingDirectorySeparator(workspace);
            int budget = 40;
            var physicalHome = ResolveExistingDirectory(literalHome, ref budget);
            var physicalWorkspace = ResolveExistingDirectory(literalWorkspace, ref budget);
            if (physicalHome is null || physicalWorkspace is null) return null;

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Add("libercode-provider-continuation-v1");
            Add(driver.ToString());
            Add(machine);
            Add(literalHome);
            Add(physicalHome);
            Add(literalWorkspace);
            Add(physicalWorkspace);
            foreach (var part in launchIdentity) Add(part);
            return Convert.ToHexString(hash.GetHashAndReset());

            void Add(string value)
            {
                hash.AppendData(Encoding.UTF8.GetBytes(value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value));
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }
    /// <summary>Resolve a native workspace without treating a repointed symlink as the old checkout.</summary>
    public static string? PhysicalLocalWorkspace(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || HasDotSegments(path)) return null;
            var budget = 40;
            return ResolveExistingDirectory(path, ref budget);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    // Retain the literal path for keychain identity, and include the
    // resolved target so re-pointing a parent symlink cannot revive a checkpoint.
    private static string[] Segments(string path) =>
        path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

    private static bool HasDotSegments(string path) => Segments(path).Any(segment => segment is "." or "..");

    private static string? ResolveExistingDirectory(string fullPath, ref int symlinkBudget)
    {
        var root = Path.GetPathRoot(fullPath)!;
        var resolved = root;
        foreach (var segment in Segments(fullPath[root.Length..]))
        {
            var directory = new DirectoryInfo(Path.Combine(resolved, segment));
            if (!directory.Exists) return null;
            if (directory.LinkTarget is not { } target)
            {
                resolved = directory.FullName;
                continue;
            }

            if (symlinkBudget-- <= 0 || HasDotSegments(target)) return null;
            var targetPath = Path.IsPathFullyQualified(target)
                ? target
                : Path.IsPathRooted(target) ? null : Path.Combine(resolved, target);
            if (targetPath is null || ResolveExistingDirectory(targetPath, ref symlinkBudget) is not { } physical)
                return null;
            resolved = physical;
        }
        return resolved;
    }
}
