using System.Text.Json;
using System.Text.Json.Serialization;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Persistence;

// Transient identity of the row the user chose, never serialized as history.
public sealed record PalettePickOrigin(string ThreadId, string ProjectId, string ProjectName,
    string Title, string Branch, bool TitleWon);

public sealed record PaletteThreadPick(string ThreadId, string Query, DateTimeOffset At)
{
    // Only the most recent eligible title pick carries the aggregate. Existing v1
    // picks and non-title picks keep their precedence but do not create opens.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Score { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ScoredAt { get; init; }

    private const long DedupeMs = 10 * 60 * 1000;
    private const double HalfLifeMs = 14d * 24 * 60 * 60 * 1000;
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(21);
    internal const int Limit = 192;
    internal bool IsRecent(DateTimeOffset now) => At <= now && now - At <= Lifetime;
    internal static double Decay(DateTimeOffset now, DateTimeOffset at) =>
        Math.Pow(2, -Math.Max(0, now.ToUnixTimeMilliseconds() - at.ToUnixTimeMilliseconds()) / HalfLifeMs);

    // Even one counted open every ten minutes indefinitely has a limit below 3000.
    public bool HasOpenScore(DateTimeOffset now) => IsRecent(now) && Score is >= 1 and <= 3000 &&
        (ScoredAt is not { } anchor || anchor <= At &&
            At.ToUnixTimeMilliseconds() - anchor.ToUnixTimeMilliseconds() < DedupeMs);

    internal static List<PaletteThreadPick> Record(IReadOnlyList<PaletteThreadPick> current,
        string id, string key, DateTimeOffset now, bool titleHit)
    {
        var recent = current.Where(row => row.IsRecent(now)).Take(Limit).ToList();
        var previous = recent.FirstOrDefault(row => row.ThreadId == id && row.HasOpenScore(now));
        // The carrier's At is its last real title open, not the time of a
        // metadata pick that happened to share the same clipped key.
        if (!titleHit && previous?.Query == key) return recent;
        var next = new PaletteThreadPick(id, key, now);
        if (titleHit)
        {
            if (previous is null) next = next with { Score = 1 };
            else
            {
                var anchor = previous.ScoredAt ?? previous.At;
                next = now.ToUnixTimeMilliseconds() - anchor.ToUnixTimeMilliseconds() < DedupeMs
                    ? next with { Score = previous.Score, ScoredAt = anchor == now ? null : anchor }
                    : next with { Score = 1 + previous.Score * Decay(now, anchor) };
            }
        }
        var result = recent.Where(row => row.ThreadId != id || row.Query != key)
            .Select(row => titleHit && row.ThreadId == id && row.Score is not null
                ? row with { Score = null, ScoredAt = null } : row)
            .Prepend(next).OrderByDescending(row => row.At)
            .GroupBy(row => row.ThreadId, StringComparer.Ordinal)
            .SelectMany(group => !titleHit && previous is not null && group.Key == id
                ? group.OrderByDescending(row => ReferenceEquals(row, previous)).Take(3) : group.Take(3))
            .OrderByDescending(row => row.At).Take(Limit).ToList();
        // At global capacity prefer declining an optional metadata insertion
        // to discarding a valid score (including a different thread's).
        if (!titleHit && recent.Count == Limit &&
            recent.Count(row => row.HasOpenScore(now)) > result.Count(row => row.HasOpenScore(now))) return recent;
        return result;
    }
}

// Malformed optional additions must not invalidate the rest of an otherwise usable v1 list.
internal sealed record StoredPalettePick(string ThreadId, string Query, DateTimeOffset At)
{
    public JsonElement Score { get; init; }
    public JsonElement ScoredAt { get; init; }

    internal PaletteThreadPick Decode(DateTimeOffset now)
    {
        var pick = new PaletteThreadPick(ThreadId, Query, At);
        if (Score.ValueKind != JsonValueKind.Number || !Score.TryGetDouble(out var score)) return pick;
        DateTimeOffset? anchor = null;
        if (ScoredAt.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            if (ScoredAt.ValueKind != JsonValueKind.String || !ScoredAt.TryGetDateTimeOffset(out var at)) return pick;
            anchor = at;
        }
        var candidate = pick with { Score = score, ScoredAt = anchor };
        return candidate.HasOpenScore(now) ? candidate : pick;
    }
}

[JsonSerializable(typeof(List<StoredPalettePick>))]
[JsonSerializable(typeof(List<PaletteThreadPick>))]
internal sealed partial class PaletteThreadPicksJson : JsonSerializerContext;

public sealed partial class SqliteOrchestrationEngine
{
    private const string PalettePicksKey = "palette.thread-picks.v1";
    private const int PalettePicksMaxLength = 128000;

