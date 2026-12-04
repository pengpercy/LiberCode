using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Core.Automation;

public enum ScheduleTriggerKind
{
    Interval,
    FixedTime,
    Once,
    Webhook
}

public sealed record ScheduledTaskRecord(
    string TaskId,
    string Title,
    string Prompt,
    ScheduleTriggerKind TriggerKind,
    bool Enabled,
    long? IntervalMs = null,
    string? TimeOfDay = null,
    DateTimeOffset? RunAt = null,
    string? WebhookSecret = null,
    DateTimeOffset? LastRunAt = null);

public sealed record ScheduledOccurrence(string TaskId, DateTimeOffset DueAt);

public sealed class ScheduledTaskService(TimeProvider? clock = null, TimeZoneInfo? timeZone = null)
{
    private static readonly TimeSpan FixedTimeGrace = TimeSpan.FromMinutes(10);
    private const long MinimumIntervalMs = 60_000;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly TimeZoneInfo _timeZone = timeZone ?? TimeZoneInfo.Utc;
    private readonly object _gate = new();
    private readonly Dictionary<string, ScheduleState> _tasks = new(StringComparer.Ordinal);
    private sealed record ScheduleState(ScheduledTaskRecord Record, DateTimeOffset? NextAt, DateTimeOffset? ProcessedDueAt = null);

    public IReadOnlyList<ScheduledTaskRecord> List()
    {
        lock (_gate) return _tasks.Values.Select(state => state.Record)
            .OrderBy(task => task.Title, StringComparer.Ordinal).ToArray();
    }

    public ScheduledTaskRecord Upsert(ScheduledTaskRecord record)
    {
        var id = string.IsNullOrWhiteSpace(record.TaskId) ? $"sched:{Guid.NewGuid():N}" : record.TaskId;
        var saved = record with { TaskId = id };
        lock (_gate)
        {
            _tasks.TryGetValue(id, out var existing);
            _tasks[id] = UpdateState(saved, existing);
            return saved;
        }
    }

    public bool Delete(string taskId)
    {
        lock (_gate) return _tasks.Remove(taskId);
    }

    public ScheduledTaskRecord? SetEnabled(string taskId, bool enabled)
    {
        lock (_gate)
        {
            if (!_tasks.TryGetValue(taskId, out var existing)) return null;
            if (existing.Record.Enabled == enabled) return existing.Record;
            var updated = existing.Record with { Enabled = enabled };
            _tasks[taskId] = UpdateState(updated, existing);
            return updated;
        }
    }

    public DateTimeOffset? GetNextDueAt(string taskId)
    {
        lock (_gate) return _tasks.TryGetValue(taskId, out var state) ? state.NextAt : null;
    }

    /// <summary>
    /// Claims a due occurrence at most once within this process. This does not dispatch
    /// a task or update LastRunAt. A registered one-off stays eligible after its due
    /// time; daily slots polled more than ten minutes late are skipped, not replayed.
    /// </summary>
    public ScheduledOccurrence? TryClaimDue(string taskId)
    {
        lock (_gate)
        {
            if (!_tasks.TryGetValue(taskId, out var state) || state.NextAt is not { } due) return null;
            var now = _clock.GetUtcNow();
            if (now < due) return null;
            _tasks[taskId] = state with { NextAt = NextOccurrence(state.Record, now), ProcessedDueAt = due };
            return state.Record.TriggerKind == ScheduleTriggerKind.FixedTime && now - due > FixedTimeGrace
                ? null : new(taskId, due);
        }
    }

    private ScheduleState UpdateState(ScheduledTaskRecord task, ScheduleState? previous)
    {
        if (previous is null || !SameSchedule(previous.Record, task))
            return new(task, FirstOccurrence(task, null));
        return previous with
        {
            Record = task,
            NextAt = previous.Record.Enabled == task.Enabled
                ? previous.NextAt : FirstOccurrence(task, previous.ProcessedDueAt)
        };
    }

