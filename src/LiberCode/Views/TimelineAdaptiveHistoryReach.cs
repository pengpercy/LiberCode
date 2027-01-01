namespace LiberCode.Views;

// Pure lookahead arithmetic for one measured native upward wheel. Existing
// ordinary static admission is unchanged; invalid measurements grant no reach.
internal static class TimelineAdaptiveHistoryReach
{
    internal static double Resolve(double viewport, double speed, double? maximum = null)
    {
        if (!double.IsFinite(viewport) || viewport <= 0 || !double.IsFinite(speed) ||
            maximum is { } bound && (!double.IsFinite(bound) || bound <= 0)) return 0;
        var basis = Math.Max(700, viewport * 1.25);
        if (maximum is { } available) basis = Math.Min(basis, available * .65);
        var reach = Math.Min(Math.Max(2400, viewport * 3), basis + Math.Clamp(speed, 0, 8000) * .6);
        return double.IsFinite(reach) ? reach : 0;
    }

    internal static bool TryMeasureUpward(double start, double end, double viewport, double maximum,
        double elapsedMilliseconds, out double reach)
    {
        reach = 0;
        if (!double.IsFinite(start) || !double.IsFinite(end) || !double.IsFinite(viewport) ||
            !double.IsFinite(maximum) || !double.IsFinite(elapsedMilliseconds) ||
            viewport <= 0 || maximum <= 0 || end <= 0 || start <= end || start > maximum ||
            elapsedMilliseconds <= 0 || elapsedMilliseconds > 400) return false;
        // A single isolated sample has a zero previous velocity. Do not
        // infer a stream EMA from unrelated or programmatic offset changes.
        var speed = Math.Min(8000, (start - end) / Math.Max(8, elapsedMilliseconds) * 1000) * .4;
        reach = Resolve(viewport, speed, maximum);
        return reach > 0;
    }
}
