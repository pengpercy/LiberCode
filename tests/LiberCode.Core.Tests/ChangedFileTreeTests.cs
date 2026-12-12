using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ChangedFileTreeTests
{
    [Fact]
    public void FoldersPrecedeFilesAndAggregateEachLeafOnce()
    {
        var rows = ChangedFileTree.Build<string>([
            ("src/index.ts", 2, 1, "index"),
            ("src/components/Button.tsx", 4, 2, "button"),
            ("README.md", 1, 0, "readme")]);
        Assert.Equal(new ChangedFileNode<string>[]
        {
            new("src", "src", 0, 6, 3, null),
            new("components", "src/components", 1, 4, 2, null),
            new("Button.tsx", "src/components/Button.tsx", 2, 4, 2, "button"),
            new("index.ts", "src/index.ts", 1, 2, 1, "index"),
            new("README.md", "README.md", 0, 1, 0, "readme")
        }, rows);
    }

    [Fact]
    public void ChainCompactionStopsAtBothBranchesAndSiblingFiles()
    {
        var branches = ChangedFileTree.Build<string>([
            ("src/a/b/first.ts", 1, 0, "first"),
            ("src/c/d/second.ts", 2, 0, "second")]);
        Assert.Equal(new[] { "src", "a/b", "first.ts", "c/d", "second.ts" }, branches.Select(row => row.Name));
        Assert.Equal(new[] { "src", "src/a/b", "src/c/d" }, branches.Where(r => r.File is null).Select(r => r.Path));
        var mixed = ChangedFileTree.Build<string>([
            ("apps/server/src/index.ts", 2, 1, "index"),
            ("apps/server/main.ts", 4, 0, "main")]);
        Assert.Equal(new ChangedFileNode<string>[]
        {
            new("apps/server", "apps/server", 0, 6, 1, null),
            new("src", "apps/server/src", 1, 2, 1, null),
            new("index.ts", "apps/server/src/index.ts", 2, 2, 1, "index"),
            new("main.ts", "apps/server/main.ts", 1, 4, 0, "main")
        }, mixed);
    }

    [Fact]
    public void EqualCaptionsRetainBothOriginalObjectsAndUseWideTotals()
    {
        var a = new object();
        var b = new object();
        var rows = ChangedFileTree.Build<object>([("dir/a", int.MaxValue, 1, a), ("dir/a", 3, 2, b)]);
        Assert.Equal(int.MaxValue + 3L, rows[0].Added);
        Assert.Equal(3, rows.Count);
        Assert.Contains(rows, row => ReferenceEquals(row.File, a));
        Assert.Contains(rows, row => ReferenceEquals(row.File, b));
    }
}
