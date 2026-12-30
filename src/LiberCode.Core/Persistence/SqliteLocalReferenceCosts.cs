using System.Globalization;
using System.Numerics;
using LiberCode.Contracts;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

/// <summary>Current user-entered reference rates applied to bounded local observations only.</summary>
public enum LocalReferenceCostStatus { Ready, ObservationLimit, RatesUnreadable }
public enum LocalReferenceCostReason { Priced, UnsupportedDriver, AmbiguousModel, MissingRate, IncompleteCounts, MissingCacheRates, InvalidCounts }

public sealed record LocalReferenceCostRow(ProviderDriverKind Driver, string ModelId, int Records,
    LocalReferenceCostReason Reason, string? TotalUsd = null, string? UncachedInputUsd = null,
    string? CacheReadUsd = null, string? CacheWriteUsd = null, string? OutputUsd = null, string? CacheReadDifferenceUsd = null);

public sealed record LocalReferenceCostSummary(LocalReferenceCostStatus Status, IReadOnlyList<LocalReferenceCostRow> Rows)
{
    public LocalReferenceCostChart? Chart { get; init; }
    public IReadOnlyList<LocalModelReferenceCostChart> ModelCharts { get; init; } = [];
}

// Known estimates only, never invoice/account totals. Null means no priced
// observation (not USD zero); the two counts distinguish empty and unpriced.
public sealed record LocalReferenceCostPeriod(LocalTokenPeriod Scope, BigInteger? KnownUsdUnits, string? KnownUsd,
    int PricedRecords, int UnpricedRecords);
public sealed record LocalReferenceCostChart(bool Hourly, IReadOnlyList<LocalReferenceCostPeriod> Periods);
public sealed record LocalModelReferenceCostChart(ProviderDriverKind Driver, string ModelId, LocalReferenceCostChart Chart);

public sealed partial class SqliteOrchestrationEngine
{
    private static LocalReferenceCostSummary? ReadLocalReferenceCosts(SqliteConnection connection,
        SqliteTransaction snapshot, LocalMeasuredTokenSummary? measured,
        IReadOnlyDictionary<(ProviderDriverKind Driver, string Model), LocalModelTokenSummary?[]> periods)
    {
        if (measured is { LimitExceeded: true }) return new(LocalReferenceCostStatus.ObservationLimit, []);
        if (measured is not { Models.Count: > 0 }) return null; // Preserve pre-estimate untokened summary equality.
        // The same deferred read transaction owns both rates and observations.
        // An oversized raw value is unreadable, not equivalent to absent rates.
        using var command = connection.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText = """
            SELECT CASE WHEN length(value) <= 131072 AND length(CAST(value AS BLOB)) <= 524288
                        THEN value ELSE NULL END
            FROM app_settings WHERE key = $key;
            """;
        command.Parameters.AddWithValue("$key", LocalModelRateTable.SettingKey);
        var value = command.ExecuteScalar();
        if (value is DBNull || value is not (null or string) ||
            !LocalModelRateTable.TryRead(value as string, out var rates))
            return new(LocalReferenceCostStatus.RatesUnreadable, []);
        return ProjectLocalReferenceCosts(measured, rates, periods);
    }

