using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;
using Planner = LiberCode.Core.Orchestration.TimelineRetainedWindows;

namespace LiberCode.Core.Tests;

public sealed class TimelineRetainedWindowsTests
{
    [Fact]
    public void ThreeAuthoritativeWindowsProduceTwoGapsAndNoSyntheticTurns()
    {
        var turns = Build(300);
        Assert.True(Planner.TryCreate(turns,
            [Request(289, 300, 299), Request(20, 30, 25), Request(120, 131, 125)],
            new(100, 200), out var nullablePlan));
        var plan = Assert.IsType<Planner.Plan>(nullablePlan);
        Assert.Equal(new Planner.Span[] { new(20, 30), new(120, 131), new(289, 300) }, plan.Windows);
        Assert.Equal(new Planner.Span[] { new(30, 120), new(131, 289) }, plan.Gaps);

        var actual = plan.Windows.SelectMany(w => Enumerable.Range(w.Start, w.Length)).Select(i => turns[i].TurnId).ToArray();
        Assert.Equal(32, actual.Length);
        Assert.Equal(actual.Length, actual.Distinct().Count());
        Assert.Contains("25", actual);
        Assert.Contains("125", actual);
        Assert.Equal("299", actual[^1]);
        Assert.DoesNotContain("70", actual);
        Assert.DoesNotContain("200", actual);
    }

    [Fact]
    public void FillingEitherEdgeClipsAtGapAndMergesWithoutMovingOtherWindow()
    {
        var turns = Build(300);
        Assert.True(Planner.TryCreate(turns, [Request(15, 20, 18), Request(25, 30, 27), Request(90, 100, 95)],
            new(100, 100), out var nullablePlan));
        var plan = Assert.IsType<Planner.Plan>(nullablePlan);

        foreach (var edge in new[] { Planner.GapEdge.Earlier, Planner.GapEdge.Later })
        {
            Assert.True(plan.TryFill(turns, new(20, 25), edge, out var filledNullable));
            var filled = Assert.IsType<Planner.Plan>(filledNullable);
            Assert.Equal(new Planner.Span[] { new(15, 30), new(90, 100) }, filled.Windows);
            Assert.Equal(new Planner.Span(30, 90), Assert.Single(filled.Gaps));
            Assert.False(filled.TryFill(turns, new(20, 25), edge, out _));
        }
    }

    [Fact]
    public void BudgetStopsGapFillWithoutEvictingExistingAnchors()
    {
        var turns = Build(300);
        Assert.True(Planner.TryCreate(turns, [Request(20, 23, 22), Request(120, 123, 120)],
            new(10, 8), out var nullablePlan));
        var plan = Assert.IsType<Planner.Plan>(nullablePlan);

        Assert.True(plan.TryFill(turns, new(23, 120), Planner.GapEdge.Later, out var filledNullable));
        var filled = Assert.IsType<Planner.Plan>(filledNullable);
        Assert.Equal(new Planner.Span[] { new(20, 23), new(118, 123) }, filled.Windows);
        Assert.False(filled.TryFill(turns, new(23, 118), Planner.GapEdge.Earlier, out _));
        Assert.False(Planner.TryCreate(turns, [Request(20, 23, 22), Request(120, 123, 120)],
            new(10, 5), out _));
    }

    [Fact]
    public void WrongOrdinalAliasWrongSnapshotAndFourthRequestAreRejected()
    {
        var turns = Build(300);
        var selection = new ModelSelection("codex", ProviderDriverKind.Codex, "model", "high");
        turns[22] = turns[22] with { TurnId = "durable", Execution = new(selection, null, null, ApplicationRunId: "22") };
        Assert.False(Planner.TryCreate(turns, [Request(20, 25, 22)], new(50, 50), out _));
        Assert.False(Planner.TryCreate(turns, [Request(20, 25, 23) with { Anchor = new(23, "24") }],
            new(50, 50), out _));
        Assert.False(Planner.TryCreate(turns,
            [Request(10, 12, 10), Request(20, 22, 20), Request(30, 32, 30), Request(40, 42, 40)],
            new(50, 50), out _));

        Assert.True(Planner.TryCreate(turns,
            [Request(20, 25, 22) with { Anchor = new(22, "durable") }, Request(50, 55, 51)],
            new(50, 50), out var nullablePlan));
        var plan = Assert.IsType<Planner.Plan>(nullablePlan);
        Assert.False(plan.TryFill(turns.ToArray(), new(25, 50), Planner.GapEdge.Earlier, out _));
    }

    [Fact]
    public void MergingAdjacentOrOverlappingRequestsChargesEachTrueOrdinalOnce()
    {
        var turns = Build(300);
        Assert.True(Planner.TryCreate(turns, [Request(30, 36, 32), Request(16, 30, 23), Request(29, 34, 33)],
            new(20, 20), out var nullablePlan));
        var plan = Assert.IsType<Planner.Plan>(nullablePlan);
        Assert.Equal(new Planner.Span(16, 36), Assert.Single(plan.Windows));
        Assert.Empty(plan.Gaps);
    }

    private static Planner.Request Request(int start, int end, int anchor) =>
        new(new(start, end), new(anchor, anchor.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    private static ChatTurnRecord[] Build(int count) => Enumerable.Range(0, count)
        .Select(i => new ChatTurnRecord(i.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "prompt", "assistant", "codex", "model", "", "00:00", [], [])).ToArray();
}
