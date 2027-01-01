using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen threadHistoryMerge.test.ts:1596. Direct native isolated upward
    // sample arithmetic only. The separate real mounted wheel fixture proves
    // actual same-owner paging; no fake timing or page action here.
    internal static void NativeAdaptiveHistoryPrefetch1596Direct()
    {
        Require(TimelineAdaptiveHistoryReach.Resolve(800, 0) == 1000 &&
            TimelineAdaptiveHistoryReach.Resolve(748, 0, 1928) == 935 &&
            TimelineAdaptiveHistoryReach.Resolve(748, 0, 600) == 390 &&
            TimelineAdaptiveHistoryReach.Resolve(800, 3000) == 2400,
            "four exact frozen viewport/speed/maximum vectors");

        Require(TimelineAdaptiveHistoryReach.TryMeasureUpward(1800, 1700, 800, 3600, 350, out var slow) &&
            Math.Abs(slow - 1068.5714285714287) < 1e-9 && 1700 > slow,
            "exact frozen slow zero-origin upward sample remains beyond adaptive reach");
        Require(TimelineAdaptiveHistoryReach.TryMeasureUpward(2200, 1700, 800, 3600, 100, out var fast) &&
            Math.Abs(fast - 2200) < 1e-9 && 1700 <= fast,
            "exact frozen fast zero-origin upward sample is within adaptive reach");

        Require(TimelineAdaptiveHistoryReach.Resolve(800, -200, 3600) == 1000 &&
            TimelineAdaptiveHistoryReach.Resolve(1000, 99999) == 3000,
            "negative speed retains stationary reach and excessive speed stays bounded by larger viewport cap");
        Require(TimelineAdaptiveHistoryReach.TryMeasureUpward(1800, 1700, 800, 3600, 400, out var last) &&
            Math.Abs(last - 1060) < 1e-9,
            "exact last admitted 400ms sample retains the measured 60 pixel reach addition");
        Require(TimelineAdaptiveHistoryReach.TryMeasureUpward(1801, 1800, 800, 3600, 1, out var floor) &&
            Math.Abs(floor - 1030) < 1e-9,
            "one pixel at one millisecond uses exact eight millisecond floor");
        Require(TimelineAdaptiveHistoryReach.TryMeasureUpward(5000, 1000, 800, 6000, 1, out var clamp) &&
            clamp == 2400,
            "extreme admitted upward motion stays within the existing bounded reach cap");

        var refusals = new (double Start, double End, double Viewport, double Maximum, double Ms)[]
        {
            (1700, 1700, 800, 3600, 100),
            (1700, 1800, 800, 3600, 100),
            (1800, 0, 800, 3600, 100),
            (1800, -1, 800, 3600, 100),
            (3601, 1700, 800, 3600, 100),
            (3700, 3601, 800, 3600, 100),
            (1800, 1700, 0, 3600, 100),
            (1800, 1700, -1, 3600, 100),
            (1800, 1700, 800, 0, 100),
            (1800, 1700, 800, -1, 100),
            (1800, 1700, 800, 3600, 0),
            (1800, 1700, 800, 3600, -1),
            (1800, 1700, 800, 3600, 400.001),
            (double.NaN, 1700, 800, 3600, 100),
            (1800, double.NaN, 800, 3600, 100),
            (1800, 1700, double.NaN, 3600, 100),
            (1800, 1700, 800, double.NaN, 100),
            (1800, 1700, 800, 3600, double.NaN),
            (double.PositiveInfinity, 1700, 800, 3600, 100),
            (1800, double.NegativeInfinity, 800, 3600, 100),
            (1800, 1700, double.PositiveInfinity, 3600, 100),
            (1800, 1700, 800, double.PositiveInfinity, 100),
            (1800, 1700, 800, 3600, double.PositiveInfinity),
        };
        foreach (var (start, end, viewport, maximum, elapsed) in refusals)
            Require(!TimelineAdaptiveHistoryReach.TryMeasureUpward(start, end, viewport, maximum, elapsed, out var refused) && refused == 0,
                "zero/reversed/out-of-range/at-top/stale elapsed/nonfinite upward sample is not a motion proof");

        Console.WriteLine("Native adaptive history 1596 direct accepted: four exact frozen reach vectors, two exact isolated slow/fast inputs, 400ms and eight-millisecond floor/cap boundaries, twenty-three invalid motion refusals.");
    }
}
