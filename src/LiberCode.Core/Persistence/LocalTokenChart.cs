using System.Globalization;
using LiberCode.Contracts;

namespace LiberCode.Core.Persistence;

// Local complete recorded token counts, never cost or account usage. Cache
// subsets are already included in input and are not counted twice.
public sealed record LocalTokenPeriod(DateTimeOffset BucketStart, DateTimeOffset From, DateTimeOffset Through,
    bool IncludeThrough, decimal Codex, decimal Claude, int CodexRecords, int ClaudeRecords)
{
    public decimal Total => Codex + Claude;
    public int Records => CodexRecords + ClaudeRecords;
}
public sealed record LocalTokenChart(bool Hourly, IReadOnlyList<LocalTokenPeriod> Periods);

internal sealed class LocalTokenChartBuilder
{
    private readonly DateTimeOffset _start, _end;
    private readonly bool _includeThrough;
    private readonly long _width, _first;
    private readonly LocalTokenPeriod[] _periods;
    private bool _invalid;

    internal LocalTokenChartBuilder(DateTimeOffset start, DateTimeOffset end, bool includeThrough)
    {
        _start = start;
        _end = end;
        _includeThrough = includeThrough;
        _width = includeThrough ? TimeSpan.TicksPerDay : TimeSpan.TicksPerHour;
        // Keep daily UTC calendar boundaries. The existing half-open 24-hour
        // query has an exact minute-aligned start: its hourly chart is 24
        // complete periods anchored there, not 25 partial wall-hour edges.
        _first = includeThrough ? start.UtcTicks / _width * _width : start.UtcTicks;
        var count = includeThrough
            ? (end.UtcTicks / _width * _width - _first) / _width + 1
            : end.UtcTicks - _first == TimeSpan.TicksPerDay ? 24 : 0;
        if (count < 1 || count > (includeThrough ? 8 : 24))
        {
            _periods = [];
            _invalid = true;
            return;
        }
        _periods = new LocalTokenPeriod[(int)count];
        for (var i = 0; i < _periods.Length; i++)
        {
            var ticks = _first + i * _width;
            var bucket = Stamp(ticks);
            var from = Stamp(Math.Max(ticks, start.UtcTicks));
            // Avoid adding an hour/day beyond DateTimeOffset.MaxValue.
            var through = Stamp(ticks > end.UtcTicks - _width ? end.UtcTicks : ticks + _width);
            _periods[i] = new(bucket, from, through, includeThrough && i == _periods.Length - 1,
                0, 0, 0, 0);
        }
    }

    internal int PeriodCount => _periods.Length;

    internal int Add(string? timestamp, ProviderDriverKind driver, decimal total)
    {
        if (_invalid) return -1;
        // Preserve existing activity/counter output even if a previously
        // admitted lexical timestamp cannot prove its exact UTC chart bucket.
        if (!DateTimeOffset.TryParseExact(timestamp, "O", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var at) || at.Offset != TimeSpan.Zero ||
            !string.Equals(timestamp, at.ToString("O", CultureInfo.InvariantCulture), StringComparison.Ordinal) ||
            at < _start || at > _end || !_includeThrough && at == _end)
        {
            _invalid = true;
            return -1;
        }
        var index = (at.UtcTicks - _first) / _width;
        if (index < 0 || index >= _periods.Length)
        {
            _invalid = true;
            return -1;
        }
        var period = _periods[index];
        _periods[index] = driver switch
        {
            ProviderDriverKind.Codex => period with { Codex = period.Codex + total, CodexRecords = period.CodexRecords + 1 },
            ProviderDriverKind.Claude => period with { Claude = period.Claude + total, ClaudeRecords = period.ClaudeRecords + 1 },
            _ => period
        };
        return (int)index;
    }

    internal LocalTokenChart? Build() => _invalid ? null :
        new(!_includeThrough, Array.AsReadOnly(_periods));

    private static DateTimeOffset Stamp(long ticks) => new(ticks, TimeSpan.Zero);
}
