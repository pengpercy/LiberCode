using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalFileTreeLeafReplacementPlanTests
{
    private static readonly string Root = Path.GetFullPath("leaf-replacement-fixture");

    [Fact]
    public void ProjectsOnlyOneChangedLeafInItsOriginalSortedSlotBesideLargeUnchangedListing()
    {
        var before = Tree();
        before["keep"] = Enumerable.Range(0, 3000).Select(index => Entry("keep", $"entry-{index:D4}")).ToArray();
        var current = Entry("changing", "middle-new.ts");
        var after = Replaced(before, current);

        var result = Assert.IsType<LocalFileTreeLeafReplacement>(LocalFileTreeLeafReplacementPlan.TryCreate(before, after));
        Assert.Equal("changing", result.ParentRelativePath);
        Assert.Equal(1, result.ChildIndex);
        Assert.Same(before["changing"][1], result.Previous);
        Assert.Same(current, result.Current);
        Assert.Same(before["keep"], after["keep"]);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        Assert.False(before.ContainsKey(result.Previous.RelativePath));
        Assert.False(after.ContainsKey(result.Current.RelativePath));
    }

    [Fact]
    public void ProjectsOneRootLeafWithoutInferringAnyFilesystemIdentity()
    {
        var before = Tree();
        before[""] = [.. before[""], Entry("", "root-old.ts")];
        var after = new Dictionary<string, IReadOnlyList<LocalFileTreeEntry>>(before)
        {
            [""] = [.. before[""].Take(2), Entry("", "root-new.ts")]
        };
        var result = Assert.IsType<LocalFileTreeLeafReplacement>(LocalFileTreeLeafReplacementPlan.TryCreate(before, after));
        Assert.Equal("", result.ParentRelativePath);
        Assert.Equal(2, result.ChildIndex);
        Assert.Equal("root-old.ts", result.Previous.Name);
        Assert.Equal("root-new.ts", result.Current.Name);
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("addition")]
    [InlineData("deletion")]
    [InlineData("move-sort-slot")]
    [InlineData("two-leaves")]
    [InlineData("two-parents")]
    [InlineData("directory-before")]
    [InlineData("directory-after")]
    [InlineData("wrong-absolute")]
    [InlineData("wrong-relative")]
    [InlineData("duplicate")]
    [InlineData("unreachable")]
    [InlineData("missing-listing")]
    [InlineData("invalid-name")]
    [InlineData("loaded-leaf")]
    [InlineData("over-budget")]
    public void RejectsAnythingExceptOneCompleteBoundedOrdinarySlotReplacement(string scenario)
    {
        var before = Tree();
        var after = Replaced(before, Entry("changing", "middle-new.ts"));
        switch (scenario)
        {
            case "unchanged": after["changing"] = before["changing"]; break;
            case "addition": after["changing"] = [.. after["changing"], Entry("changing", "zz.ts")]; break;
            case "deletion": after["changing"] = [after["changing"][0], after["changing"][2]]; break;
            case "move-sort-slot": after["changing"] = [after["changing"][0], after["changing"][2], Entry("changing", "zz.ts")]; break;
            case "two-leaves": after["changing"] = [Entry("changing", "a2.ts"), after["changing"][1], after["changing"][2]]; break;
            case "two-parents": after["keep"] = [Entry("keep", "other.ts")]; break;
            case "directory-before":
                before["changing"] = [Entry("changing", "middle-old.ts", true)];
                after["changing"] = [Entry("changing", "middle-new.ts")];
                break;
            case "directory-after":
                before["changing"] = [Entry("changing", "middle-old.ts")];
                after["changing"] = [Entry("changing", "middle-new.ts", true)];
                break;
            case "wrong-absolute":
                after = Replaced(before, Entry("changing", "middle-new.ts") with { FullPath = Path.Combine(Root, "elsewhere", "middle-new.ts") });
                break;
            case "wrong-relative":
                after = Replaced(before, Entry("changing", "middle-new.ts") with { RelativePath = Path.Combine("elsewhere", "middle-new.ts") });
                break;
            case "duplicate": after = Replaced(before, before["changing"][0]); break;
            case "unreachable": before["orphan"] = []; after["orphan"] = []; break;
            case "missing-listing": after.Remove("keep"); break;
            case "invalid-name": after = Replaced(before, Entry("changing", "middle\nnew.ts")); break;
            case "loaded-leaf":
                before[before["changing"][1].RelativePath] = [];
                after[before["changing"][1].RelativePath] = [];
                break;
            case "over-budget":
                before["keep"] = Enumerable.Range(0, LocalFileTreeRemovalPlan.MaxEntries)
                    .Select(index => Entry("keep", $"entry-{index:D4}")).ToArray();
                after["keep"] = before["keep"];
                break;
        }
        Assert.Null(LocalFileTreeLeafReplacementPlan.TryCreate(before, after));
    }

    private static Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> Tree() => new(StringComparer.Ordinal)
    {
        [""] = [Entry("", "changing", true), Entry("", "keep", true)],
        ["changing"] = [Entry("changing", "a.ts"), Entry("changing", "middle-old.ts"), Entry("changing", "z.ts")],
        ["keep"] = [Entry("keep", "live.ts")]
    };

    private static Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> Replaced(
        Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> before, LocalFileTreeEntry replacement) =>
        new(before) { ["changing"] = [before["changing"][0], replacement, before["changing"][2]] };

    private static LocalFileTreeEntry Entry(string parent, string name, bool directory = false)
    {
        var relative = Path.Combine(parent, name);
        return new(name, Path.Combine(Root, relative), relative, directory);
    }
}
