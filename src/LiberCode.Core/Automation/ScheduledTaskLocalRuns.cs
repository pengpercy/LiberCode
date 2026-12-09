using System.Globalization;

namespace LiberCode.Core.Automation;

public sealed record ScheduledTaskOverview(ScheduledTaskRecord Task, DateTimeOffset? NextAt);

public sealed partial class ScheduledTaskService
{
    public IReadOnlyList<ScheduledTaskOverview> ListOverview()
    {
        lock (_gate) return (_store?.ReadAll() ?? _tasks.Values.ToArray())
            .OrderBy(state => state.Record.Title, StringComparer.CurrentCulture)
            .Select(state => new ScheduledTaskOverview(state.Record, state.NextAt)).ToArray();
    }

    public static bool MatchesDefinition(ScheduledTaskRecord current, ScheduledTaskRecord expected) =>
        SameDefinition(current, expected);

    public bool TryDeleteLocalDefinition(ScheduledDefinitionEditBaseline baseline)
    {
        if (_store is not { } store || baseline.StoreIdentity != store.Identity) return false;
        return Mutate<bool>(baseline.Definition.TaskId, state =>
            state is not null && state.DefinitionRevision == baseline.Revision &&
            SameDefinition(state.Record, baseline.Definition) ? (null, true) : (state, false));
    }

    public string TimeZoneId => _timeZone.Id;
    public DateTimeOffset UtcNow => _clock.GetUtcNow();

    public DateTimeOffset? FromLocalTime(DateTime localTime)
    {
        var wallTime = DateTime.SpecifyKind(localTime, DateTimeKind.Unspecified);
        return _timeZone.IsInvalidTime(wallTime) ? null : ResolveWallTime(wallTime);
    }

    public DateTimeOffset ToLocalTime(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, _timeZone);

    private const string OnceEditorTimeFormat = "yyyy-MM-dd HH:mm";

    public string FormatOnceEditorTime(DateTimeOffset instant) =>
        ToLocalTime(instant).ToString(OnceEditorTimeFormat, CultureInfo.InvariantCulture);

    /// <summary>Interprets a one-time editor draft without creating or changing a schedule.</summary>
    public DateTimeOffset? ParseOnceEditorTime(string? value, DateTimeOffset? saved = null)
    {
        if (!DateTime.TryParseExact(value, OnceEditorTimeFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var wall) || _timeZone.IsInvalidTime(wall)) return null;
        if (saved is { } original)
        {
            var originalLocal = ToLocalTime(original);
            // The editor shows minutes, so an unchanged edit must not truncate
            // a stored instant's seconds or change the fold of a repeated hour.
            if (FormatOnceEditorTime(original) == value) return original;
            if (_timeZone.IsAmbiguousTime(wall) &&
                _timeZone.GetAmbiguousTimeOffsets(wall).Contains(originalLocal.Offset))
                return new DateTimeOffset(wall, originalLocal.Offset).ToUniversalTime();
        }
        return FromLocalTime(wall);
    }

    /// <summary>
    /// Marks previous-process run records interrupted without replaying their consumed slots.
    /// The application must own its scheduler role lease and rule out a live peer first.
    /// </summary>
    public int RecoverInterruptedLocalRuns()
    {
        lock (_gate) return _store?.MarkOrphanedRunsInterrupted() ?? 0;
    }

    /// <summary>
    /// Advances missed fixed slots without dispatching them. If the latest slot is still
    /// inside grace, keep that one available for the exact preview/claim path.
    /// </summary>
    public int AdvanceMissedFixedTimeSlots(Func<ScheduledTaskRecord, bool>? authorized = null)
    {
        lock (_gate)
        {
            if (_store is not { } store) return 0;
            var now = _clock.GetUtcNow();
            var earliest = now > DateTimeOffset.MinValue + FixedTimeGrace
                ? now.Subtract(FixedTimeGrace).AddTicks(-1) : DateTimeOffset.MinValue;
            var count = 0;
            foreach (var candidate in store.ReadDue(now, fixedOnly: true))
            {
                if (DueAt(candidate, now) is not { } expected || !MissedSlot(candidate, now, expected) ||
                    authorized?.Invoke(candidate.Record) == false) continue;
                try
                {
                    if (store.Mutate(candidate.Record.TaskId, current =>
                        {
                            if (current is null || current.DefinitionRevision != candidate.DefinitionRevision ||
                                DueAt(current, now) != expected || !MissedSlot(current, now, expected) ||
                                authorized?.Invoke(current.Record) == false) return (current, false);
                            var possible = NextOccurrence(current.Record, earliest);
                            var next = possible > expected ? possible : NextOccurrence(current.Record, now);
                            return (current with { NextAt = next, ProcessedDueAt = expected,
                                Record = current.Record with { LastRunStatus = "missed" } }, true);
                        })) count++;
                }
                catch (InvalidDataException)
                {
                    // A peer replaced this one candidate with unreadable data after the scan.
                    // Leave it untouched; the next read-only preview reports only a redacted count.
                }
            }
            return count;
        }
    }

    /// <summary>Records a local dispatch against the reviewed definition only.</summary>
    public bool TryStartLocalRun(ScheduledDefinitionEditBaseline baseline, string threadId, DateTimeOffset started,
        DateTimeOffset? manualRequestedAt = null)
    {
        if (_store is not { } store || baseline.StoreIdentity != store.Identity ||
            baseline.TimeZone.Id != _timeZone.Id || !baseline.TimeZone.HasSameRules(_timeZone) || string.IsNullOrWhiteSpace(threadId))
            return false;
        return Mutate<bool>(baseline.Definition.TaskId, state =>
        {
            if (state is null || state.DefinitionRevision != baseline.Revision ||
                !SameDefinition(state.Record, baseline.Definition) || state.Record.LastRunStatus == "running")
                return (state, false);

            // An early manual start leaves the planned one-time run intact even if it finishes late.
            // At or after the slot, the manual start itself satisfies that exact slot atomically.
            var updated = state with { Record = state.Record with
                { LastRunAt = started, LastThreadId = threadId, LastRunStatus = "running" } };
            if (manualRequestedAt is { } requestedAt && state.Record.TriggerKind == ScheduleTriggerKind.Once &&
                state.NextAt is { } due && due <= requestedAt)
                updated = updated with { NextAt = null, ProcessedDueAt = due };
            return (updated, true);
        });
    }

    /// <summary>Updates only the exact latest run marker; a deleted or later run is never resurrected.</summary>
    public bool FinishLocalRun(string taskId, string threadId, DateTimeOffset started, string status)
    {
        if (_store is null || status is not ("completed" or "failed" or "interrupted")) return false;
        return Mutate<bool>(taskId, state =>
        {
            if (state is null || state.Record.LastThreadId != threadId || state.Record.LastRunAt != started ||
                state.Record.LastRunStatus != "running") return (state, false);
            return (state with { Record = state.Record with { LastRunStatus = status } }, true);
        });
    }
}
