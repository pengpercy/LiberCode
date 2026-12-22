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
    public void RejectsIncompleteSurvivorsAndMixedUpdates()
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

        after = new(before);
        after.Remove("src");
        Assert.Null(LocalFileTreeRemovalPlan.TryCreate(before, after));
    }

    [Fact]
    public void ProjectsExactlyOneRemovedLeafWithoutPruningAnyDirectoryOrPrefixSibling()
    {
        var before = Tree();
        var parent = Rel("src", "ab");
        before[parent] = [Entry(parent, "keep.ts", false), Entry(parent, "keep.ts.bak", false)];
        Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> after = new(before)
        {
            [parent] = [Entry(parent, "keep.ts.bak", false)],
        };
        var expected = new LocalFileTreeRemoval(parent, Rel(parent, "keep.ts"), 0, IsDirectory: false);
        Assert.Equal(expected, LocalFileTreeRemovalPlan.TryCreate(before, after));
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        Assert.Equal(before[Rel("src", "a")], after[Rel("src", "a")]);

        // No mixed change, missing loaded survivor, second removal, or
        // kind replacement can be treated as this one leaf projection.
        var incomplete = new Dictionary<string, IReadOnlyList<LocalFileTreeEntry>>(after);
        incomplete.Remove(Rel("src", "a", "b"));
        Assert.Null(LocalFileTreeRemovalPlan.TryCreate(before, incomplete));
        var mixed = new Dictionary<string, IReadOnlyList<LocalFileTreeEntry>>(after)
        {
            [parent] = [],
        };
        Assert.Null(LocalFileTreeRemovalPlan.TryCreate(before, mixed));
        mixed = new(after) { [parent] = [Entry(parent, "keep.ts.bak", true)] };
        Assert.Null(LocalFileTreeRemovalPlan.TryCreate(before, mixed));
        var malformed = new Dictionary<string, IReadOnlyList<LocalFileTreeEntry>>(before)
        {
            [Rel(parent, "keep.ts")] = [],
        };
        Assert.Null(LocalFileTreeRemovalPlan.TryCreate(malformed, after));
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
