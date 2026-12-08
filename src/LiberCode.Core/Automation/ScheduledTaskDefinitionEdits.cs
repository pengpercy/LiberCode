namespace LiberCode.Core.Automation;

public enum ScheduledDefinitionEditStatus
{
    Updated, Unchanged, Invalid, Stale, NotLocal
}

/// <summary>A durable-definition baseline for an existing editable local task.</summary>
public sealed class ScheduledDefinitionEditBaseline
{
    internal ScheduledDefinitionEditBaseline(string storeIdentity, TimeZoneInfo timeZone,
        ScheduledTaskRecord definition, Guid revision)
    {
        StoreIdentity = storeIdentity;
        TimeZone = timeZone;
        Definition = definition;
        Revision = revision;
    }

    public ScheduledTaskRecord Definition { get; }
    public string DefinitionVersion => Revision.ToString("N");
    internal string StoreIdentity { get; }
    internal TimeZoneInfo TimeZone { get; }
    internal Guid Revision { get; }
}

public sealed partial class ScheduledTaskService
{
    /// <summary>Loads the exact saved definition for a local editor without claiming a slot.</summary>
    public ScheduledDefinitionEditBaseline? CaptureLocalDefinitionEdit(string taskId)
    {
        lock (_gate)
        {
            if (_store is not { } store || string.IsNullOrWhiteSpace(taskId) || store.Read(taskId) is not { } state)
                return null;
            return new(store.Identity, _timeZone, state.Record, state.DefinitionRevision);
        }
    }

    /// <summary>
    /// Verifies a reviewed definition without claiming, writing, or reserving it.
    /// Callers must still use an atomic edit or claim operation for subsequent writes.
    /// </summary>
    public bool IsCurrentLocalDefinition(ScheduledDefinitionEditBaseline baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        lock (_gate)
        {
            if (_store is not { } store || !MatchesLocalDefinitionStore(store, baseline)) return false;
            return store.Read(baseline.Definition.TaskId) is { } state &&
                state.DefinitionRevision == baseline.Revision && SameDefinition(state.Record, baseline.Definition);
        }
    }

    private bool MatchesLocalDefinitionStore(LocalStore store, ScheduledDefinitionEditBaseline baseline) =>
        string.Equals(store.Identity, baseline.StoreIdentity, StringComparison.Ordinal) &&
        baseline.TimeZone.Id == _timeZone.Id && baseline.TimeZone.HasSameRules(_timeZone);

    /// <summary>
    /// Explicitly saves an edit reviewed against a previously captured definition.
    /// A peer definition change, deletion/recreation, or a different store
    /// invalidates the baseline. Runtime claim/completion state is never
    /// copied back from the editor.
    /// </summary>
    public ScheduledDefinitionEditStatus TryApplyLocalDefinitionEdit(ScheduledDefinitionEditBaseline baseline,
        ScheduledTaskRecord edited)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(edited);
        if (_store is not { } store) return ScheduledDefinitionEditStatus.NotLocal;
        if (!MatchesLocalDefinitionStore(store, baseline))
            return ScheduledDefinitionEditStatus.Stale;
        if (edited.TaskId != baseline.Definition.TaskId || !HasValidLocalDefinition(edited))
            return ScheduledDefinitionEditStatus.Invalid;

        return Mutate(edited.TaskId, existing =>
        {
            if (existing is null || existing.DefinitionRevision != baseline.Revision ||
                !SameDefinition(existing.Record, baseline.Definition))
                return (existing, ScheduledDefinitionEditStatus.Stale);

            // Resuming a spent one-time schedule in the desktop editor is not
            // a fresh run; require the user to choose a future time explicitly.
            if (!existing.Record.Enabled && edited.Enabled && edited.TriggerKind == ScheduleTriggerKind.Once &&
                edited.RunAt is { } runAt && runAt <= _clock.GetUtcNow())
                return (existing, ScheduledDefinitionEditStatus.Invalid);

            var currentRuntime = edited with
            {
                LastRunAt = existing.Record.LastRunAt,
                LastThreadId = existing.Record.LastThreadId,
                LastRunStatus = existing.Record.LastRunStatus
            };
            if (currentRuntime == existing.Record)
                return (existing, ScheduledDefinitionEditStatus.Unchanged);

            try { return (UpdateState(currentRuntime, existing), ScheduledDefinitionEditStatus.Updated); }
            catch (ArgumentException)
            {
                // A reviewed one-off may expire before Save is clicked. Never
                // leave a partly updated definition or re-arm an older slot.
                return (existing, ScheduledDefinitionEditStatus.Invalid);
            }
        });
    }
}
