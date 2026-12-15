using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

/// <summary>Pure path projection for a default branch already present in the main checkout; not Git or conversation authority.</summary>
public sealed record BranchCheckoutReturn(string CheckoutDirectory, string? NextWorktreePath,
    bool ReuseExistingWorktree, bool StaysInActiveCheckout)
{
    public static BranchCheckoutReturn? Resolve(string projectDirectory, string? activeWorktreePath,
        string? projectCheckoutRoot, bool isDefault, string? branchWorktreePath)
    {
        if (!isDefault || !TryLocalPath(projectDirectory, out var directory) ||
            !TryLocalPath(branchWorktreePath, out var target)) return null;
        if (projectCheckoutRoot is not null && (!TryLocalPath(projectCheckoutRoot, out var reported) ||
            !ProjectWorkspace.PathComparer.Equals(reported, target))) return null;
        if (activeWorktreePath is not null && (!TryLocalPath(activeWorktreePath, out var active) ||
            ProjectWorkspace.PathComparer.Equals(target, active))) return null;
        if (!ProjectWorkspace.PathComparer.Equals(directory, target) && !ProjectWorkspace.ContainsFolder(target, directory))
            return null;
        return new(target, null, ReuseExistingWorktree: true, StaysInActiveCheckout: activeWorktreePath is null);
    }

    private static bool TryLocalPath(string? input, out string full)
    {
        full = "";
        if (string.IsNullOrEmpty(input) || input.Any(char.IsControl) || input.Contains("://", StringComparison.Ordinal) ||
            input.StartsWith("//", StringComparison.Ordinal) || input.StartsWith(@"\\", StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(input)) return false;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input)); }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return false; }
        return true;
    }
}
