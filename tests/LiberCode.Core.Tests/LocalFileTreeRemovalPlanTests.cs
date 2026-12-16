using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalFileTreeRemovalPlanTests
{
    private static readonly string Root = Path.GetFullPath("file-tree-planner-fixture");

    [Fact]
    public void ProjectsExactlyOneRecursiveRemovalAndKeepsPrefixSibling()
    {
        var before = Tree();
        var after = Removed(before);
        Assert.Equal(new LocalFileTreeRemoval("src", Rel("src", "a"), 0),
            LocalFileTreeRemovalPlan.TryCreate(before, after));
        Assert.True(after.ContainsKey(Rel("src", "ab")));
        Assert.Equal(before[Rel("src", "ab")], after[Rel("src", "ab")]);

        Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> frozenPrior = new()
        {
            [""] = [Entry("", "src", true)],
            ["src"] = [Entry("src", "a", true)],
            [Rel("src", "a")] = [Entry(Rel("src", "a"), "b", true), Entry(Rel("src", "a"), "c.ts", false)],
            [Rel("src", "a", "b")] = [],
        };
        Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> frozenAfter = new()
        {
            [""] = [Entry("", "src", true)],
            ["src"] = [],
        };
        Assert.Equal(new LocalFileTreeRemoval("src", Rel("src", "a"), 0),
            LocalFileTreeRemovalPlan.TryCreate(frozenPrior, frozenAfter));
    }

    [Fact]
    public void RejectsIncompleteSurvivorsMixedUpdatesAndNonDirectories()
    {
        var before = Tree();
        var ab = Rel("src", "ab");
        var after = Removed(before);
        after.Remove(ab);
        Assert.Null(LocalFileTreeRemovalPlan.TryCreate(before, after));

        after = Removed(before);
        after[ab] = [Entry(ab, "keep.ts", false), Entry(ab, "new.ts", false)];
        Assert.Null(LocalFileTreeRemovalPlan.TryCreate(before, after));

        after = Removed(before);
        after["src"] = [Entry("src", "peer", true), Entry("src", "ab", true)];
        Assert.Null(LocalFileTreeRemovalPlan.TryCreate(before, after));

        after = new(before) { [ab] = [] };
        Assert.Null(LocalFileTreeRemovalPlan.TryCreate(before, after));
        after = new(before);
        after.Remove("src");
        Assert.Null(LocalFileTreeRemovalPlan.TryCreate(before, after));
    }

    private static Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> Tree() => new()
    {
        [""] = [Entry("", "src", true)],
        ["src"] = [Entry("src", "a", true), Entry("src", "ab", true), Entry("src", "peer", true)],
        [Rel("src", "a")] = [Entry(Rel("src", "a"), "b", true), Entry(Rel("src", "a"), "c.ts", false)],
        [Rel("src", "a", "b")] = [],
        [Rel("src", "ab")] = [Entry(Rel("src", "ab"), "keep.ts", false)],
    };

    private static Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> Removed(
        Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> before)
    {
        Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> after = new(before)
        {
            ["src"] = [Entry("src", "ab", true), Entry("src", "peer", true)],
        };
        after.Remove(Rel("src", "a"));
        after.Remove(Rel("src", "a", "b"));
        return after;
    }

    private static string Rel(params string[] names) => Path.Combine(names);
    private static LocalFileTreeEntry Entry(string parent, string name, bool directory)
    {
        var relative = Rel(parent, name);
        return new(name, Path.Combine(Root, relative), relative, directory);
    }
}
