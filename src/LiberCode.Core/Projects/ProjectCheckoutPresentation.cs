using LiberCode.Core.Git;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Projects;

/// <summary>Changes only the displayed checkout association, never the registered worktree.</summary>
public static class ProjectCheckoutPresentation
{
    public static IReadOnlyList<GitWorktreeEntry> ForSettings(IReadOnlyList<GitWorktreeEntry> checkouts, bool isRemote) =>
        ForSettings(checkouts, isRemote, LocalPdfPreviewSource.IsLocalMount, File.GetAttributes);

    internal static IReadOnlyList<GitWorktreeEntry> ForSettings(IReadOnlyList<GitWorktreeEntry> checkouts, bool isRemote,
        Func<string, bool> isLocalMount, Func<string, FileAttributes> attributes)
    {
        if (isRemote) return checkouts;
        return checkouts.Select(checkout => checkout.Branch is { Length: > 0 } &&
                IsConfirmedMissing(checkout.Path, isLocalMount, attributes)
            ? checkout with { Path = "" } : checkout).ToArray();
    }

    private static bool IsConfirmedMissing(string path, Func<string, bool> isLocalMount, Func<string, FileAttributes> attributes)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith("//", StringComparison.Ordinal) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) || path.Any(char.IsControl)) return false;

        try
        {
            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!ProjectWorkspace.PathComparer.Equals(normalized, Path.TrimEndingDirectorySeparator(path)) ||
                !isLocalMount(normalized) || Path.GetDirectoryName(normalized) is not { } parent) return false;

            // An inaccessible parent or a link could mean the checkout is only
            // temporarily unreachable, not missing. Only confirm an absent leaf.
            for (string? directory = parent; directory is not null; directory = Path.GetDirectoryName(directory))
            {
                var flags = attributes(directory);
                if ((flags & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) !=
                    FileAttributes.Directory) return false;
            }

            try { _ = attributes(normalized); }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
