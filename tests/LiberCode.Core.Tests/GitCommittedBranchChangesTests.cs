using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitCommittedBranchChangesTests : IDisposable
{
    private const string BaseReference = "refs/heads/main";
    private const string FeatureReference = "refs/heads/feature/rebased";
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-committed-changes-");
    private string Root => _fixture.FullName;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangesDoesNotShowNewerBaseCommitsAsDeletions(bool rebase)
    {
        var (common, baseTip, _) = await SetUpDivergedFeatureAsync(rebase);
        Assert.Equal(string.Empty, await Git("--no-optional-locks", "status", "--porcelain=v1"));
        Assert.Equal(rebase, File.Exists(Path.Combine(Root, "upstream.txt")));
        Assert.Equal(rebase ? string.Empty : "D\tupstream.txt",
            await Git("diff", "--name-status", BaseReference, "HEAD", "--", "upstream.txt"));

        var snapshot = await new GitWorkspaceService().GetWorkspaceFileDiffSnapshotAsync(Root, BaseReference,
            CancellationToken.None);

        Assert.True(snapshot.IsAvailable);
        Assert.False(snapshot.IsIncomplete);
        Assert.Equal(rebase ? baseTip : common, snapshot.BaselineObject);
        AssertFeatureIsOnlyChange(snapshot.Entries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommittedBranchChangesExcludeAndPreserveWorkspaceDirt(bool rebase)
    {
        var (common, baseTip, head) = await SetUpDivergedFeatureAsync(rebase);
        await Put("staged.txt", "staged edits\n");
        await Git("add", "--", "staged.txt");
        await Put("working.txt", "unstaged edits\n");
        await Put("feature.txt", "local edits\nthat are not committed\n");
        await Put("untracked.txt", "untracked edits\n");
        var dirt = await Git("--no-optional-locks", "status", "--porcelain=v1", "--untracked-files=all");
        Assert.Contains(" M feature.txt", dirt);
        Assert.Contains("M  staged.txt", dirt);
        Assert.Contains(" M working.txt", dirt);
        Assert.Contains("?? untracked.txt", dirt);
        var index = Path.Combine(Root, ".git", "index");
        var indexBytes = await File.ReadAllBytesAsync(index);

        var result = Assert.IsType<GitCommittedBranchChanges>(
            await new GitWorkspaceService().ReadCommittedBranchChangesAsync(Root, BaseReference));

        Assert.Equal(BaseReference, result.BaseReference);
        Assert.Equal(baseTip, result.BaseTip);
        Assert.Equal(rebase ? baseTip : common, result.MergeBase);
        Assert.Equal(head, result.Head);
        AssertFeatureIsOnlyChange(result.Files);
        Assert.Equal(indexBytes, await File.ReadAllBytesAsync(index));
        Assert.Equal(dirt, await Git("--no-optional-locks", "status", "--porcelain=v1", "--untracked-files=all"));
        Assert.Equal(FeatureReference, await Git("symbolic-ref", "HEAD"));
        Assert.Equal(head, await Git("rev-parse", "HEAD"));
        Assert.Equal(baseTip, await Git("rev-parse", BaseReference));
        Assert.Equal("staged edits", await Git("show", ":staged.txt"));
        Assert.Equal("local edits\nthat are not committed\n", await Read("feature.txt"));
        Assert.Equal("staged edits\n", await Read("staged.txt"));
        Assert.Equal("unstaged edits\n", await Read("working.txt"));
        Assert.Equal("untracked edits\n", await Read("untracked.txt"));
    }

    [Fact]
    public async Task ExactBaseWithoutCommitsDoesNotFallBackToDirtOrAnUnrelatedRef()
    {
        await InitializeAsync();
        await Put("working.txt", "unstaged edits\n");
        await Put("untracked.txt", "untracked edits\n");
        var service = new GitWorkspaceService();

        var same = Assert.IsType<GitCommittedBranchChanges>(
            await service.ReadCommittedBranchChangesAsync(Root, BaseReference));
        Assert.Equal(same.BaseTip, same.MergeBase);
        Assert.Equal(same.Head, same.MergeBase);
        Assert.Empty(same.Files);
        Assert.Null(await service.ReadCommittedBranchChangesAsync(Root, "refs/heads/nonexistent"));
        Assert.Null(await service.ReadCommittedBranchChangesAsync(Root, "HEAD"));
    }

    private static void AssertFeatureIsOnlyChange(IReadOnlyList<GitFileDiffEntry> entries)
    {
        var feature = Assert.Single(entries);
        Assert.Equal(("feature.txt", "A", (string?)null, 1, 0),
            (feature.RelativePath, feature.Status, feature.PreviousPath, feature.AddedLines, feature.RemovedLines));
    }

    private async Task<(string Common, string BaseTip, string Head)> SetUpDivergedFeatureAsync(bool rebase)
    {
        await InitializeAsync();
        var common = await Git("rev-parse", "HEAD");
        await Git("switch", "-c", "feature/rebased");
        await Put("feature.txt", "feature\n");
        await Git("add", "--", "feature.txt");
        await Git("commit", "-qm", "feature work");
        await Git("switch", "main");
        await Put("upstream.txt", "upstream\n");
        await Git("add", "--", "upstream.txt");
        await Git("commit", "-qm", "base moves");
        var baseTip = await Git("rev-parse", "HEAD");
        await Git("switch", "feature/rebased");
        if (rebase) await Git("rebase", "main");

        var head = await Git("rev-parse", "HEAD");
        return (common, baseTip, head);
    }

    private async Task InitializeAsync()
    {
        await Git("init", "-qb", "main");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.autocrlf", "false");
        await Git("config", "core.hooksPath", Path.Combine(Root, ".git", "no-hooks"));
        await Put("staged.txt", "staged base\n");
        await Put("working.txt", "working base\n");
        await Git("add", "--", "staged.txt", "working.txt");
        await Git("commit", "-qm", "base");
    }

    private Task Put(string name, string content) => File.WriteAllTextAsync(Path.Combine(Root, name), content);

    private Task<string> Read(string name) => File.ReadAllTextAsync(Path.Combine(Root, name));

    private async Task<string> Git(params string[] args)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var command = new ProcessStartInfo("git") { WorkingDirectory = Root };
        foreach (var name in command.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            command.Environment.Remove(name);
        command.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        command.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        command.Environment["GIT_ALLOW_PROTOCOL"] = "";
        foreach (var arg in args) command.ArgumentList.Add(arg);
        var (code, output, error) = await ProjectMachine.RunProcessAsync(command, null, budget.Token);
        Assert.True(code == 0, $"git {string.Join(" ", args)} failed: {error}");
        return output.TrimEnd('\r', '\n');
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
