using System.Globalization;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    // Display-only receipt for an existing completed local ordinary record.
    // The exact durable factory/settings/header route is responsible for
    // checking the opt-in and owner; no authority survives a record rebind.
    private sealed record OwnedSettledCommand(TurnActivityViewModel Row, TurnActivityItem Item, int Revision);
    private sealed record OwnedSettledToolVisibility(string ThreadId, ChatTurnRecord Record,
        IReadOnlyList<TurnActivityViewModel> Activities, IReadOnlyList<OwnedSettledCommand> Commands);
    private OwnedSettledToolVisibility? _ownedSettledToolVisibility;
    private bool _hideAllSettledToolsApplied;
    private string? _hideAllSettledToolCitationId;
    private IReadOnlyList<object> _hideAllSettledToolRows = [];

    internal bool CanAdmitOwnedSettledToolVisibility(string parentId) =>
        CanAdmitOwnedSettledToolVisibility(parentId, allowEqualHydrated: false);

    internal bool CanObserveOwnedSettledToolVisibility(string parentId) =>
        CanAdmitOwnedSettledToolVisibility(parentId, allowEqualHydrated: true);

    private bool CanAdmitOwnedSettledToolVisibility(string parentId, bool allowEqualHydrated)
    {
        if (IsLive || IsReadOnlyConversation || Record.IsInherited || HasHistoricalAgents || !ShowWorkHeader ||
            string.IsNullOrWhiteSpace(parentId) ||
            Record.Execution is not { Started: true, Status: ThreadStatus.Completed, ApplicationRunId: { Length: > 0 },
                IsAgentWake: false, DeliveryRunId: null, SenderThreadId: null, SenderTitle: null, ComposerQueueId: null,
                ScheduledPrompt: null, ContinuationScope: null, SharedContinuation: false, ContextTransferAttached: false,
                FreshContext: false, Handoff: null, UsageLimit: null, UsageLimitAnchor: null, UsageLimitRecoveryOf: null,
                ProviderRetry: null, ResumeRefusal: null, ProviderRequestTooLarge: false, ProviderStreamEndedEarly: false,
                CodexUserStoppedNativeTurnId: null, ClaudeContextCompaction: null, ClaudeChecklistReplaces: null,
                ClaudeChecklistDetached: false, ClaudeUnreadGuideAtStop: null, GitCheckpoint: null, MuseCredentialProof: null } execution ||
            execution.DeliveredTaskIds is { Count: > 0 } || execution.CodexAsyncQuestions is { Count: > 0 } ||
            DisplaySteers.Count != 0 || Record.ReferencedFiles.Count != 0 || Record.Attachments is { Count: > 0 } ||
            Record.ReplyTo is not null || Record.Notices is { Count: > 0 } || string.IsNullOrWhiteSpace(Record.UserMessage) ||
            Record.WorkLog is not { IsContinuation: false, ProgressMessages: [{ AfterActivityCount: 0 } progress] } work ||
            !HasCoherentSettledToolText(progress.Markdown, work.FinalMarkdown, Record.AssistantMarkdown) ||
            Record.Activities.Count is < 1 or > 16 || VisibleActivities.Count != Record.Activities.Count)
            return false;

        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < Record.Activities.Count; index++)
        {
            var item = Record.Activities[index];
            var visible = VisibleActivities[index];
            // A fresh read of the same durable command can retain the old
            // value-equal VM item during Complete's normal reconciliation.
            // Only the separate durable proof route may admit that case.
            if (visible.File is not null || (!ReferenceEquals(visible.Item, item) &&
                    (!allowEqualHydrated || visible.Item != item)) ||
                string.IsNullOrWhiteSpace(item.Id) || !ids.Add(item.Id) ||
                item is not { Kind: ActivityKind.Command, GeneratedImage: null, GeneratedImageSourceKey: null,
                    Plan: null, SearchDisplay: null, ChangedFiles: null or { Count: 0 }, AddedLines: null, RemovedLines: null } ||
                item is not ({ Lifecycle: TurnActivityLifecycle.Completed, CommandExitCode: 0 } or
                    { Lifecycle: TurnActivityLifecycle.Failed, CommandExitCode: not null and not 0 }))
                return false;
        }
        var rows = _workRows.OfType<TurnProgressViewModel>().ToArray();
        return rows is [var row] && ReferenceEquals(row.Turn, this) && row.Message == progress;
    }

    // Bounded native thin-signoff slice. Compare the existing record
    // without allocating or normalizing source text. Current settlement
    // joins progress + two newlines + final; legacy records may save final
    // alone. All other transcript shapes stay visible.
    private static bool HasCoherentSettledToolText(string progress, string final, string transcript)
    {
        if (progress.Length is < 1 or > 2000 || final.Length is < 1 or > 260 ||
            string.IsNullOrWhiteSpace(progress) || string.IsNullOrWhiteSpace(final)) return false;
        if (string.Equals(final, transcript, StringComparison.Ordinal)) return true;
        return transcript.Length == progress.Length + 2 + final.Length &&
            transcript.AsSpan(0, progress.Length).SequenceEqual(progress) &&
            transcript.AsSpan(progress.Length, 2).SequenceEqual("\n\n") &&
            transcript.AsSpan(progress.Length + 2).SequenceEqual(final);
    }

    internal bool HasOwnedSettledToolVisibility(string? parentId)
    {
        if (_ownedSettledToolVisibility is not { } owner ||
            !string.Equals(owner.ThreadId, parentId, StringComparison.Ordinal) ||
            !ReferenceEquals(owner.Record, Record) || !ReferenceEquals(owner.Activities, VisibleActivities) ||
            owner.Commands.Count != VisibleActivities.Count ||
            !CanObserveOwnedSettledToolVisibility(owner.ThreadId)) return false;
        for (var index = 0; index < owner.Commands.Count; index++)
        {
            var captured = owner.Commands[index];
            var current = VisibleActivities[index];
            if (!ReferenceEquals(captured.Row, current) || !ReferenceEquals(captured.Item, current.Item) ||
                captured.Revision != current.Revision) return false;
        }
        return true;
    }

    private bool IsOwnedHideAllSettledProjection =>
        _hideAllSettledToolsApplied && _ownedSettledToolVisibility is { } owner &&
        HasOwnedSettledToolVisibility(owner.ThreadId);

    private IReadOnlyList<object> PresentedSettledToolRows => IsOwnedHideAllSettledProjection
        ? _hideAllSettledToolRows : _workRows;

    public int HiddenSettledToolFailureCount => IsOwnedHideAllSettledProjection
        ? VisibleActivities.Count(activity => activity.Item.Lifecycle == TurnActivityLifecycle.Failed &&
            activity.Item.Id != _hideAllSettledToolCitationId) : 0;

    public bool ShowHiddenSettledToolFailureSummary => HiddenSettledToolFailureCount != 0;
    public string HiddenSettledToolFailureSummary
    {
        get
        {
            var count = HiddenSettledToolFailureCount;
            if (count == 0) return "";
            var number = count.ToString(CultureInfo.CurrentCulture);
            return UiText.IsEnglish
                ? count == 1 ? "1 failed command hidden" : $"{number} failed commands hidden"
                : $"已隐藏 {number} 个失败命令";
        }
    }

    // Called only after a fresh durable local ownership and opt-in proof.
    // A previously expanded turn keeps its existing focused details until
    // an explicit owned work-header close, not a model notification.
    internal void AdoptOwnedSettledToolVisibility(string parentId) =>
        AdoptOwnedSettledToolVisibility(parentId, allowEqualHydrated: false);

    // Production callers must first observe the exact current durable
    // local owner, record and explicit opt-in; no previous receipt suffices.
    internal void AdoptDurablyObservedSettledToolVisibility(string parentId) =>
        AdoptOwnedSettledToolVisibility(parentId, allowEqualHydrated: true);

    private void AdoptOwnedSettledToolVisibility(string parentId, bool allowEqualHydrated)
    {
        if (!CanAdmitOwnedSettledToolVisibility(parentId, allowEqualHydrated) ||
            HasOwnedSettledToolVisibility(parentId)) return;
        // No retirement notification can re-enter the VM and replace the
        // freshly proven record or rows before the new receipt is captured.
        ClearOwnedSettledToolVisibility();
        _ownedSettledToolVisibility = new(parentId, Record, VisibleActivities,
            VisibleActivities.Select(activity => new OwnedSettledCommand(activity, activity.Item, activity.Revision)).ToArray());
        _hideAllSettledToolsApplied = !ShowWorkDetails;
        RefreshOwnedSettledToolProjection();
    }

    // A second fresh proof accompanies actual closed-header activation.
    // Already applied preference persists on reopen; never hide because an
    // automatic programmatic close happened while a setting was pending.
    internal void ApplyOwnedSettledToolVisibilityFromHeader(string parentId)
    {
        if (ShowWorkDetails || !HasOwnedSettledToolVisibility(parentId)) return;
        _hideAllSettledToolCitationId = null;
        _hideAllSettledToolsApplied = true;
        RefreshOwnedSettledToolProjection();
    }

    internal void RetireOwnedSettledToolVisibilityIfChanged(string? parentId, ChatTurnRecord record)
    {
        if (_ownedSettledToolVisibility is { } owner &&
            (!string.Equals(owner.ThreadId, parentId, StringComparison.Ordinal) ||
                !ReferenceEquals(owner.Record, record) || !ReferenceEquals(owner.Record, Record)))
            RetireOwnedSettledToolVisibility();
    }

    internal void RetireOwnedSettledToolVisibility()
    {
        if (ClearOwnedSettledToolVisibility()) NotifyOwnedSettledToolVisibility();
    }

    private bool ClearOwnedSettledToolVisibility()
    {
        if (_ownedSettledToolVisibility is null && !_hideAllSettledToolsApplied) return false;
        _ownedSettledToolVisibility = null;
        _hideAllSettledToolsApplied = false;
        _hideAllSettledToolCitationId = null;
        _hideAllSettledToolRows = [];
        return true;
    }

    // Turning OFF restores the exact existing group/rows immediately.
    // If an explicitly revealed successful citation is still open, carry
    // its reveal through the preexisting hide-successful policy.
    internal void DisableOwnedSettledToolVisibility()
    {
        var citation = IsOwnedHideAllSettledProjection ? _hideAllSettledToolCitationId : null;
        RetireOwnedSettledToolVisibility();
        if (citation is not null && _hideSuccessfulTools && _revealedActivityId != citation)
        {
            _revealedActivityId = citation;
            RebuildWorkRows(ProgressMessages);
        }
    }

    private void RefreshOwnedSettledToolProjection()
    {
        if (_ownedSettledToolVisibility is not { } owner) return;
        if (!HasOwnedSettledToolVisibility(owner.ThreadId))
        {
            RetireOwnedSettledToolVisibility();
            return;
        }

        if (_hideAllSettledToolsApplied)
        {
            // The admitted progress anchor is before all commands. The
            // original grouped work projection is never mutated; an explicit
            // citation can show just its exact original command VM directly.
            var progress = _workRows.OfType<TurnProgressViewModel>().Single();
            var target = _hideAllSettledToolCitationId is { } id
                ? VisibleActivities.SingleOrDefault(activity => activity.Item.Id == id && activity.CanQuoteThisStep)
                : null;
            _hideAllSettledToolRows = target is null ? [progress] : [progress, target];
        }
        else _hideAllSettledToolRows = [];
        NotifyOwnedSettledToolVisibility();
    }

    private bool TryRevealOwnedSettledTool(string activityId)
    {
        if (!IsOwnedHideAllSettledProjection ||
            VisibleActivities.Count(activity => activity.Item.Id == activityId && activity.CanQuoteThisStep) != 1)
            return false;
        _hideAllSettledToolCitationId = activityId;
        RefreshOwnedSettledToolProjection();
        return true;
    }

    private void ClearOwnedSettledToolCitation()
    {
        if (_hideAllSettledToolCitationId is null) return;
        _hideAllSettledToolCitationId = null;
        RefreshOwnedSettledToolProjection();
    }

    private void NotifyOwnedSettledToolVisibility()
    {
        OnPropertyChanged(nameof(PresentedWorkRows));
        OnPropertyChanged(nameof(HiddenSettledToolFailureCount));
        OnPropertyChanged(nameof(ShowHiddenSettledToolFailureSummary));
        OnPropertyChanged(nameof(HiddenSettledToolFailureSummary));
    }
}

