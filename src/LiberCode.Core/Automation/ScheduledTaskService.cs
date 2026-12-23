using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Core.Automation;

public enum ScheduleTriggerKind
{
    Interval = 0,
    FixedTime = 1,
    Once = 2,
    Webhook = 3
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
    DateTimeOffset? LastRunAt = null,
    int? WeekdayMask = null,
    string? ProjectId = null,
    string? ProviderId = null,
    string? ModelId = null,
    string? ProviderDriver = null,
    string? DestinationThreadId = null,
    string? LastThreadId = null,
    string? LastRunStatus = null,
    string? EnvironmentHost = null,
    string? WorkspaceMode = null,
    string? WorkspaceBaseBranch = null,
    string? WorkspaceCheckout = null,
    bool AllowBackground = false,
    bool AllowLinuxBackground = false,
    string? ReasoningEffort = null);

public sealed record ScheduledOccurrence(string TaskId, DateTimeOffset DueAt);

/// <summary>A local preview of one exact occurrence, not approval or a reservation.</summary>
public sealed class ScheduledOccurrenceExpectation
{
    internal ScheduledOccurrenceExpectation(ScheduledTaskRecord reviewedDefinition, DateTimeOffset dueAt,
        Guid definitionRevision, string? storeIdentity, TimeZoneInfo? fixedTimeZone)
    {
        Definition = reviewedDefinition;
        DueAt = dueAt;
        DefinitionRevision = definitionRevision;
        StoreIdentity = storeIdentity;
        FixedTimeZone = fixedTimeZone;
    }

    public string TaskId => Definition.TaskId;
    public DateTimeOffset DueAt { get; }
    internal ScheduledTaskRecord Definition { get; }
    internal Guid DefinitionRevision { get; }
    internal string? StoreIdentity { get; }
    internal TimeZoneInfo? FixedTimeZone { get; }
}

public enum ScheduledDefinitionStatus
{
    Ready, Invalid, Disabled, Expired, AlreadyProcessed, NoRepresentableOccurrence
}

public readonly record struct ScheduledDefinitionPreview(ScheduledDefinitionStatus Status, DateTimeOffset? NextAt = null);

public sealed partial class ScheduledTaskService(TimeProvider? clock = null, TimeZoneInfo? timeZone = null)
{
    private static readonly TimeSpan FixedTimeGrace = TimeSpan.FromMinutes(10);
    private const long MinimumIntervalMs = 60_000;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly TimeZoneInfo _timeZone = timeZone ?? TimeZoneInfo.Utc;
    private readonly object _gate = new();
    private readonly Dictionary<string, ScheduleState> _tasks = new(StringComparer.Ordinal);
    private sealed record ScheduleState(ScheduledTaskRecord Record, DateTimeOffset? NextAt, DateTimeOffset? ProcessedDueAt = null,
        Guid DefinitionRevision = default);

    private readonly LocalStore? _store;

    private ScheduledTaskService(TimeProvider? clock, TimeZoneInfo timeZone, LocalStore store) : this(clock, timeZone)
    {
        _store = store;
    }

    /// <summary>
    /// Opens local schedule state with an explicit wall-clock timezone. Only
    /// interval, daily, and one-time schedules may be persisted. Opening the
    /// database, listing tasks, and inspecting due times never claim or run tasks.
    /// </summary>
    public static ScheduledTaskService OpenLocal(string databasePath, TimeZoneInfo timeZone, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        return new(clock, timeZone, new LocalStore(databasePath, timeZone.Id));
    }

    public IReadOnlyList<ScheduledTaskRecord> List()
    {
        lock (_gate) return (_store?.ReadAll() ?? _tasks.Values.ToArray()).Select(state => state.Record)
            .OrderBy(task => task.Title, StringComparer.Ordinal).ToArray();
    }

