using LiberCode.Core.Git;

namespace LiberCode.Core.Projects;

public static class ScheduledCheckoutIdentity
{
    // A URL match is not proof of common checkout ownership. Stale registrations
    // can still point at an unrelated repository now present at the same path.
    public static async Task<GitWorktreeEntry?> FindAsync(ProjectMachine machine, string project,
        string checkout, CancellationToken token)
    {
        if (!machine.IsAbsolute(project) || !machine.IsAbsolute(checkout) ||
            !await machine.DirectoryExistsAsync(checkout, token)) return null;

        var git = new GitWorkspaceService(machine);
        if (!await git.IsCheckoutRootAsync(checkout, checkout, token) ||
            await git.GetCommonGitDirectoryAsync(project, token) is not { } projectGit ||
            await git.GetCommonGitDirectoryAsync(checkout, token) is not { } checkoutGit ||
            !machine.SamePath(projectGit, checkoutGit))
            return null;

        return (await git.ListWorktreesAsync(project, token)).FirstOrDefault(entry =>
            machine.PathComparer.Equals(entry.Path, checkout) && entry.HeadSha is { Length: > 0 });
    }
}
