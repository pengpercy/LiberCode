using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitBusyOwnerTests
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task SameTitleFromDistinctIdsIsNotAnotherPathOfTheFirstOwner()
    {
        var nested = Path.Combine(_root, "inner");
        var calls = new List<string>();
        var service = Observe(directory =>
        {
            calls.Add(directory);
            return directory == nested ? _root : directory;
        });
        var first = new GitBusyCheckout(_root, "same") { ThreadId = "first" };
        var second = first with { WorkingDirectory = nested, ThreadId = "second" };
        var result = await service.SwitchBranchWhenIdleAsync(_root, "next", () =>
            [first, first with { WorkingDirectory = nested }, second, new(_root, "later") { ThreadId = "third" }], () => true);
        Assert.False(result.Switched);
        Assert.Equal("same", result.BlockingThreadTitle);
        Assert.Equal("same", result.SecondBlockingThreadTitle);
        Assert.Equal(new[] { _root, nested }, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SecondLookupCannotReportOwnersAfterChangingVisitOrRunIdentity(bool changeVisit)
    {
        var current = true;
        var owner = new GitBusyCheckout(_root, "first") { ThreadId = "id" };
        var next = owner with { WorkingDirectory = Path.Combine(_root, "src"), ThreadTitle = "second", ThreadId = "other" };
        var result = await Observe(directory =>
        {
            if (directory != _root)
            {
                if (changeVisit) current = false;
                else next = next with { ThreadId = "replacement" };
            }
            return _root;
        }).SwitchBranchWhenIdleAsync(_root, "next", () => [owner, next], () => current);
        Assert.True(result.WorkspaceChanged);
        Assert.False(result.Switched);
        Assert.Null(result.BlockingThreadTitle);
        Assert.Null(result.SecondBlockingThreadTitle);
    }

    [Fact]
    public async Task ExtraOwnerBudgetNeverReleasesTheOriginalBlockOrBoundsTheMandatoryScan()
    {
        var count = 0;
        var service = Observe(directory => { count++; return directory; });
        var first = new GitBusyCheckout(_root, "blocking") { ThreadId = "owner" };
        var independent = Enumerable.Range(0, 40).Select(i => new GitBusyCheckout(
            Path.Combine(_root, $"child-{i}"), "unrelated") { ThreadId = $"child-{i}" }).ToArray();
        var bounded = await service.SwitchBranchWhenIdleAsync(_root, "next", () => [first, .. independent], () => true);
        Assert.Equal(17, count); // checkout + at most 16 additional root probes
        Assert.False(bounded.Switched);
        Assert.Equal("blocking", bounded.BlockingThreadTitle);
        Assert.Null(bounded.SecondBlockingThreadTitle);

        count = 0;
        var mandatory = await service.SwitchBranchWhenIdleAsync(_root, "next", () => [.. independent, first], () => true);
        Assert.Equal(41, count);
        Assert.False(mandatory.Switched);
        Assert.Equal("blocking", mandatory.BlockingThreadTitle);
    }

    private static GitWorkspaceService Observe(Func<string, string> root) =>
        new(new ProjectMachine(command: (directory, executable, args, _, _, token) =>
        {
            token.ThrowIfCancellationRequested();
            Assert.Equal("git", executable);
            Assert.Equal(new[] { "rev-parse", "--show-toplevel" }, args);
            return Task.FromResult((0, root(directory) + "\n", ""));
        }));
}
