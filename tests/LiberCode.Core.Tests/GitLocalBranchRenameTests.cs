using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitLocalBranchRenameTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-rename-check-");
    private string Root => Path.Combine(_fixture.FullName, "repo");

    [Theory]
    [InlineData(129, "error: unknown option `exists'\nusage: git show-ref", GitBranchRenameStatus.UnsupportedRefProbe)]
    [InlineData(129, "error: unknown option '--exists'\r\n", GitBranchRenameStatus.UnsupportedRefProbe)]
    [InlineData(129, "error: unknown option 'other'", GitBranchRenameStatus.Refused)]
    [InlineData(129, "fatal: bad ref\nerror: unknown option 'exists'", GitBranchRenameStatus.Refused)]
    [InlineData(1, "error: unknown option 'exists'", GitBranchRenameStatus.Refused)]
    [InlineData(128, "fatal: bad ref", GitBranchRenameStatus.Refused)]
    public async Task UnknownRefProbeNeverAsksForConfirmation(int code, string diagnostic, GitBranchRenameStatus expected)
    {
        var confirmations = 0;
        var result = await GitLocalBranchRename.ReviewTargetAsync((code, "", diagnostic), "main", "new-name",
            () => true, (_, _) => { confirmations++; return Task.FromResult(true); });
        Assert.Equal(new GitBranchRenameResult(expected), result);
        Assert.Equal(0, confirmations);
    }

    [Fact]
    public async Task ExactCustomNameRefusesExistingTipAndNeverAppendsASuffix()
    {
        await Prepare();
        const string taken = "Julius/ABC-123", next = "Julius/ABC-124.v2";
        var tip = await Git("rev-parse", "HEAD");
        await Git("branch", taken);
        var collision = await Rename(taken);
        Assert.Equal(GitBranchRenameStatus.Collision, collision.Status);
        Assert.Null(collision.Branch);
        Assert.Equal("main", await Git("branch", "--show-current"));
        Assert.Equal(tip, await Git("rev-parse", "refs/heads/" + taken));
        Assert.Equal(new GitBranchRenameResult(GitBranchRenameStatus.Renamed, next), await Rename(next));
        Assert.Equal("refs/heads/" + next, await Git("symbolic-ref", "HEAD"));
        Assert.Equal(tip, await Git("rev-parse", "HEAD"));
        Assert.Equal($"refs/heads/{taken}\nrefs/heads/{next}",
            await Git("for-each-ref", "--format=%(refname)", "refs/heads"));
    }

    [Theory]
    [InlineData("review  fix")]
    [InlineData("x ")]
    [InlineData("refs/remotes/origin/main")]
    [InlineData("refs/heads/next")]
    [InlineData("Main")]
    [InlineData("@{-1}")]
    public void NoNormalizationOrReferenceExpressions(string candidate) =>
        Assert.False(GitLocalBranchRename.CanRequest("main", candidate));

    [Fact]
    public async Task UnbornAndDetachedAreNeverOfferedForReview()
    {
        await Prepare(unborn: true);
        var confirmations = 0;
        Task<bool> Confirm() { confirmations++; return Task.FromResult(true); }
        Assert.Equal(GitBranchRenameStatus.Refused, (await Rename("rename", Confirm)).Status);
        await Git("commit", "--allow-empty", "-qm", "first");
        await Git("switch", "--detach");
        Assert.Equal(GitBranchRenameStatus.Refused, (await Rename("rename", Confirm)).Status);
        Assert.Equal(0, confirmations);
        Assert.Equal("", await Git("branch", "--show-current"));
    }

    [Theory]
    [InlineData("tip")]
    [InlineData("checkout")]
    [InlineData("visit")]
    [InlineData("target")]
    [InlineData("busy")]
    public async Task CannotUseAStaleConfirmation(string change)
    {
        await Prepare();
        await Git("branch", "other");
        var selected = true;
        var confirmed = 0;
        var inspected = 0;
        string tip = await Git("rev-parse", "HEAD");
        var result = await GitLocalBranchRename.RenameAsync(Root, "main", "new-name", () => selected, () =>
        {
            // The final synchronous busy check must also be covered by owner revalidation.
            Assert.True(WorktreeManager.IsLocalRepositoryMutationActive(Path.Combine(Root, ".git")));
            inspected++;
            if (inspected == 2 && change == "visit") selected = false;
            if (inspected == 2 && change == "busy") return [new GitBusyCheckout(Root, "worker")];
            return [];
        }, async (current, next) =>
        {
            Assert.Equal(("main", "new-name"), (current, next));
            Assert.False(WorktreeManager.IsLocalRepositoryMutationActive(Path.Combine(Root, ".git")));
            confirmed++;
            if (change == "tip")
            {
                await Git("commit", "--allow-empty", "-qm", "another");
                tip = await Git("rev-parse", "HEAD");
            }
            if (change == "checkout") await Git("switch", "other");
            if (change == "target") await Git("branch", "new-name");
            return true;
        }, CancellationToken.None);
        Assert.Equal(1, confirmed);
        Assert.Equal(change == "target" ? GitBranchRenameStatus.Collision : GitBranchRenameStatus.Refused, result.Status);
        Assert.Equal(change == "checkout" ? "other" : "main", await Git("branch", "--show-current"));
        Assert.Equal(tip, await Git("rev-parse", "refs/heads/main"));
        Assert.Equal(change == "target" ? tip : "", await Git("for-each-ref", "--format=%(objectname)", "refs/heads/new-name"));
        if (change is "visit" or "busy") Assert.Equal(2, inspected);
    }

    [Fact]
    public async Task NestedBusyOwnerAndALinkedCheckoutAreNeverRenamed()
    {
        await Prepare();
        var nested = Directory.CreateDirectory(Path.Combine(Root, "nested")).FullName;
        Assert.Equal(GitBranchRenameStatus.Refused, (await Rename("new-name", busy: nested)).Status);
        var child = Path.Combine(_fixture.FullName, "child");
        await Git("worktree", "add", "-qb", "other", "--", child);
        Assert.Equal(GitBranchRenameStatus.Refused, (await Rename("new-name", busy: child)).Status);
        Assert.Equal(GitBranchRenameStatus.Refused, (await Rename("new-name")).Status);
        Assert.Equal(GitBranchRenameStatus.Refused, (await GitLocalBranchRename.RenameAsync(child, "other", "child-renamed",
            () => true, () => [], (_, _) => Task.FromResult(true), CancellationToken.None)).Status);
        Assert.Equal("main", await Git("branch", "--show-current"));
        Assert.Equal("other", await Git("-C", child, "branch", "--show-current"));
    }

    private Task<GitBranchRenameResult> Rename(string target, Func<Task<bool>>? confirm = null, string? busy = null) =>
        GitLocalBranchRename.RenameAsync(Root, "main", target, () => true,
            () => busy is null ? [] : [new GitBusyCheckout(busy, "busy")],
            (_, _) => confirm?.Invoke() ?? Task.FromResult(true), CancellationToken.None);

    private async Task Prepare(bool unborn = false)
    {
        Directory.CreateDirectory(Root);
        await Git("init", "-qb", "main");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.hooksPath", Path.Combine(_fixture.FullName, "no-hooks"));
        if (!unborn) await Git("commit", "--allow-empty", "-qm", "first");
    }

    private async Task<string> Git(params string[] args)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var start = new ProcessStartInfo("git") { WorkingDirectory = Root };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var result = await ProjectMachine.RunProcessAsync(start, null, limit.Token);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n').Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
