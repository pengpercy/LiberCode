using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record PaletteThreadPick(string ThreadId, string Query, DateTimeOffset At);

[JsonSerializable(typeof(List<PaletteThreadPick>))]
internal sealed partial class PaletteThreadPicksJson : JsonSerializerContext;

public sealed partial class SqliteOrchestrationEngine
{
    private const string PalettePicksKey = "palette.thread-picks.v1";
    private const int PalettePicksLimit = 192;
    private static readonly TimeSpan PalettePickLifetime = TimeSpan.FromDays(21);

    public IReadOnlyList<PaletteThreadPick> ReadPaletteThreadPicks(DateTimeOffset now) =>
        DecodePalettePicks(ReadSetting(PalettePicksKey), now);

    public void RecordPaletteThreadPick(string threadId, string query, DateTimeOffset now)
    {
        if (threadId.Length is 0 or > 200 || query.Length is 0 or > 32 || query.Any(char.IsControl)) return;
        using var conn = OpenConnection();
        using var txn = conn.BeginTransaction(deferred: false);
        using var get = conn.CreateCommand();
        get.Transaction = txn;
        get.CommandText = """
            SELECT value FROM app_settings WHERE key = $key;
            """;
        get.Parameters.AddWithValue("$key", PalettePicksKey);
        var current = DecodePalettePicks(get.ExecuteScalar() as string, now);
        var snapshot = current.Where(item => item.ThreadId != threadId || item.Query != query)
            .Prepend(new PaletteThreadPick(threadId, query, now))
            .OrderByDescending(item => item.At)
            .GroupBy(item => item.ThreadId, StringComparer.Ordinal).SelectMany(group => group.Take(3))
            .OrderByDescending(item => item.At).Take(PalettePicksLimit).ToList();
        using var set = conn.CreateCommand();
        set.Transaction = txn;
        set.CommandText = """
            INSERT INTO app_settings (key, value)
            SELECT $key, $value
            WHERE EXISTS (
                SELECT 1 FROM threads t
                LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
                LEFT JOIN app_settings config ON config.key = 'project.settings:' || t.project_id
                WHERE t.thread_id = $thread AND COALESCE(u.is_archived, 0) = 0
                  AND CASE WHEN config.value IS NULL THEN 1 WHEN json_valid(config.value)
                    THEN COALESCE(json_extract(config.value, '$.archived'), 0) = 0
                      AND COALESCE(json_extract(config.value, '$.remoteHost'), '') = ''
                    ELSE 0 END)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        set.Parameters.AddWithValue("$key", PalettePicksKey);
        set.Parameters.AddWithValue("$thread", threadId);
        set.Parameters.AddWithValue("$value", JsonSerializer.Serialize(snapshot, PaletteThreadPicksJson.Default.ListPaletteThreadPick));
        set.ExecuteNonQuery();
        txn.Commit();
    }

    private static List<PaletteThreadPick> DecodePalettePicks(string? json, DateTimeOffset now)
    {
        if (json is null or { Length: > 128000 }) return [];
        try
        {
            return (JsonSerializer.Deserialize(json, PaletteThreadPicksJson.Default.ListPaletteThreadPick) ?? [])
                .Where(item => item is { ThreadId.Length: > 0 and <= 200, Query.Length: > 0 and <= 32 } &&
                    !item.Query.Any(char.IsControl) && item.At <= now && now - item.At <= PalettePickLifetime)
                .OrderByDescending(item => item.At).Take(PalettePicksLimit).ToList();
        }
        catch (JsonException) { return []; }
    }
}