    public ScheduledTaskRecord Upsert(ScheduledTaskRecord record)
    {
        var id = string.IsNullOrWhiteSpace(record.TaskId) ? $"sched:{Guid.NewGuid():N}" : record.TaskId;
        var saved = record with { TaskId = id, RunAt = record.RunAt?.ToUniversalTime() };
        if (_store is not null) ValidateLocalDefinition(saved);
        return Mutate(id, previous => (UpdateState(saved, previous), saved));
    }

    public bool Delete(string taskId) => Mutate<bool>(taskId, existing => (null, existing is not null));

    public ScheduledTaskRecord? SetEnabled(string taskId, bool enabled) =>
        Mutate<ScheduledTaskRecord?>(taskId, existing =>
        {
            if (existing is null || existing.Record.Enabled == enabled) return (existing, existing?.Record);
            var updated = existing.Record with { Enabled = enabled };
            return (UpdateState(updated, existing), updated);
        });

    public DateTimeOffset? GetNextDueAt(string taskId)
    {
        lock (_gate)
            return _store is not null ? _store.Read(taskId)?.NextAt : _tasks.GetValueOrDefault(taskId)?.NextAt;
    }

    /// <summary>
    /// Evaluates a local draft definition without looking up a saved task,
    /// creating a job, or claiming an existing overdue occurrence.
    /// </summary>
    public ScheduledDefinitionPreview PreviewDefinition(ScheduledTaskRecord definition)
    {
        if (!HasValidLocalDefinition(definition)) return new(ScheduledDefinitionStatus.Invalid);
        return EvaluateFirstOccurrence(definition, _clock.GetUtcNow(), processedDue: null);
    }

    /// <summary>
    /// Returns occurrences eligible at one sampled instant, oldest first and
    /// then by ordinal task ID. No occurrence is reserved or processed, even
    /// when a daily slot is too late. A later claim can see different state.
    /// </summary>
    public IReadOnlyList<ScheduledOccurrence> PreviewDue() =>
        PreviewDueCore(static (state, due) => new ScheduledOccurrence(state.Record.TaskId, due));

    /// <summary>Captures opaque expectations for callers that will claim a previewed occurrence later.</summary>
    public IReadOnlyList<ScheduledOccurrenceExpectation> PreviewDueForClaim()
    {
        var identity = _store?.Identity;
        return PreviewDueCore((state, due) => new ScheduledOccurrenceExpectation(state.Record, due, state.DefinitionRevision,
            identity, state.Record.TriggerKind == ScheduleTriggerKind.FixedTime ? _timeZone : null));
    }

