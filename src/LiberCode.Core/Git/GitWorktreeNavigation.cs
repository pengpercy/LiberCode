namespace LiberCode.Core.Git;

public sealed partial class GitWorkspaceService
{
    // A linked checkout has a .git file, not the main checkout's ordinary .git directory.
    // Bind the projected default to today's stored repository identity before showing or using it.
    public async Task<bool> IsDefaultMainWorktreeAsync(string projectDirectory, GitWorktreeEntry target, CancellationToken token)
    {
        try
        {
            if (_machine.IsRemote || target.Branch is null || !_machine.IsAbsolute(target.Path) ||
                await GetRepositoryRootAsync(projectDirectory, token) is not { } checkout ||
                !_machine.SamePath(checkout, target.Path)) return false;
            var dotGit = Path.Combine(target.Path, ".git");
            if (!Directory.Exists(dotGit) ||
                (File.GetAttributes(dotGit) & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
                await ReadWorktreeOwnershipAsync(projectDirectory, token) is not { } owner ||
                !_machine.SamePath(owner.Root, target.Path) || !_machine.SamePath(owner.CommonDirectory, dotGit) ||
                owner.Reference != "refs/heads/" + target.Branch) return false;
            var choices = await ListDiffBaseReferencesAsync(projectDirectory, token);
            return choices.Any(choice => choice.IsDefault && choice.FullName == owner.Reference);
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            // A disappearing main checkout must not hide other available picker entries.
            return false;
        }
    }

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