    private static LocalReferenceCostSummary ProjectLocalReferenceCosts(LocalMeasuredTokenSummary measured,
        IReadOnlyList<LocalModelRate> rates,
        IReadOnlyDictionary<(ProviderDriverKind Driver, string Model), LocalModelTokenSummary?[]> periods)
    {
        var byId = rates.ToDictionary(rate => rate.ModelId, StringComparer.Ordinal);
        var multiplicity = measured.Models.GroupBy(model => model.ModelId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var rows = new List<LocalReferenceCostRow>(measured.Models.Count);
        var pricedUnits = new Dictionary<(ProviderDriverKind, string), BigInteger>();
        foreach (var model in measured.Models)
        {
            // Claude's root InputTokens is explicitly uncached + read + write.
            // Native Codex cache-write overlap is not established, so that
            // provider is intentionally not priced in this first exact slice.
            if (model.Driver != ProviderDriverKind.Claude) { Unpriced(LocalReferenceCostReason.UnsupportedDriver); continue; }
            if (multiplicity[model.ModelId] != 1) { Unpriced(LocalReferenceCostReason.AmbiguousModel); continue; }
            if (!byId.TryGetValue(model.ModelId, out var rate)) { Unpriced(LocalReferenceCostReason.MissingRate); continue; }
            if (model.Records <= 0 || model.CacheReadRecords != model.Records ||
                model.CacheWriteRecords != model.Records || model.ReferenceEligibleRecords != model.Records)
            { Unpriced(LocalReferenceCostReason.IncompleteCounts); continue; }
            if (rate.CacheRead is not { } cacheRead || rate.CacheWrite is not { } cacheWrite)
            { Unpriced(LocalReferenceCostReason.MissingCacheRates); continue; }
            if (!Whole(model.Input, out var input) || !Whole(model.Output, out var output) ||
                !Whole(model.CacheRead, out var read) || !Whole(model.CacheWrite, out var write) ||
                read + write > input)
            { Unpriced(LocalReferenceCostReason.InvalidCounts); continue; }

            // Manual per-million rate has at most 12 fractional decimal places.
            // Convert to the exact integral coefficient at 10^-12 per million;
            // multiplying by integer token counts gives 10^-18 USD units. No
            // floating point, decimal product rounding, or overflow.
            var cost = Price(input, output, read, write, rate, cacheRead, cacheWrite);
            pricedUnits.Add((model.Driver, model.ModelId), cost.Total);
            rows.Add(new(model.Driver, model.ModelId, model.Records, LocalReferenceCostReason.Priced,
                Format(cost.Total), Format(cost.Base), Format(cost.Read), Format(cost.Write),
                Format(cost.Output), Format(cost.Difference)));

            void Unpriced(LocalReferenceCostReason reason) => rows.Add(new(model.Driver, model.ModelId, model.Records, reason));
        }
        var result = new LocalReferenceCostSummary(LocalReferenceCostStatus.Ready, rows);
        // Global unpriced decisions stay authoritative, even after choosing
        // a model whose individual period otherwise looks priceable.
        return TryBuildReferenceCostCharts(measured, byId, periods, pricedUnits, out var chart, out var modelCharts)
            ? result with { Chart = chart, ModelCharts = modelCharts } : result;
    }

    private readonly record struct ReferencePrice(BigInteger Base, BigInteger Read, BigInteger Write,
        BigInteger Output, BigInteger Difference)
    {
        internal BigInteger Total => Base + Read + Write + Output;
    }

    private static ReferencePrice Price(BigInteger input, BigInteger output, BigInteger read, BigInteger write,
        LocalModelRate rate, decimal cacheRead, decimal cacheWrite)
    {
        var inputRate = Scale(rate.Input);
        var readRate = Scale(cacheRead);
        var writeRate = Scale(cacheWrite);
        var outputRate = Scale(rate.Output);
        return new((input - read - write) * inputRate, read * readRate, write * writeRate,
            output * outputRate, read * (inputRate - readRate));
    }

    private static bool TryBuildReferenceCostCharts(LocalMeasuredTokenSummary measured,
        IReadOnlyDictionary<string, LocalModelRate> rates,
        IReadOnlyDictionary<(ProviderDriverKind Driver, string Model), LocalModelTokenSummary?[]> periods,
        IReadOnlyDictionary<(ProviderDriverKind, string), BigInteger> pricedUnits,
        out LocalReferenceCostChart? chart, out IReadOnlyList<LocalModelReferenceCostChart> modelCharts)
    {
        chart = null;
        modelCharts = [];
        if (measured.Chart is not { Periods.Count: > 0 and <= 25 } source ||
            periods.Count != measured.Models.Count || measured.ModelCharts.Count != measured.Models.Count)
            return false;
        var size = source.Periods.Count;
        var sum = new BigInteger[size];
        var pricedCount = new int[size];
        var unpricedCount = new int[size];
        var projected = new List<LocalModelReferenceCostChart>(measured.Models.Count);
        foreach (var model in measured.Models)
        {
            var key = (model.Driver, model.ModelId);
            var modelSource = measured.ModelCharts.SingleOrDefault(item => item.Driver == key.Driver &&
                string.Equals(item.ModelId, key.ModelId, StringComparison.Ordinal))?.Chart;
            if (modelSource is null || modelSource.Hourly != source.Hourly || modelSource.Periods.Count != size ||
                !periods.TryGetValue(key, out var buckets) || buckets.Length != size)
                return false;
            var isPriced = pricedUnits.TryGetValue(key, out var expected);
            var ownSum = BigInteger.Zero;
            var ownRecords = 0;
            var own = new LocalReferenceCostPeriod[size];
            for (var i = 0; i < size; i++)
            {
                var scope = modelSource.Periods[i];
                if (scope.BucketStart != source.Periods[i].BucketStart || scope.From != source.Periods[i].From ||
                    scope.Through != source.Periods[i].Through || scope.IncludeThrough != source.Periods[i].IncludeThrough ||
                    scope.Records != (buckets[i]?.Records ?? 0))
                    return false;
                BigInteger? known = null;
                var priced = 0;
                var unpriced = 0;
                if (buckets[i] is { } bucket)
                {
                    ownRecords += bucket.Records;
                    if (isPriced)
                    {
                        if (!rates.TryGetValue(model.ModelId, out var rate) ||
                            rate.CacheRead is not { } cacheRead || rate.CacheWrite is not { } cacheWrite ||
                            bucket.ReferenceEligibleRecords != bucket.Records || bucket.CacheReadRecords != bucket.Records ||
                            bucket.CacheWriteRecords != bucket.Records ||
                            !Whole(bucket.Input, out var input) || !Whole(bucket.Output, out var output) ||
                            !Whole(bucket.CacheRead, out var read) || !Whole(bucket.CacheWrite, out var write) ||
                            read + write > input)
                            return false;
                        var amount = Price(input, output, read, write, rate, cacheRead, cacheWrite).Total;
                        known = amount;
                        ownSum += amount;
                        sum[i] += amount;
                        priced = bucket.Records;
                        pricedCount[i] += priced;
                    }
                    else
                    {
                        unpriced = bucket.Records;
                        unpricedCount[i] += unpriced;
                    }
                }
                own[i] = MakePeriod(scope, known, priced, unpriced);
            }
            if (ownRecords != model.Records || isPriced && ownSum != expected) return false;
            projected.Add(new(model.Driver, model.ModelId, new(modelSource.Hourly, Array.AsReadOnly(own))));
        }
        var all = new LocalReferenceCostPeriod[size];
        for (var i = 0; i < size; i++)
        {
            if (source.Periods[i].Records != pricedCount[i] + unpricedCount[i]) return false;
            all[i] = MakePeriod(source.Periods[i], pricedCount[i] == 0 ? null : sum[i], pricedCount[i], unpricedCount[i]);
        }
        modelCharts = projected.AsReadOnly();
        chart = new(source.Hourly, Array.AsReadOnly(all));
        return true;
    }

    private static LocalReferenceCostPeriod MakePeriod(LocalTokenPeriod scope, BigInteger? units, int priced, int unpriced) =>
        new(scope, units, units is { } value ? Format(value) : null, priced, unpriced);

    private static bool Whole(decimal count, out BigInteger value)
    {
        value = default;
        if (count < 0 || decimal.Truncate(count) != count) return false;
        value = new BigInteger(count);
        return true;
    }

    private static BigInteger Scale(decimal rate) => new(rate * 1_000_000_000_000m);

    private static string Format(BigInteger units)
    {
        var integral = BigInteger.DivRem(BigInteger.Abs(units), BigInteger.Pow(10, 18), out var fractional);
        var prefix = units.Sign < 0 ? "-" : "";
        var whole = integral.ToString(CultureInfo.InvariantCulture);
        if (fractional.IsZero) return prefix + whole;
        return prefix + whole + "." + fractional.ToString("D18", CultureInfo.InvariantCulture).TrimEnd('0');
    }
}
