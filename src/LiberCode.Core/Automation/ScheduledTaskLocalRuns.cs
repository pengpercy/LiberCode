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

    /// <summary>Records a local dispatch against the reviewed definition only.</summary>
    public bool TryStartLocalRun(ScheduledDefinitionEditBaseline baseline, string threadId, DateTimeOffset started)
    {
        if (_store is not { } store || baseline.StoreIdentity != store.Identity ||
            baseline.TimeZone.Id != _timeZone.Id || !baseline.TimeZone.HasSameRules(_timeZone) || string.IsNullOrWhiteSpace(threadId))
            return false;
        return Mutate<bool>(baseline.Definition.TaskId, state =>
        {
            if (state is null || state.DefinitionRevision != baseline.Revision ||
                !SameDefinition(state.Record, baseline.Definition)) return (state, false);
            return (state with { Record = state.Record with { LastRunAt = started, LastThreadId = threadId, LastRunStatus = "running" } }, true);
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
