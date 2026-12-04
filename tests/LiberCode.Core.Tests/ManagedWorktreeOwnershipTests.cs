using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

[Collection("Managed worktree integration")]
public sealed class ManagedWorktreeOwnershipTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("libercode-worktree-ownership-");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReusedPathWithSameBranchAndHeadIsNotTheRegisteredSourceWorktree(bool automatic)
    {
        var source = _temp.CreateSubdirectory("source").FullName;
        await Git(source, "init", "-b", "main");
        await Git(source, "config", "user.name", "Fixture");
        await Git(source, "config", "user.email", "fixture@example.invalid");
        await Git(source, "config", "commit.gpgsign", "false");
        await Git(source, "config", "core.hooksPath", Path.Combine(source, ".no-hooks"));
        await File.WriteAllTextAsync(Path.Combine(source, "tracked.txt"), "original commit\n");
        await Git(source, "add", ".");
        await Git(source, "commit", "-m", "base");
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var created = await new ManagedProjectWorktrees(storage).CreateAsync(source, new(), null, "fixture-reused", "main",
            CancellationToken.None);
        var checkout = Assert.Single(created.Checkouts);
        var original = Path.Combine(_temp.FullName, "moved-original");
        string head = await Git(checkout.Path, "rev-parse", "HEAD");

        // Model a disappeared managed directory whose former path another
        // checkout later occupies. This clone is from a temporary local path.
        Directory.Move(checkout.Path, original);
        await Git(_temp.FullName, "clone", "--no-hardlinks", "--branch", created.Branch, "--", source, checkout.Path);

        Assert.Equal(created.Branch, await Git(checkout.Path, "branch", "--show-current"));
        Assert.Equal(head, await Git(checkout.Path, "rev-parse", "HEAD"));
        Assert.Contains(await new GitWorkspaceService().ListWorktreesAsync(source), old =>
            old.Branch == created.Branch && ProjectMachine.Local.SamePath(old.Path, checkout.Path));

        var worktreeWriteCalls = 0;
        var audit = new ProjectMachine(command: (directory, executable, arguments, input, environment, token) =>
        {
            if (executable == "git" && arguments.Count >= 2 && arguments[0] == "worktree" && arguments[1] is "add" or "remove")
            {
                worktreeWriteCalls++;
                throw new InvalidOperationException("The fixture must not mutate either checkout after replacement.");
            }
            return ProjectMachine.Local.RunAsync(directory, executable, arguments, token, input, environment);
        });
        var manager = new ManagedProjectWorktrees(storage, audit);
        var rejected = await Assert.ThrowsAsync<IOException>(() => manager.RemoveAsync(created, new(),
            allowCustomCommand: true, CancellationToken.None, automatic));
        Assert.Contains("no longer matches the live repository and branch", rejected.Message);
        await Assert.ThrowsAsync<IOException>(() => manager.RestoreAsync(created, new(), CancellationToken.None));

        Assert.Equal(0, worktreeWriteCalls);
        Assert.Equal("original commit", (await File.ReadAllTextAsync(Path.Combine(checkout.Path, "tracked.txt"))).Trim());
        Assert.True(File.Exists(Path.Combine(original, "tracked.txt")));
        Assert.Equal(head, await Git(checkout.Path, "rev-parse", "HEAD"));
    }

    private static async Task<string> Git(string directory, params string[] args)
    {
        var result = await ProjectMachine.Local.RunAsync(directory, "git", args, CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.Trim();
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
