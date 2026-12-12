using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class DiffReviewOrderTests
{
    [Fact]
    public void LateTestsFollowTheFirstAppearanceOfEachDirectory()
    {
        string[] raw = ["server/device/Host.ts", "web/settings.ts", "server/ws.ts",
            "server/device/Host.test.ts", "web/settings.test.ts"];
        var ordered = DiffReviewOrder.GroupByDirectory(raw, static path => path);
        Assert.Equal(new[] { raw[0], raw[3], raw[2], raw[1], raw[4] }, ordered);
        Assert.Equal("web/settings.ts", raw[1]);
    }

    [Fact]
    public void SamePathEntriesKeepTheirOwnIdentityAndCaseDistinctFoldersStaySeparate()
    {
        var deleted = new GitFileDiffEntry("D", "Z/AGENTS.md", 0, 1, []);
        var added = new GitFileDiffEntry("A", "Z/AGENTS.md", 1, 0, []);
        var lower = new GitFileDiffEntry("M", "z/a.ts", 0, 0, []);
        var root = new GitFileDiffEntry("M", "README.md", 0, 0, []);
        var rows = DiffReviewOrder.GroupByDirectory(new[] { deleted, lower, root, added }, item => item.RelativePath);
        Assert.Same(deleted, rows[0]);
        Assert.Same(added, rows[1]);
        Assert.Same(lower, rows[2]);
        Assert.Same(root, rows[3]);
    }

    [Fact]
    public void DeepGitPathsDoNotRecurseAndBackslashesAreLiteral()
    {
        var prefix = string.Concat(Enumerable.Repeat("d/", 2048));
        string[] raw = [prefix + "z.ts", @"d\other.ts", prefix + "a.ts"];
        Assert.Equal(new[] { raw[0], raw[2], raw[1] }, DiffReviewOrder.GroupByDirectory(raw, static path => path));
    }
}