    private IReadOnlyList<T> PreviewDueCore<T>(Func<ScheduleState, DateTimeOffset, T> project)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var dueOccurrences = new List<(ScheduleState State, DateTimeOffset Due)>();
            IEnumerable<ScheduleState> states = _store is null ? _tasks.Values : _store.ReadDue(now);
            foreach (var state in states)
                if (DueAt(state, now) is { } due && !MissedSlot(state, now, due))
                    dueOccurrences.Add((state, due));
            return dueOccurrences.OrderBy(occurrence => occurrence.Due)
                .ThenBy(occurrence => occurrence.State.Record.TaskId, StringComparer.Ordinal)
                .Select(occurrence => project(occurrence.State, occurrence.Due))
                .ToArray();
        }
    }

    /// <summary>
    /// Claims a due occurrence at most once for this store (or this in-memory
    /// service). This does not dispatch a task or update LastRunAt. A registered
    /// one-off stays eligible after its due time; daily slots polled more than
    /// ten minutes late are skipped, not replayed.
    /// </summary>
    public ScheduledOccurrence? TryClaimDue(string taskId) => ClaimDue(taskId, null);

    /// <summary>
    /// Claims exactly the still-current previewed definition and UTC slot.
    /// Stale, replaced, late or already claimed expectations change nothing.
    /// This method does not dispatch a task or update LastRunAt.
    /// </summary>
    public ScheduledOccurrence? TryClaimPreviewedDue(ScheduledOccurrenceExpectation expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return MatchesPreviewStore(expected) ? ClaimDue(expected.TaskId, expected) : null;
    }

    /// <summary>Read-only exact preview validation; the slot still needs an atomic claim.</summary>
    public bool IsCurrentPreviewedDue(ScheduledOccurrenceExpectation expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (!MatchesPreviewStore(expected)) return false;
        lock (_gate)
        {
            var state = _store is { } store ? store.Read(expected.TaskId) : _tasks.GetValueOrDefault(expected.TaskId);
            var now = _clock.GetUtcNow();
            return state is not null && DueAt(state, now) is { } due &&
                MatchesDueSlot(state, expected, due, MissedSlot(state, now, due));
        }
    }

    private bool MatchesPreviewStore(ScheduledOccurrenceExpectation expected) =>
        string.Equals(expected.StoreIdentity, _store?.Identity,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
        (expected.FixedTimeZone is not { } zone ||
            (string.Equals(zone.Id, _timeZone.Id, StringComparison.Ordinal) && zone.HasSameRules(_timeZone)));

    private static bool MatchesDueSlot(ScheduleState state, ScheduledOccurrenceExpectation expected,
        DateTimeOffset due, bool missed) =>
        !missed && expected.DueAt == due && expected.DefinitionRevision == state.DefinitionRevision &&
        SameDefinition(expected.Definition, state.Record);

    private ScheduledOccurrence? ClaimDue(string taskId, ScheduledOccurrenceExpectation? expected) =>
        Mutate<ScheduledOccurrence?>(taskId, state =>
        {
            if (state is null) return (null, null);
            var now = _clock.GetUtcNow();
            if (DueAt(state, now) is not { } due) return (state, null);
            var missed = MissedSlot(state, now, due);
            if (expected is not null && !MatchesDueSlot(state, expected, due, missed))
                return (state, null);
            var updated = state with { NextAt = NextOccurrence(state.Record, now), ProcessedDueAt = due };
            return (updated, missed ? null : new(taskId, due));
        });

    private static DateTimeOffset? DueAt(ScheduleState state, DateTimeOffset now) =>
        state.Record.Enabled && state.Record.LastRunStatus != "running" && state.NextAt is { } due && now >= due ? due : null;

    private static bool MissedSlot(ScheduleState state, DateTimeOffset now, DateTimeOffset due) =>
        state.Record.TriggerKind == ScheduleTriggerKind.FixedTime && now - due > FixedTimeGrace;

    private T Mutate<T>(string taskId, Func<ScheduleState?, (ScheduleState? State, T Result)> apply)
    {
        lock (_gate)
        {
            if (_store is not null) return _store.Mutate(taskId, apply);
            var (updated, result) = apply(_tasks.GetValueOrDefault(taskId));
            if (updated is null) _tasks.Remove(taskId);
            else _tasks[taskId] = updated;
            return result;
        }
    }

    private static void ValidateLocalDefinition(ScheduledTaskRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.TaskId) || !HasValidLocalDefinition(record))
            throw new ArgumentException("Only valid non-webhook schedules with valid workspace metadata and without secrets can be stored locally.", nameof(record));
    }

    private static bool HasValidLocalDefinition(ScheduledTaskRecord record) => record.WebhookSecret is null && HasValidWorkspaceDefinition(record) &&
        (record.TriggerKind switch
        {
            ScheduleTriggerKind.Interval => record.IntervalMs is > 0,
            ScheduleTriggerKind.FixedTime => ParseTime(record.TimeOfDay) is not null && record.WeekdayMask is null or (> 0 and <= 127),
            ScheduleTriggerKind.Once => record.RunAt is not null,
            _ => false
        });

    private ScheduleState UpdateState(ScheduledTaskRecord task, ScheduleState? previous)
    {
        if (previous is null || !SameSchedule(previous.Record, task))
            return new(task, FirstOccurrence(task, null), DefinitionRevision: Guid.NewGuid());
        return previous with
        {
            Record = task,
            DefinitionRevision = SameDefinition(previous.Record, task) ? previous.DefinitionRevision : Guid.NewGuid(),
            NextAt = previous.Record.Enabled == task.Enabled
                ? previous.NextAt : FirstOccurrence(task, previous.ProcessedDueAt)
        };
    }

    private DateTimeOffset? FirstOccurrence(ScheduledTaskRecord task, DateTimeOffset? processedDue)
    {
        if (!task.Enabled) return null;
        return EvaluateFirstOccurrence(task, _clock.GetUtcNow(), processedDue) switch
        {
            { Status: ScheduledDefinitionStatus.Invalid } =>
                throw new ArgumentException("A one-time schedule needs a run time.", nameof(task)),
            { Status: ScheduledDefinitionStatus.Expired } =>
                throw new ArgumentException("The run time has passed. Pick a time in the future.", nameof(task)),
            var preview => preview.NextAt
        };
    }

    private ScheduledDefinitionPreview EvaluateFirstOccurrence(ScheduledTaskRecord task, DateTimeOffset now, DateTimeOffset? processedDue)
    {
        if (!task.Enabled) return new(ScheduledDefinitionStatus.Disabled);
        if (task.TriggerKind != ScheduleTriggerKind.Once)
        {
            var after = processedDue is { } processed && processed > now ? processed : now;
            return NextOccurrence(task, after) is { } next
                ? new(ScheduledDefinitionStatus.Ready, next) : new(ScheduledDefinitionStatus.NoRepresentableOccurrence);
        }
        if (task.RunAt is not { } due) return new(ScheduledDefinitionStatus.Invalid);
        if (processedDue is not null || task.LastRunAt is { } last && last >= due)
            return new(ScheduledDefinitionStatus.AlreadyProcessed);
        if (due <= now) return new(ScheduledDefinitionStatus.Expired);
        return new(ScheduledDefinitionStatus.Ready, due.ToUniversalTime());
    }

    private DateTimeOffset? NextOccurrence(ScheduledTaskRecord task, DateTimeOffset after)
    {
        try
        {
            if (task.TriggerKind == ScheduleTriggerKind.Interval && task.IntervalMs is > 0 and var milliseconds)
                return after.ToUniversalTime().AddMilliseconds(Math.Max(MinimumIntervalMs, milliseconds));
            if (task.TriggerKind != ScheduleTriggerKind.FixedTime || ParseTime(task.TimeOfDay) is not { } time) return null;

            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(after, _timeZone).DateTime);
            for (var offset = 0; offset <= 7; offset++)
            {
                var day = date.AddDays(offset);
                if (((task.WeekdayMask ?? 127) & (1 << (int)day.DayOfWeek)) == 0) continue;
                var candidate = ResolveWallTime(day.ToDateTime(time));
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

    private static bool SameDefinition(ScheduledTaskRecord left, ScheduledTaskRecord right) =>
        (left with { LastRunAt = right.LastRunAt, LastThreadId = right.LastThreadId, LastRunStatus = right.LastRunStatus }) == right;

    private static bool SameSchedule(ScheduledTaskRecord left, ScheduledTaskRecord right) =>
        left.TriggerKind == right.TriggerKind && (left.TriggerKind switch
        {
            ScheduleTriggerKind.Once => left.RunAt == right.RunAt,
            ScheduleTriggerKind.FixedTime => ParseTime(left.TimeOfDay) == ParseTime(right.TimeOfDay) &&
                (left.WeekdayMask ?? 127) == (right.WeekdayMask ?? 127),
            ScheduleTriggerKind.Interval => left.IntervalMs is > 0 and var leftMs &&
                right.IntervalMs is > 0 and var rightMs
                    ? Math.Max(MinimumIntervalMs, leftMs) == Math.Max(MinimumIntervalMs, rightMs)
                    : left.IntervalMs == right.IntervalMs,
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
