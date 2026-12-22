using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalFileTreeAdditionPlanTests
{
    private static readonly string Root = Path.GetFullPath("file-tree-addition-fixture");

    [Fact]
    public void Plans301NewFileRowsInsideTheSmallLoadedFolderOnly()
    {
        var prior = BasicTree();
        // Exercise the currently reachable native aggregate ceiling, not the
        // browser policy's unmounted 50,000-row path inventory.
        prior["big"] = Enumerable.Range(0, 3000).Select(index => Entry("big", $"entry-{index}")).ToArray();
        var added = Enumerable.Range(0, 301).Select(index => Entry("small", $"entry-{index}")).ToArray();
        var next = new Dictionary<string, IReadOnlyList<LocalFileTreeEntry>>(prior) { ["small"] = added };

        var plan = Assert.IsType<LocalFileTreeAddition>(LocalFileTreeAdditionPlan.TryCreate(prior, next));
        Assert.Equal("small", plan.ParentRelativePath);
        Assert.Equal(0, plan.ChildIndex);
        Assert.Equal(added, plan.Entries);
        Assert.Empty(prior["small"]);
        Assert.Same(prior["big"], next["big"]);
        Assert.Same(prior[""], next[""]);
        var first = added[0];
        added[0] = Entry("small", "mutated");
        Assert.Same(first, plan.Entries[0]);
    }

    [Fact]
    public void HandlesAnInsertionBetweenExistingRowsAndDoesNotLoadANewDirectory()
    {
        var prior = BasicTree();
        prior["small"] = [Entry("small", "existing", directory: true), Entry("small", "file10")];
        var addedDirectory = Entry("small", "new", directory: true);
        var addedFile = Entry("small", "file2");
        var next = new Dictionary<string, IReadOnlyList<LocalFileTreeEntry>>(prior)
        {
            ["small"] = [prior["small"][0], addedDirectory, addedFile, prior["small"][1]]
        };
        var plan = Assert.IsType<LocalFileTreeAddition>(LocalFileTreeAdditionPlan.TryCreate(prior, next));
        Assert.Equal("small", plan.ParentRelativePath);
        Assert.Equal(1, plan.ChildIndex);
        Assert.Equal([addedDirectory, addedFile], plan.Entries);
        Assert.False(next.ContainsKey(addedDirectory.RelativePath));
    }

    [Theory]
    [InlineData("reordered")]
    [InlineData("separate-runs")]
    [InlineData("two-families")]
    [InlineData("replaced")]
    [InlineData("duplicate")]
    [InlineData("absolute-mismatch")]
    [InlineData("unreachable")]
    [InlineData("unloaded")]
    [InlineData("over-budget")]
    public void RefusesAnythingOtherThanOneCompleteBoundedInsertion(string change)
    {
        var prior = BasicTree();
        var b = Entry("small", "b");
        var d = Entry("small", "d");
        prior["small"] = [b, d];
        var next = new Dictionary<string, IReadOnlyList<LocalFileTreeEntry>>(prior)
        {
            ["small"] = [b, Entry("small", "c"), d]
        };

        switch (change)
        {
            case "reordered": next["small"] = [d, Entry("small", "c"), b]; break;
            case "separate-runs": next["small"] = [Entry("small", "a"), b, Entry("small", "c"), d]; break;
            case "two-families": next["big"] = [Entry("big", "peer")]; break;
            case "replaced": next["small"] = [Entry("small", "b", directory: true), Entry("small", "c"), d]; break;
            case "duplicate": next["small"] = [b, b, d]; break;
            case "absolute-mismatch":
                next["small"] = [b, Entry("small", "c") with { FullPath = Path.Combine(Root, "different", "c") }, d];
                break;
            case "unreachable":
                prior["orphan"] = [];
                next["orphan"] = [];
                break;
            case "unloaded": next.Remove("big"); break;
            case "over-budget":
                prior["big"] = Enumerable.Range(0, LocalFileTreeRemovalPlan.MaxEntries - 4)
                    .Select(index => Entry("big", $"entry-{index}")).ToArray();
                next["big"] = prior["big"];
                break;
        }
        Assert.Null(LocalFileTreeAdditionPlan.TryCreate(prior, next));
    }

    private static Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> BasicTree() => new(StringComparer.Ordinal)
    {
        [""] = [Entry("", "big", directory: true), Entry("", "small", directory: true)],
        ["big"] = [],
        ["small"] = []
    };

    private static LocalFileTreeEntry Entry(string parent, string name, bool directory = false)
    {
        var relative = Path.Combine(parent, name);
        return new(name, Path.Combine(Root, relative), relative, directory);
    }
}
