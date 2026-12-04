using LiberCode.Core.Git;

namespace LiberCode.Core.Projects;

/// <summary>Checks explicit worktree choices without substituting the project's default checkout.</summary>
public static class WorktreeRepositorySelection
{
    public static bool HasMissingRepository(IEnumerable<string> selected, IEnumerable<string> eligible, StringComparer comparer)
    {
        var available = eligible.ToHashSet(comparer);
        return selected.Any(path => !available.Contains(path));
    }

    internal static async Task VerifyIndependentCheckoutsAsync(IEnumerable<string> repositories,
        ProjectMachine machine, GitWorkspaceService git, CancellationToken cancellationToken)
    {
        var commonDirectories = new HashSet<string>(machine.PathComparer);
        foreach (var path in repositories)
        {
            var root = await git.GetRepositoryRootAsync(path, cancellationToken);
            if (root is null || root.Contains('\n') || root.Contains('\r') || !machine.SamePath(root, path))
                throw new IOException("A selected repository is no longer an independent Git checkout. Review the repository selection.");
            var common = await git.GetCommonGitDirectoryAsync(path, cancellationToken);
            if (common is null)
                throw new IOException("Cannot verify the Git directory of a selected repository. Review the repository selection.");
            if (!commonDirectories.Add(common))
                throw new IOException("Selected paths share one Git repository. Choose only one of its checkouts.");
        }
    }
}
