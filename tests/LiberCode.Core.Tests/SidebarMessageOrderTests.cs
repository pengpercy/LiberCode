using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarMessageOrderTests
{
    [Fact]
    public void FreelyReranksBeforeSettlementThenHoldsExactlyTheTenShownKeys()
    {
        var fast = Enumerable.Range(0, 12).Select(i => $"a{i}").ToArray();
        var first = SidebarMessageOrder.Next(null, "rust", fast, 10, locked: false);
        Assert.Equal(fast.Take(10), first.Keys.Take(first.Shown));

        string[] slow = ["b0", "b1", "b2", "b3"];
        var unlocked = SidebarMessageOrder.Next(first, "rust", [.. slow, .. fast], 10, locked: false);
        Assert.Equal(slow.Concat(fast.Take(6)), unlocked.Keys.Take(unlocked.Shown));
        Assert.Same(unlocked, SidebarMessageOrder.Next(unlocked, "rust", [.. slow, .. fast], 10, locked: false));

        var locked = SidebarMessageOrder.Next(unlocked, "rust", ["c0", .. slow, .. fast], 10, locked: true);
        Assert.Equal(unlocked.Keys.Take(10), locked.Keys.Take(10));
        Assert.Equal("c0", locked.Keys[10]);
        Assert.Equal(11, locked.Shown);
    }

    [Fact]
    public void LateRoomIsBoundedAndMissingOrReplacedTargetsCannotClaimAnOldPosition()
    {
        var initial = SidebarMessageOrder.Next(null, "rust", ["a", "b", "c", "d"], 3, locked: false);
        var ranked = new[] { "l", "m", "n", "o", "b", "a", "d" };
        var next = SidebarMessageOrder.Next(initial, "rust", ranked, 3, locked: true,
            stillVisible: new HashSet<string> { "a", "c" });
        Assert.Equal(["a", "l", "m", "n", "o", "b", "d"], next.Keys);
        Assert.Equal(4, next.Shown);
        var more = SidebarMessageOrder.Next(next, "rust", ["x", "y", "z", .. ranked], 3, locked: true);
        Assert.Equal(["a", "l", "m", "n", "x", "y"], more.Keys.Take(more.Shown));
        Assert.Same(more, SidebarMessageOrder.Next(more, "rust", ["x", "y", "z", .. ranked], 3, locked: true));
    }

    [Fact]
    public void ANewTermDoesNotKeepTheOldLocksOrTheThreeExtraPlaces()
    {
        var first = SidebarMessageOrder.Next(null, "rust", ["a", "b"], 2, locked: false);
        var next = SidebarMessageOrder.Next(first, "go", ["c", "b", "a"], 2, locked: true);
        Assert.Equal(["c", "b"], next.Keys.Take(next.Shown));
        Assert.NotSame(first, next);
        Assert.Empty(SidebarMessageOrder.Next(next, "go", [], 2, locked: true).Keys);
    }
}
