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

public sealed record LocalReferenceCostSummary(LocalReferenceCostStatus Status, IReadOnlyList<LocalReferenceCostRow> Rows);

public sealed partial class SqliteOrchestrationEngine
{
    private static LocalReferenceCostSummary? ReadLocalReferenceCosts(SqliteConnection connection,
        SqliteTransaction snapshot, LocalMeasuredTokenSummary? measured)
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
        return ProjectLocalReferenceCosts(measured, rates);
    }

    private static LocalReferenceCostSummary ProjectLocalReferenceCosts(LocalMeasuredTokenSummary measured,
        IReadOnlyList<LocalModelRate> rates)
    {
        var byId = rates.ToDictionary(rate => rate.ModelId, StringComparer.Ordinal);
        var multiplicity = measured.Models.GroupBy(model => model.ModelId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var rows = new List<LocalReferenceCostRow>(measured.Models.Count);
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
            var inputRate = Scale(rate.Input);
            var readRate = Scale(cacheRead);
            var writeRate = Scale(cacheWrite);
            var outputRate = Scale(rate.Output);
            var baseUsd = (input - read - write) * inputRate;
            var readUsd = read * readRate;
            var writeUsd = write * writeRate;
            var outputUsd = output * outputRate;
            rows.Add(new(model.Driver, model.ModelId, model.Records, LocalReferenceCostReason.Priced,
                Format(baseUsd + readUsd + writeUsd + outputUsd), Format(baseUsd), Format(readUsd),
                Format(writeUsd), Format(outputUsd), Format(read * (inputRate - readRate))));

            void Unpriced(LocalReferenceCostReason reason) => rows.Add(new(model.Driver, model.ModelId, model.Records, reason));
        }
        return new(LocalReferenceCostStatus.Ready, rows);
    }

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
