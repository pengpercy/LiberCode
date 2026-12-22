using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitDefaultCleanAheadReceiptTests : IDisposable
{
    private readonly DirectoryInfo _sandbox = Directory.CreateTempSubdirectory("lc-default-ahead-receipt-");
    private string _checkout = "", _endpoint = "", _other = "", _tree = "", _base = "", _tip = "";

    [Fact]
    public async Task TrackedCleanAheadReceiptMatchesOnlyExistingTipAndObservedEndpoint()
    {
        await InitializeAsync();
        var snapshot = await ObserveAsync();
        var receipt = Assert.IsType<GitDefaultPublication>(await InspectAsync(snapshot));
        Assert.True(receipt.PushExisting);
        Assert.Equal(false, receipt.HasChanges);
        var publication = new GitQuickPublication();
        var reviewed = Assert.IsType<GitQuickPublicationPlan>((await publication.PrepareAsync(_checkout, includeCommit: false)).Plan);
        Assert.Null(reviewed.Staged);
        Assert.Equal(_tip, reviewed.CurrentCommit);
        Assert.Equal("refs/heads/main", reviewed.Branch);
        Assert.Equal("origin", reviewed.Remote);
        Assert.Equal("refs/heads/main", reviewed.RemoteBranch);
        Assert.Equal(_endpoint, reviewed.Endpoint);
        Assert.True(receipt.Matches(reviewed));

        await Git("remote", "set-url", "--push", "origin", _other);
        var replacement = Assert.IsType<GitQuickPublicationPlan>((await publication.PrepareAsync(_checkout, includeCommit: false)).Plan);
        Assert.Equal(_other, replacement.Endpoint);
        Assert.False(receipt.Matches(replacement));
        var fresh = Assert.IsType<GitDefaultPublication>(await InspectAsync(await ObserveAsync()));
        Assert.True(fresh.PushExisting);
        Assert.False(fresh.Matches(reviewed));
        Assert.True(fresh.Matches(replacement));
        await UnchangedAsync();
    }

    [Fact]
    public async Task ChangedWorktreeOrDivergentDefaultCannotFreshenCleanPushReceipt()
    {
        await InitializeAsync();
        var snapshot = await ObserveAsync();
        Assert.True(Assert.IsType<GitDefaultPublication>(await InspectAsync(snapshot)).PushExisting);
        var untracked = Path.Combine(_checkout, "local-only.txt");
        await File.WriteAllTextAsync(untracked, "never stage");
        Assert.Null(await InspectAsync(snapshot));
        Assert.Equal("?? local-only.txt", await Git("status", "--porcelain=v1"));
        Assert.Equal("never stage", await File.ReadAllTextAsync(untracked));
        File.Delete(untracked);

        // Move only the cached tracking ref to a competing local object.
        var divergent = await SeedCommitAsync(_base, "other side");
        await Git("update-ref", "refs/remotes/origin/main", divergent);
        var changed = await ObserveAsync();
        Assert.Equal(1, changed.Tracking?.Ahead);
        Assert.Equal(1, changed.Tracking?.Behind);
        Assert.Null(await InspectAsync(changed));
        Assert.Equal(_tip, await Git("rev-parse", "HEAD"));
        Assert.Equal(divergent, await Git("rev-parse", "refs/remotes/origin/main"));
        Assert.Empty(await Git("status", "--porcelain=v1"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_endpoint));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_other));
    }

    [Fact]
    public async Task CachedDefaultWithoutUpstreamDoesNotInferPublication()
    {
        await InitializeAsync();
        await Git("branch", "--unset-upstream");
        var snapshot = await ObserveAsync();
        Assert.Equal(false, snapshot.HasUpstream);
        Assert.Null(snapshot.UpstreamRef);
        Assert.Null(snapshot.Tracking);
        Assert.Equal("refs/remotes/origin/main", snapshot.DefaultRef);
        Assert.Equal(_base, snapshot.DefaultTip);
        Assert.Equal(_base, snapshot.OwnRemoteTip);
        Assert.Equal(1, snapshot.AheadOfDefault);
        Assert.Null(await InspectAsync(snapshot));
        Assert.Equal(GitQuickPublicationStatus.TargetUnavailable,
            (await new GitQuickPublication().PrepareAsync(_checkout, includeCommit: false)).Status);
        await UnchangedAsync();
    }

    private async Task InitializeAsync()
    {
        _checkout = _sandbox.CreateSubdirectory("work").FullName;
        _endpoint = _sandbox.CreateSubdirectory("offline-target").FullName;
        _other = _sandbox.CreateSubdirectory("other-offline-target").FullName;
        await Git("init", "-qb", "main");
        await Git("config", "core.hooksPath", Path.Combine(_sandbox.FullName, "no-hooks"));
        _tree = await SeedAsync("tree", "");
        _base = await SeedCommitAsync(null, "base");
        _tip = await SeedCommitAsync(_base, "ahead");
        await Git("update-ref", "refs/heads/main", _tip);
        await Git("remote", "add", "origin", _endpoint);
        await Git("update-ref", "refs/remotes/origin/main", _base);
        await Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
        await Git("branch", "--set-upstream-to=origin/main");
        Assert.Empty(await Git("status", "--porcelain=v1"));
    }

    private Task<string> SeedCommitAsync(string? parent, string subject)
    {
        const string who = "Fixture <fixture@example.invalid> 1700000000 +0000";
        return SeedAsync("commit", $"tree {_tree}\n{(parent is null ? "" : $"parent {parent}\n")}author {who}\ncommitter {who}\n\n{subject}\n");
    }

    private async Task<string> SeedAsync(string type, string contents)
    {
        var input = Path.Combine(_sandbox.FullName, "seed");
        await File.WriteAllTextAsync(input, contents);
        return await Git("hash-object", "-w", "-t", type, input);
    }

    private async Task<GitShippingBranchSnapshot> ObserveAsync() =>
        Assert.IsType<GitShippingBranchSnapshot>(
            await new GitWorkspaceService().ObserveShippingBranchAsync(_checkout, "main", CancellationToken.None));

    private Task<GitDefaultPublication?> InspectAsync(GitShippingBranchSnapshot snapshot) =>
        GitQuickPublication.ObserveDefaultPublicationAsync(_checkout, snapshot, snapshot.Tracking, CancellationToken.None);

    private async Task UnchangedAsync()
    {
        Assert.Equal(_tip, await Git("rev-parse", "HEAD"));
        Assert.Equal(_base, await Git("rev-parse", "refs/remotes/origin/main"));
        Assert.Empty(await Git("ls-files", "--stage"));
        Assert.Empty(await Git("status", "--porcelain=v1"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_endpoint));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_other));
    }

    private async Task<string> Git(params string[] args)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await ProjectMachine.Local.RunAsync(_checkout, "git", args, limit.Token, environment: new Dictionary<string, string>
        {
            ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
            ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_NO_LAZY_FETCH"] = "1", ["GIT_OPTIONAL_LOCKS"] = "0",
            ["GIT_TERMINAL_PROMPT"] = "0"
        });
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    public void Dispose() => _sandbox.Delete(recursive: true);
}
