using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    // This is a bounded projection of recorded native root observations. It
    // never reads external usage histories, account files or raw transcripts.
    private const int LocalMeasuredRecordLimit = 50_000;
    private const int LocalMeasuredModelLimit = 64;

    private static LocalMeasuredTokenSummary? ReadLocalMeasuredTokens(SqliteConnection connection,
        SqliteTransaction snapshot, DateTimeOffset start, DateTimeOffset end, bool includeThrough, out int rejected,
        out IReadOnlyDictionary<(ProviderDriverKind Driver, string Model), LocalModelTokenSummary?[]> periodObservations)
    {
        rejected = 0;
        periodObservations = new Dictionary<(ProviderDriverKind, string), LocalModelTokenSummary?[]>();
        using var command = connection.CreateCommand();
        command.Transaction = snapshot;
        // Only constant internal paths enter this SQL builder. Null means an
        // unmeasured field, whereas -1 marks a malformed/out-of-range field.
        static string CountField(string path) => $"""
            CASE WHEN json_type(body, '{path}') IS NULL OR json_type(body, '{path}') = 'null' THEN NULL
                 WHEN json_type(body, '{path}') = 'integer' AND typeof(json_extract(body, '{path}')) = 'integer'
                   THEN json_extract(body, '{path}') ELSE -1 END
            """;
        command.CommandText = $"""
            WITH identities AS (
                SELECT sequence, thread_id,
                    CASE WHEN json_valid(payload_json)
                        THEN CASE WHEN json_type(payload_json, '$.turnId') = 'text'
                            THEN json_extract(payload_json, '$.turnId') END END AS id
                FROM events
                WHERE event_type = 'turn.completed' AND occurred_at >= $from AND occurred_at <= $through
                  AND ($includeThrough OR occurred_at < $through)
            ), single_ids AS (
                SELECT min(sequence) AS sequence FROM identities
                WHERE length(id) = 37 AND length(CAST(id AS BLOB)) = 37 AND substr(id, 1, 5) = 'turn:'
                  AND substr(id, 6) NOT GLOB '*[^0-9a-f]*'
                GROUP BY thread_id, id HAVING COUNT(*) = 1
            ), local_events AS (
                SELECT CASE WHEN json_valid(payload_json) THEN payload_json END AS body, occurred_at
                FROM single_ids JOIN events USING (sequence)
            ), eligible AS (
                SELECT body, occurred_at, json_extract(body, '$.execution.selection.driver') AS driver
                FROM local_events
                WHERE json_type(body, '$') = 'object'
                  AND json_type(body, '$.execution') = 'object'
                  AND json_type(body, '$.execution.selection') = 'object'
                  AND NOT EXISTS (SELECT key FROM json_each(body) GROUP BY key HAVING COUNT(*) > 1)
                  AND NOT EXISTS (SELECT key FROM json_each(body, '$.execution') GROUP BY key HAVING COUNT(*) > 1)
                  AND NOT EXISTS (SELECT key FROM json_each(body, '$.execution.selection') GROUP BY key HAVING COUNT(*) > 1)
                  AND json_type(body, '$.execution.started') = 'true'
                  AND json_type(body, '$.execution.isAgentWake') = 'false'
                  AND coalesce(json_type(body, '$.isInherited'), 'false') = 'false'
                  AND json_type(body, '$.execution.status') = 'integer'
                  AND json_extract(body, '$.execution.status') = $completed
                  AND json_type(body, '$.execution.nativeSessionConfirmed') = 'true'
                  AND json_type(body, '$.execution.sessionScope') = 'text'
                  AND length(json_extract(body, '$.execution.sessionScope')) = 64
                  AND length(CAST(json_extract(body, '$.execution.sessionScope') AS BLOB)) = 64
                  AND json_extract(body, '$.execution.sessionScope') NOT GLOB '*[^0-9A-F]*'
                  AND json_type(body, '$.execution.sessionId') = 'text'
                  AND length(json_extract(body, '$.execution.sessionId')) BETWEEN 1 AND 160
                  AND json_type(body, '$.execution.selection.modelId') = 'text'
                  AND length(json_extract(body, '$.execution.selection.modelId')) BETWEEN 1 AND 200
                  AND json_type(body, '$.execution.selection.driver') = 'integer'
            )
            SELECT driver, json_extract(body, '$.execution.selection.modelId'),
                json_extract(body, '$.execution.sessionId'),
                CASE driver WHEN $codex THEN {CountField("$.execution.codexUsage.observedTurn.input")}
                    WHEN $claude THEN {CountField("$.execution.claudeUsage.inputTokens")} END,
                CASE driver WHEN $codex THEN {CountField("$.execution.codexUsage.observedTurn.output")}
                    WHEN $claude THEN {CountField("$.execution.claudeUsage.outputTokens")} END,
                CASE driver WHEN $codex THEN {CountField("$.execution.codexUsage.observedTurn.cachedInput")}
                    WHEN $claude THEN {CountField("$.execution.claudeUsage.cachedInputTokens")} END,
                CASE driver WHEN $codex THEN {CountField("$.execution.codexUsage.observedTurn.cacheWriteInput")}
                    WHEN $claude THEN {CountField("$.execution.claudeUsage.cacheCreationTokens")} END,
                CASE WHEN
                    (json_type(body, '$.execution.nativeSteerMessages') IS NULL
                     OR json_type(body, '$.execution.nativeSteerMessages') = 'null'
                     OR (json_type(body, '$.execution.nativeSteerMessages') = 'array'
                         AND json_array_length(body, '$.execution.nativeSteerMessages') = 0))
                    AND (json_type(body, '$.execution.nativeFollowUps') IS NULL
                     OR json_type(body, '$.execution.nativeFollowUps') = 'null'
                     OR (json_type(body, '$.execution.nativeFollowUps') = 'array'
                         AND json_array_length(body, '$.execution.nativeFollowUps') = 0))
                    THEN 1 ELSE 0 END, CASE WHEN typeof(occurred_at) = 'text' THEN occurred_at END
            FROM eligible
            WHERE (driver = $codex AND json_type(body, '$.execution.codexUsage') = 'object'
                   AND json_type(body, '$.execution.codexUsage.observedTurn') = 'object'
                   AND json_type(body, '$.execution.codexUsage.turnCompleted') = 'true'
                   AND json_type(body, '$.execution.codexUsage.hasSubagents') = 'false'
                   AND NOT EXISTS (SELECT key FROM json_each(body, '$.execution.codexUsage') GROUP BY key HAVING COUNT(*) > 1)
                   AND NOT EXISTS (SELECT key FROM json_each(body, '$.execution.codexUsage.observedTurn') GROUP BY key HAVING COUNT(*) > 1))
               OR (driver = $claude AND json_type(body, '$.execution.claudeUsage') = 'object'
                   AND json_type(body, '$.execution.claudeUsage.status') = 'integer'
                   AND json_extract(body, '$.execution.claudeUsage.status') = $complete
                   AND json_type(body, '$.execution.claudeUsage.hasSubagents') = 'false'
                   AND NOT EXISTS (SELECT key FROM json_each(body, '$.execution.claudeUsage') GROUP BY key HAVING COUNT(*) > 1))
            LIMIT {LocalMeasuredRecordLimit + 1};
            """;
        command.Parameters.AddWithValue("$from", start.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$through", end.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$includeThrough", includeThrough ? 1 : 0);
        command.Parameters.AddWithValue("$completed", (int)ThreadStatus.Completed);
        command.Parameters.AddWithValue("$codex", (int)ProviderDriverKind.Codex);
        command.Parameters.AddWithValue("$claude", (int)ProviderDriverKind.Claude);
        command.Parameters.AddWithValue("$complete", (int)ClaudeUsageStatus.Complete);
        var groups = new Dictionary<(ProviderDriverKind Driver, string Model), LocalModelTokenSummary>();
        var chart = new LocalTokenChartBuilder(start, end, includeThrough);
        var modelCharts = new Dictionary<(ProviderDriverKind Driver, string Model), LocalTokenChartBuilder>();
        // Only bounded aggregate counters per already-admitted model/bucket;
        // never retain event bodies or perform another event scan for pricing.
        var periods = new Dictionary<(ProviderDriverKind Driver, string Model), LocalModelTokenSummary?[]>();
        using var reader = command.ExecuteReader();
        var inspected = 0;
        while (reader.Read())
        {
            if (++inspected > LocalMeasuredRecordLimit)
            {
                // A stopped scan cannot claim a complete rejected-row count.
                rejected = 0;
                return new([], LimitExceeded: true);
            }
            var driver = (ProviderDriverKind)reader.GetInt64(0);
            var model = reader.GetString(1);
            if (model.Length is 0 or > 200 || string.IsNullOrWhiteSpace(model) ||
                model.Any(ch => char.IsControl(ch) || char.GetUnicodeCategory(ch) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) ||
                !ProviderSessionCheckpoint.IsNativeSessionId(reader.GetString(2)))
            {
                rejected++;
                continue;
            }

            long? input = ReadCount(3), output = ReadCount(4), read = ReadCount(5), write = ReadCount(6);
            if (input is not { } knownInput || knownInput < 0 || output is not { } knownOutput || knownOutput < 0 ||
                read < 0 || write < 0 || read > knownInput || write > knownInput ||
                driver == ProviderDriverKind.Claude && (decimal)(read ?? 0) + (write ?? 0) > knownInput)
            {
                rejected++;
                continue;
            }

            var key = (driver, model);
            if (!groups.TryGetValue(key, out var group))
            {
                if (groups.Count == LocalMeasuredModelLimit)
                {
                    rejected = 0;
                    return new([], LimitExceeded: true);
                }
                group = new(driver, model, 0, 0, 0, 0, 0, 0, 0);
                modelCharts.Add(key, new LocalTokenChartBuilder(start, end, includeThrough));
                periods.Add(key, new LocalModelTokenSummary?[chart.PeriodCount]);
            }
            var timestamp = reader.IsDBNull(8) ? null : reader.GetString(8);
            var total = (decimal)knownInput + knownOutput;
            chart.Add(timestamp, driver, total);
            var periodIndex = modelCharts[key].Add(timestamp, driver, total);
            // Both providers report total input with cache subsets already
            // included. Never substitute last-response/thread totals or add
            // cache subsets again. Decimal totals cannot overflow this bound.
            // Claude accounting accepts only JS-safe integers; even if
            // a malformed persisted value slips into the raw counter view,
            // it cannot become a monetary estimate. Both disjoint subsets
            // must be explicitly measured, including actual zero.
            const long claudeCounterMaximum = 9_007_199_254_740_991;
            // A steered result may aggregate a missing cache segment into a
            // known total. Its original model/category provenance is not
            // complete enough for pricing, even when aggregate fields exist.
            var priceEligible = driver == ProviderDriverKind.Claude && read.HasValue && write.HasValue &&
                knownInput <= claudeCounterMaximum && knownOutput <= claudeCounterMaximum && reader.GetInt64(7) == 1;
            groups[key] = AddObservation(group);
            if (periodIndex >= 0)
            {
                var buckets = periods[key];
                buckets[periodIndex] = AddObservation(buckets[periodIndex] ??
                    new LocalModelTokenSummary(driver, model, 0, 0, 0, 0, 0, 0, 0));
            }

            LocalModelTokenSummary AddObservation(LocalModelTokenSummary current) => current with
            {
                Records = current.Records + 1,
                ReferenceEligibleRecords = current.ReferenceEligibleRecords + (priceEligible ? 1 : 0),
                Input = current.Input + knownInput, Output = current.Output + knownOutput,
                CacheRead = current.CacheRead + (read ?? 0), CacheReadRecords = current.CacheReadRecords + (read.HasValue ? 1 : 0),
                CacheWrite = current.CacheWrite + (write ?? 0), CacheWriteRecords = current.CacheWriteRecords + (write.HasValue ? 1 : 0)
            };
        }
        if (groups.Count == 0) return null;
        var rows = groups.Values.OrderBy(row => row.Driver).ThenBy(row => row.ModelId, StringComparer.Ordinal).ToArray();
        var completeChart = chart.Build();
        if (completeChart is not null) periodObservations = periods;
        // A globally unproven timestamp suppresses all charts, even when an
        // individual model's timestamps happen to be valid.
        return new(rows) { Chart = completeChart, ModelCharts = completeChart is null ? [] :
            rows.Select(row => new LocalModelTokenChart(row.Driver, row.ModelId,
                modelCharts[(row.Driver, row.ModelId)].Build()!)).ToArray() };

        long? ReadCount(int index) => reader.IsDBNull(index) ? null : reader.GetInt64(index);
    }
}
