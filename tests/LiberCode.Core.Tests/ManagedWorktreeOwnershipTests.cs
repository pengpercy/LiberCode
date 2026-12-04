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
        var readiness = await Assert.ThrowsAsync<IOException>(() => manager.IsPresentAsync(created, default));
        Assert.Contains("no longer matches the live repository and branch", readiness.Message);
        var rejected = await Assert.ThrowsAsync<IOException>(() => manager.RemoveAsync(created, new(),
            allowCustomCommand: true, CancellationToken.None, automatic));
        Assert.Contains("no longer matches the live repository and branch", rejected.Message);
        await Assert.ThrowsAsync<IOException>(() => manager.RestoreAsync(created, new(), CancellationToken.None));

        Assert.Equal(0, worktreeWriteCalls);
        Assert.Equal("original commit", (await File.ReadAllTextAsync(Path.Combine(checkout.Path, "tracked.txt"))).Trim());
        Assert.True(File.Exists(Path.Combine(original, "tracked.txt")));
        Assert.Equal(head, await Git(checkout.Path, "rev-parse", "HEAD"));
    }

    [Fact]
    public async Task ReadOnlyPresenceDoesNotAcceptAReplacementAfterGitRenamesAWorktree()
    {
        var source = _temp.CreateSubdirectory("source").FullName;
        await Git(source, "init", "-b", "main");
        await Git(source, "config", "user.name", "Fixture");
        await Git(source, "config", "user.email", "fixture@example.invalid");
        await Git(source, "config", "commit.gpgsign", "false");
        await Git(source, "config", "core.hooksPath", Path.Combine(source, ".no-hooks"));
        await File.WriteAllTextAsync(Path.Combine(source, "tracked.txt"), "content from the common commit");
        await Git(source, "add", "--", "tracked.txt");
        await Git(source, "commit", "-m", "base");

        var storage = _temp.CreateSubdirectory("worktrees").FullName;
        var record = await new ManagedProjectWorktrees(storage).CreateAsync(source, new(), null, "fixture-move", "main", default);
        var checkout = Assert.Single(record.Checkouts);
        var reads = new List<string>();
        var audit = new ProjectMachine(command: (directory, executable, arguments, input, environment, token) =>
        {
            Assert.Equal("git", executable);
            Assert.True(arguments[0] == "rev-parse" || arguments.Take(2).SequenceEqual(["worktree", "list"]),
                "Presence validation may only read Git ownership and registration.");
            reads.Add(arguments[0]);
            return ProjectMachine.Local.RunAsync(directory, executable, arguments, token, input, environment);
        });
        var manager = new ManagedProjectWorktrees(storage, audit);
        Assert.True(await manager.IsPresentAsync(record, default));

        var renamed = Path.Combine(storage, "renamed-fixture");
        await Git(source, "worktree", "move", "--", checkout.Path, renamed);
        Assert.False(await manager.IsPresentAsync(record, default));

        await Git(_temp.FullName, "clone", "--no-hardlinks", "--branch", record.Branch, "--", source, checkout.Path);
        Assert.Equal(await Git(renamed, "rev-parse", "HEAD"), await Git(checkout.Path, "rev-parse", "HEAD"));
        Assert.Equal(record.Branch, await Git(checkout.Path, "branch", "--show-current"));
        var registration = await Git(source, "worktree", "list", "--porcelain");
        var error = await Assert.ThrowsAsync<IOException>(() => manager.IsPresentAsync(record, default));
        Assert.Contains("Git does not own the expected checkout", error.Message);
        Assert.Contains("worktree", reads);
        Assert.Contains("rev-parse", reads);
        var restore = await Assert.ThrowsAsync<IOException>(() =>
            manager.RestoreAsync(record with { UsesCustomLayout = true }, new(), default));
        Assert.Equal(error.Message, restore.Message);
        Assert.Equal(registration, await Git(source, "worktree", "list", "--porcelain"));
        Assert.Equal("content from the common commit", await File.ReadAllTextAsync(Path.Combine(checkout.Path, "tracked.txt")));
        Assert.Equal("content from the common commit", await File.ReadAllTextAsync(Path.Combine(renamed, "tracked.txt")));
    }

    private static async Task<string> Git(string directory, params string[] args)
    {
        var result = await ProjectMachine.Local.RunAsync(directory, "git", args, CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.Trim();
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