public sealed partial class MainWindowViewModel
{
    private bool ObserveOwnedSettledToolVisibility(ThreadRecord owner, ChatTurnViewModel model)
    {
        if (!Settings.HideAllSettledTools || IsImportedPreview || IsScheduledWorker ||
            _engine is not LiberCode.Core.Persistence.SqliteOrchestrationEngine store ||
            !model.CanObserveOwnedSettledToolVisibility(owner.ThreadId))
            return false;
        var record = model.Record;
        var rows = model.VisibleActivities;
        try
        {
            return store.IsOwnedLocalSettledToolVisibility(owner, record) &&
                Settings.HideAllSettledTools && ReferenceEquals(ActiveThread, owner) &&
                ReferenceEquals(model.Record, record) && ReferenceEquals(model.VisibleActivities, rows);
        }
        catch (System.Data.Common.DbException) { return false; }
    }

    private void AdoptOwnedSettledToolVisibilityIfEligible(ChatTurnViewModel model)
    {
        if (!Settings.HideAllSettledTools || ActiveThread is not { } owner ||
            model.HasOwnedSettledToolVisibility(owner.ThreadId)) return;
        if (ObserveOwnedSettledToolVisibility(owner, model))
            model.AdoptDurablyObservedSettledToolVisibility(owner.ThreadId);
    }