    private DateTimeOffset? FirstOccurrence(ScheduledTaskRecord task, DateTimeOffset? processedDue)
    {
        if (!task.Enabled) return null;
        var now = _clock.GetUtcNow();
        if (task.TriggerKind != ScheduleTriggerKind.Once)
            return NextOccurrence(task, processedDue is { } processed && processed > now ? processed : now);
        if (task.RunAt is not { } due)
            throw new ArgumentException("A one-time schedule needs a run time.", nameof(task));
        if (processedDue is not null || task.LastRunAt is { } last && last >= due) return null;
        if (due <= now)
            throw new ArgumentException("The run time has passed. Pick a time in the future.", nameof(task));
        return due.ToUniversalTime();
    }

    private DateTimeOffset? NextOccurrence(ScheduledTaskRecord task, DateTimeOffset after)
    {
        try
        {
            if (task.TriggerKind == ScheduleTriggerKind.Interval && task.IntervalMs is > 0 and var milliseconds)
                return after.ToUniversalTime().AddMilliseconds(Math.Max(MinimumIntervalMs, milliseconds));
            if (task.TriggerKind != ScheduleTriggerKind.FixedTime || ParseTime(task.TimeOfDay) is not { } time) return null;

            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(after, _timeZone).DateTime);
            for (var offset = 0; offset <= 1; offset++)
            {
                var candidate = ResolveWallTime(date.AddDays(offset).ToDateTime(time));
                if (candidate > after) return candidate;
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            // The next occurrence falls beyond the representable instant range.
        }
        return null;
    }

    private DateTimeOffset ResolveWallTime(DateTime local)
    {
        if (_timeZone.IsInvalidTime(local))
        {
            // Preserve the minute within the skipped block (02:30 -> 03:30 for a 1h gap).
            // The valid offset on each side identifies even a non-hour adjustment.
            var before = local;
            var after = local;
            do before = before.AddHours(-1); while (_timeZone.IsInvalidTime(before));
            do after = after.AddHours(1); while (_timeZone.IsInvalidTime(after));
            local += _timeZone.GetUtcOffset(after) - _timeZone.GetUtcOffset(before);
        }

        // The larger UTC offset maps to the earlier instant in the repeated hour.
        var offset = _timeZone.IsAmbiguousTime(local)
            ? _timeZone.GetAmbiguousTimeOffsets(local).Max()
            : _timeZone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private static TimeOnly? ParseTime(string? time) =>
        TimeOnly.TryParseExact(time?.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var result) ? result : null;

    private static bool SameSchedule(ScheduledTaskRecord left, ScheduledTaskRecord right) =>
        left.TriggerKind == right.TriggerKind && (left.TriggerKind switch
        {
            ScheduleTriggerKind.Once => left.RunAt == right.RunAt,
            ScheduleTriggerKind.FixedTime => ParseTime(left.TimeOfDay) == ParseTime(right.TimeOfDay),
            ScheduleTriggerKind.Interval => left.IntervalMs == right.IntervalMs,
            _ => true
        });

    /// <summary>
    /// Constant-time HMAC-SHA256 webhook signature verification (supports optional prefix like "sha256=").
    /// </summary>
    public static bool VerifyWebhookHmacSha256(string secret, ReadOnlySpan<byte> payload, string signatureHeader, string prefix = "sha256=")
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(signatureHeader))
            return false;

        var rawSig = signatureHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? signatureHeader[prefix.Length..]
            : signatureHeader;

        var keyBytes = Encoding.UTF8.GetBytes(secret);
        Span<byte> computed = stackalloc byte[32];
        HMACSHA256.HashData(keyBytes, payload, computed);
        var expectedHex = Convert.ToHexString(computed).ToLowerInvariant();
        var actualHex = rawSig.Trim().ToLowerInvariant();

        if (expectedHex.Length != actualHex.Length)
            return false;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expectedHex),
            Encoding.ASCII.GetBytes(actualHex));
    }
}