    public IReadOnlyList<PaletteThreadPick> ReadPaletteThreadPicks(DateTimeOffset now) =>
        DecodePalettePicks(ReadSetting(PalettePicksKey), now);

    public void RecordPaletteThreadPick(string threadId, string query, DateTimeOffset now) =>
        WritePaletteThreadPick(threadId, query, now, null, titleHit: false);

    public void RecordPaletteThreadPick(PalettePickOrigin origin, ThreadSearchQuery source, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(origin.ProjectId)) return;
        var key = source.PalettePickKey;
        // Qualify the uncut query; the persisted key alone cannot prove a title match.
        var title = source.ScorePaletteTerm(origin.Title);
        var projectTerm = ScratchProjectIdentity.PaletteProjectTerm(origin.ProjectId, origin.ProjectName);
        var titleHit = origin.TitleWon && key.Length >= 3 && title >= 8 &&
            title >= source.ScorePaletteTerm(projectTerm) && title >= source.ScorePaletteTerm(origin.Branch) &&
            title >= source.ScorePaletteThreadFields(origin.Title, projectTerm, origin.Branch);
        WritePaletteThreadPick(origin.ThreadId, key, now, origin, titleHit);
    }

    private void WritePaletteThreadPick(string threadId, string query, DateTimeOffset now,
        PalettePickOrigin? origin, bool titleHit)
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
        var snapshot = PaletteThreadPick.Record(current, threadId, query, now, titleHit);
        if (snapshot.SequenceEqual(current) || EncodePalettePicks(snapshot, titleHit) is not { } encoded) return;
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
                  AND ($project IS NULL OR (
                    t.project_id = $project AND t.title = $title
                    AND CASE WHEN json_valid(t.payload_json)
                      THEN json_extract(t.payload_json, '$.projectName') = $name ELSE 0 END
                    AND CASE WHEN substr(u.branch, 1, 11) = 'refs/heads/'
                      THEN substr(u.branch, 12) ELSE COALESCE(u.branch, '') END = $branch))
                  AND CASE WHEN config.value IS NULL THEN 1 WHEN json_valid(config.value)
                    THEN COALESCE(json_extract(config.value, '$.archived'), 0) = 0
                      AND COALESCE(json_extract(config.value, '$.remoteHost'), '') = ''
                    ELSE 0 END)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        set.Parameters.AddWithValue("$key", PalettePicksKey);
        set.Parameters.AddWithValue("$thread", threadId);
        set.Parameters.AddWithValue("$project", (object?)origin?.ProjectId ?? DBNull.Value);
        set.Parameters.AddWithValue("$title", (object?)origin?.Title ?? DBNull.Value);
        set.Parameters.AddWithValue("$name", (object?)origin?.ProjectName ?? DBNull.Value);
        set.Parameters.AddWithValue("$branch", (object?)origin?.Branch ?? DBNull.Value);
        set.Parameters.AddWithValue("$value", encoded);
        set.ExecuteNonQuery();
        txn.Commit();
    }

    private static string? EncodePalettePicks(List<PaletteThreadPick> snapshot, bool titleHit)
    {
        // Long escaped IDs can reach the v1 size bound even before the count limit.
        var type = PaletteThreadPicksJson.Default.ListPaletteThreadPick;
        var json = JsonSerializer.Serialize(snapshot, type);
        if (json.Length <= PalettePicksMaxLength) return json;
        var keep = 0;
        var high = snapshot.Count;
        while (keep + 1 < high)
        {
            var count = (keep + high) / 2;
            if (JsonSerializer.Serialize(snapshot.GetRange(0, count), type).Length <= PalettePicksMaxLength)
                keep = count;
            else high = count;
        }
        if (!titleHit && snapshot.Skip(keep).Any(row => row.Score.HasValue)) return null;
        return JsonSerializer.Serialize(snapshot.GetRange(0, keep), type);
    }

    private static List<PaletteThreadPick> DecodePalettePicks(string? json, DateTimeOffset now)
    {
        if (json is null or { Length: > PalettePicksMaxLength }) return [];
        try
        {
            return (JsonSerializer.Deserialize(json, PaletteThreadPicksJson.Default.ListStoredPalettePick) ?? [])
                .Where(item => item is { ThreadId.Length: > 0 and <= 200, Query.Length: > 0 and <= 32 } &&
                    !item.Query.Any(char.IsControl))
                .Select(item => item.Decode(now)).Where(item => item.IsRecent(now))
                .OrderByDescending(item => item.At).Take(PaletteThreadPick.Limit).ToList();
        }
        catch (JsonException) { return []; }
    }
}
