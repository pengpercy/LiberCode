namespace LiberCode.Core.Git;

public sealed partial class GitWorkspaceService
{
    // Confirm both registrations in the project's repository, not just the
    // presence of a local branch (which is visible from every linked checkout).
    public async Task<bool> ConfirmWorktreeNavigationAsync(string project, string directory,
        GitWorktreeEntry source, GitWorktreeEntry target, CancellationToken token)
    {
        if (_machine.IsRemote || source.Branch is null || target.Branch is null ||
            source.Branch == target.Branch || !_machine.IsAbsolute(project) || !_machine.IsAbsolute(directory) ||
            !_machine.IsAbsolute(source.Path) || !_machine.IsAbsolute(target.Path) ||
            source.HeadSha is not { } from || !IsFullObjectId(from) ||
            target.HeadSha is not { } to || !IsFullObjectId(to)) return false;

        var current = await ListCurrentWorktreesAsync(project, token);
        bool Confirmed(GitWorktreeEntry expected) =>
            current.Where(entry => entry.Branch == expected.Branch || _machine.SamePath(entry.Path, expected.Path))
                .Take(2).ToArray() is [var only] && only == expected;
        if (!Confirmed(source) || !Confirmed(target) ||
            await GetCommonGitDirectoryAsync(project, token) is not { } common) return false;

        async Task<bool> Owns(string cwd, GitWorktreeEntry expected) =>
            await ReadWorktreeOwnershipAsync(cwd, token) is { } owner &&
            _machine.SamePath(owner.Root, expected.Path) && _machine.SamePath(owner.CommonDirectory, common) &&
            owner.Reference == "refs/heads/" + expected.Branch;
        return await Owns(directory, source) && await Owns(target.Path, target);
    }
}
