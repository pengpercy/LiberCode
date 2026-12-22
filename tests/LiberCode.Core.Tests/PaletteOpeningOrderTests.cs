using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PaletteOpeningOrderTests
{
    [Fact]
    public void KeepsTheOpeningOrderAndPutsNewItemsAfterIt()
    {
        string[] opening = ["a", "b", "c"];
        string[] live = ["c", "d", "a"];

        Assert.Equal(["a", "c", "d"], PaletteOpeningOrder.Keep(live, opening, static id => id));
        Assert.Equal(["a", "b", "c"], opening);
        Assert.Equal(["c", "d", "a"], live);
    }

    [Fact]
    public void NoOpenSnapshotLeavesNativeRankingAndIdentityUntouched()
    {
        string[] live = ["c", "a"];

        Assert.Same(live, PaletteOpeningOrder.Keep(live, null, static id => id));
    }

    [Fact]
    public void ProjectsOnlyCurrentRowsAndUsesTheFirstLiveValueForAnExactDuplicate()
    {
        string[] opening = ["removed", "a", "a", "b"];
        var a = new Row("a", "updated");
        var b = new Row("b", "kept");
        var differentCase = new Row("A", "new exact id");
        var firstNew = new Row("d", "new first");
        var secondNew = new Row("c", "new second");
        Row[] live = [firstNew, b, differentCase, a, new("a", "duplicate"), secondNew];

        Assert.Collection(PaletteOpeningOrder.Keep(live, opening, static row => row.Id),
            row => Assert.Same(a, row), row => Assert.Same(b, row), row => Assert.Same(firstNew, row),
            row => Assert.Same(differentCase, row), row => Assert.Same(secondNew, row));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OversizedInputLeavesCurrentRankedListUntouched(bool oversizedOpening)
    {
        var oversized = Enumerable.Range(0, 4097).Select(index => $"item-{index}").ToArray();
        string[] live = oversizedOpening ? ["b", "a"] : oversized;
        string[] opening = oversizedOpening ? oversized : ["item-1", "item-0"];

        Assert.Same(live, PaletteOpeningOrder.Keep(live, opening, static id => id));
    }

    private sealed record Row(string Id, string Value);
}
