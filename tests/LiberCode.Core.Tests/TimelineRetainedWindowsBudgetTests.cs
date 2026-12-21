using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;
using Planner = LiberCode.Core.Orchestration.TimelineRetainedWindows;

namespace LiberCode.Core.Tests;

public sealed class TimelineRetainedWindowsBudgetTests
{
    [Fact]
    public void ThreeClippedDenseTurnsAndFortySevenOrdinaryTurnsExactlyFitItemCeiling()
    {
        var turns = Build(400);
        foreach (var ordinal in new[] { 20, 170, 390 })
            turns[ordinal] = Dense(turns[ordinal], 200);

        Planner.Request[] exact = [Request(20, 40, 20), Request(170, 190, 170), Request(390, 400, 399)];
        Assert.True(Planner.TryCreate(turns, exact, new(150, 500), out var nullable));
        var plan = Assert.IsType<Planner.Plan>(nullable);
        Assert.Equal(50, plan.Windows.Sum(w => w.Length));
        Assert.False(plan.TryFill(turns, new(40, 170), Planner.GapEdge.Earlier, out _));
        Assert.False(Planner.TryCreate(turns, exact, new(150, 499), out _));
        Assert.False(Planner.TryCreate(turns, exact, new(150, 501), out _));
    }

    [Fact]
    public void BudgetFailureAtAdjacentDenseTurnDoesNotSkipToCheaperTurnsInsideGap()
    {
        var turns = Build(400);
        turns[24] = Dense(turns[24], 200);
        Assert.True(Planner.TryCreate(turns, [Request(21, 24, 23), Request(300, 310, 309)],
            new(150, 14), out var nullable));
        var plan = Assert.IsType<Planner.Plan>(nullable);

        Assert.False(plan.TryFill(turns, new(24, 300), Planner.GapEdge.Earlier, out var blocked));
        Assert.Null(blocked);
        Assert.True(plan.TryFill(turns, new(24, 300), Planner.GapEdge.Later, out var later));
        Assert.Equal(new Planner.Span(299, 310), Assert.IsType<Planner.Plan>(later).Windows[1]);
        Assert.Equal(new Planner.Span(21, 24), plan.Windows[0]);
    }

    [Fact]
    public void OverlappingOldReferencesNormalizeWithoutLosingOriginalTailAndCallerCanReplaceOnlyTarget()
    {
        var turns = Build(400);
        var reading = Request(20, 35, 28);
        var firstTarget = Request(31, 48, 40);
        var tail = Request(390, 400, 399);
        Assert.True(Planner.TryCreate(turns, [reading, firstTarget, tail], new(150, 500), out var before));
        Assert.Equal(new Planner.Span[] { new(20, 48), new(390, 400) },
            Assert.IsType<Planner.Plan>(before).Windows);

        // The UI retains the original reading and tail requests. It explicitly displaces the old
        // target; neither broadening the intervening history nor evicting another anchor is implicit.
        var nextTarget = Request(170, 190, 173);
        Assert.True(Planner.TryCreate(turns, [reading, nextTarget, tail], new(150, 500), out var after));
        var plan = Assert.IsType<Planner.Plan>(after);
        Assert.Equal(new Planner.Span[] { new(20, 35), new(170, 190), new(390, 400) }, plan.Windows);
        Assert.DoesNotContain(plan.Windows, w => w.Contains(40));
        Assert.Equal(new Planner.Span[] { new(35, 170), new(190, 390) }, plan.Gaps);
        Assert.False(Planner.TryCreate(turns, [reading, firstTarget, nextTarget, tail], new(150, 500), out _));
    }

    [Fact]
    public void TotalDistinctOrdinalsStopsAtOneHundredFiftyEvenBelowItemBudget()
    {
        var turns = Build(400);
        Planner.Request[] exact = [Request(10, 60, 40), Request(160, 210, 180), Request(350, 400, 399)];
        Assert.True(Planner.TryCreate(turns, exact, new(150, 500), out var nullable));
        var plan = Assert.IsType<Planner.Plan>(nullable);
        Assert.False(plan.TryFill(turns, new(60, 160), Planner.GapEdge.Earlier, out _));
        Assert.False(Planner.TryCreate(turns, exact, new(149, 500), out _));
        Assert.False(Planner.TryCreate(turns, exact, new(151, 500), out _));
    }

    private static ChatTurnRecord Dense(ChatTurnRecord turn, int activities) => turn with
    {
        Activities = Enumerable.Range(0, activities).Select(i =>
            new TurnActivityItem($"activity:{i}", ActivityKind.Command, "Offline fixture", "", "")).ToArray()
    };

    private static Planner.Request Request(int start, int end, int anchor) =>
        new(new(start, end), new(anchor, anchor.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    private static ChatTurnRecord[] Build(int count) => Enumerable.Range(0, count)
        .Select(i => new ChatTurnRecord(i.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "prompt", "assistant", "codex", "model", "", "00:00", [], [])).ToArray();
}