    private void RetireOwnedSettledToolVisibilityForVisit()
    {
        // A cached exact record may be value- and reference-equal after
        // returning to a conversation. Its prior visit's persisted ON
        // proof is nevertheless stale; re-admit through the factory.
        foreach (var model in _turnModels.Values.ToArray())
            model.RetireOwnedSettledToolVisibility();
    }

    private void ApplyOwnedSettledToolVisibilityPreference()
    {
        if (!Settings.HideAllSettledTools)
        {
            foreach (var model in _turnModels.Values.ToArray())
                model.DisableOwnedSettledToolVisibility();
            return;
        }
        // The explicit setting applies to the currently admitted historical
        // models; other history adopts the same bounded proof when loaded.
        foreach (var model in ActiveTurns.TakeLast(64).ToArray())
            AdoptOwnedSettledToolVisibilityIfEligible(model);
    }

    internal void ApplyOwnedSettledToolVisibilityAfterHeader(ChatTurnViewModel model, string? parentId)
    {
        if (ActiveThread is not { } owner || owner.ThreadId != parentId ||
            !ActiveTurns.Any(candidate => ReferenceEquals(candidate, model)) ||
            !model.HasOwnedSettledToolVisibility(parentId)) return;
        if (ObserveOwnedSettledToolVisibility(owner, model))
            model.ApplyOwnedSettledToolVisibilityFromHeader(owner.ThreadId);
        else
            model.DisableOwnedSettledToolVisibility();
    }
}
