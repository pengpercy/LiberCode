using System.ComponentModel;
using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private (string ThreadId, Guid PromptId)? _guidingQueuePrompt;
    private (string ThreadId, Guid PromptId, long Visit, string Text)? _queueGuideRejection;
    public QueuedPrompt? EditingQueuedPrompt => IsEditingQueuedPrompt ? _queueEdit?.Prompt : null;

    private bool IsGuideReserved(QueuedPrompt prompt) =>
        _guidingQueuePrompt == (ActiveThread?.ThreadId, prompt.Id);

    private void OnQueueGuidePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ComposerText) or nameof(ReplyDraft)) NotifyQueueShortcut();
        if (e.PropertyName == nameof(IsEditingQueuedPrompt)) OnPropertyChanged(nameof(EditingQueuedPrompt));
        if (e.PropertyName is nameof(IsEditingQueuedPrompt) or nameof(QueuedPrompts)) NotifyQueueProjection();
        if (e.PropertyName is nameof(ActiveThread) or nameof(ComposerDraftVisit) or nameof(IsActiveThreadRunning)
            or nameof(IsActiveThreadSettling) or nameof(IsEditingQueuedPrompt) or nameof(QueuedPrompts))
            RunQueuedPromptCommand.NotifyCanExecuteChanged();
        if (e.PropertyName is nameof(CanSteer) or nameof(ActiveThread) or nameof(ComposerDraftVisit)
            or nameof(IsEditingQueuedPrompt) or nameof(QueuedPrompts) or nameof(IsAttachmentImporting)
            or nameof(IsComposerMenuOpen) or nameof(IsMultiModel) or nameof(HasPendingPreviewAction)
            or nameof(HasAgentLineage) or nameof(SessionProviders) or nameof(AvailableProjects))
            SendQueuedPromptNowCommand.NotifyCanExecuteChanged();
    }

    // Only the in-memory owner of this run may present its receipt. A
    // database lookup on its own is not proof that this window owns it.
    private bool TryGetQueueGuideStartup(string threadId, out ProviderStartupReceipt? accepted)
    {
        accepted = null;
        if (!_directStartupOwners.TryGetValue(threadId, out var direct)) return true;
        if (_nativeFollowUps.GetValueOrDefault(threadId) is not { } owner || !ReferenceEquals(direct.Run, owner.Run) ||
            !OwnsProviderRun(threadId, direct.Run) || direct.Run.IsCancellationRequested ||
            direct.Startup.AcceptedForGuide is not { } receipt || receipt.ThreadId != threadId ||
            receipt.RunId != owner.TurnId.ToString("N") ||
            _activeProviderExecutions.GetValueOrDefault(threadId) is not { Selection.Driver: ProviderDriverKind.Codex } execution ||
            execution.NativeSessionScope != receipt.Route)
            return false;
        accepted = receipt;
        return true;
    }

    // This is a guide to the current local turn, not Stop + Start. The normal
    // idle queue still owns manual recovery, attachments and next-turn sends.
    public bool CanSendQueuedPromptNow(QueuedPrompt? prompt)
    {
        if (prompt is null || _guidingQueuePrompt is not null || ActiveThread is not { } thread ||
            !CanSteer || IsStaticPreview || IsScheduledWorker || IsOrchestrationClosing || !CanWriteMainConversation ||
            IsSavingCurrentComposerQueue || ComposerImportInProgress() || IsComposerMenuOpen || IsMultiModel ||
            _archivedThreads.Contains(thread.ThreadId) || _pendingActions.ContainsKey(thread.ThreadId) ||
            _queueEdit?.Prompt.Id == prompt.Id || prompt.RequiresManualStart || prompt.NeedsReview || prompt.NeedsContentReview ||
            prompt.SavedQueueReplyKey is not null || prompt.Id == Guid.Empty ||
            prompt.Submission is not { ThreadDelivery: null, FreshContextRequested: false, ReplyTo: null,
                Attachments.Count: 0, IsAgentWake: false, ScheduledPrompt: null, ReviewSnapshot: null } ||
            prompt.Submission.ProviderId != prompt.Selection.InstanceId ||
            PersistentEngine is not null && prompt.Submission.ComposerQueueId != prompt.Id ||
            prompt.Text.Length > 32_000 || string.IsNullOrWhiteSpace(prompt.Text) ||
            StoredComposerPrompt.RequiresCommandReview(prompt.Text.TrimStart()) ||
            prompt.Selection.Driver is not (ProviderDriverKind.Codex or ProviderDriverKind.Claude or ProviderDriverKind.Antigravity))
            return false;

        var id = thread.ThreadId;
        if (!_queues.TryGetValue(id, out var queue) ||
            _activeProviderExecutions.GetValueOrDefault(id) is not { IsLocal: true, IsDirectComposerTurn: true } active ||
            active.Selection != prompt.Selection || active.RuntimeMode != prompt.Submission.RuntimeCeiling ||
            active.InteractionMode != prompt.Submission.InteractionCeiling ||
            _nativeFollowUps.GetValueOrDefault(id) is not { Registration: { PiCompactScope: null } registration } owner ||
            owner.UncertainText == prompt.Text || !TryGetQueueGuideStartup(id, out _) ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project || project.Id != thread.ProjectId ||
            project.Configuration.IsProviderDisabled(prompt.Selection.InstanceId) ||
            _delegations.ListByParent(id).Any(task => task.IsActive))
            return false;

        // An explicit compact-only turn has no safe force-skip operation. An
        // automatic maintenance notice does not change an ordinary turn's lease.
        if (ComposerSlashCommands.TryParseLeading(owner.Model.Record.UserMessage.TrimStart(), out var command) &&
            command.Name.Equals("compact", StringComparison.OrdinalIgnoreCase)) return false;
        if (registration.ClaudeNeedsOwnTurn?.Invoke(prompt.Text) == true) return false;
        foreach (var row in queue)
        {
            if (ReferenceEquals(row, prompt)) return true;
            if (row.Submission.ThreadDelivery is not null || row.RequiresManualStart || row.NeedsReview || row.NeedsContentReview)
                return false;
        }
        return false;
    }

    [RelayCommand(CanExecute = nameof(CanSendQueuedPromptNow))]
    private Task SendQueuedPromptNowAsync(QueuedPrompt? prompt) =>
        prompt is not null && CanSendQueuedPromptNow(prompt)
            ? GuideQueuedPromptAsync(ActiveThread!.ThreadId, prompt, requireHead: false)
            : Task.CompletedTask;

    // A queued chord owns the head even when it cannot steer. Never let it
    // fall through to the separate main draft or a different pending row.
    internal bool TryGuideQueuedHeadShortcut(bool repeat)
    {
        if (ActiveThread is not { } thread || QueuedPrompts.FirstOrDefault() is not { } prompt) return false;
        if (!repeat && CanSendQueuedPromptNow(prompt))
            _ = GuideQueuedPromptAsync(thread.ThreadId, prompt, requireHead: true);
        return true;
    }

    private async Task GuideQueuedPromptAsync(string threadId, QueuedPrompt prompt, bool requireHead)
    {
        if (!_queues.TryGetValue(threadId, out var queue) || ActiveThread is not { } thread) return;
        var store = PersistentEngine;
        var expected = store is null ? null : ToStoredPrompt(threadId, prompt);
        var previous = queue.TakeWhile(row => !ReferenceEquals(row, prompt)).Select(row => row.Id).ToArray();
        if (requireHead && previous.Length != 0) return;
        var visit = _composerDraftVisit;
        var identity = (threadId, prompt.Id);
        _guidingQueuePrompt = identity;
        try
        {
            await DispatchNativeFollowUpAsync(prompt.Submission, prompt.Selection, () => false, Reserve, Complete, OwnsRow);
        }
        finally
        {
            if (_guidingQueuePrompt == identity) _guidingQueuePrompt = null;
            SendQueuedPromptNowCommand.NotifyCanExecuteChanged();
        }

        bool OwnsRow() => _guidingQueuePrompt == identity && ActiveThread?.ThreadId == threadId &&
            visit == _composerDraftVisit && _queues.GetValueOrDefault(threadId) == queue &&
            (requireHead ? ReferenceEquals(queue.FirstOrDefault(), prompt) : queue.Any(row => ReferenceEquals(row, prompt))) &&
            _queueEdit?.Prompt.Id != prompt.Id;

        bool Reserve()
        {
            if (!OwnsRow()) return false;
            try
            {
                // Re-read the persisted project policy once per explicit send, not per UI refresh.
                if (IsProjectProviderDisabled(thread.ProjectId, prompt.Selection.InstanceId)) return false;
                if (store is null || expected is null) return true;
                if (!TryGetQueueGuideStartup(threadId, out var accepted)) return false;
                return (requireHead && accepted is null ? store.ClaimComposerPromptForGuide(expected)
                    : store.ClaimSelectedComposerPromptForGuide(expected, previous, accepted)) == ComposerQueueClaim.Claimed;
            }
            catch (DbException) { return false; }
        }

        void Complete(NativeSteerOutcome outcome, string turn)
        {
            var accepted = outcome is NativeSteerOutcome.Acknowledged or NativeSteerOutcome.AcceptedInSession;
            var settled = outcome != NativeSteerOutcome.OutcomeUnknown;
            if (settled && store is not null && expected is not null)
            {
                try { settled = store.FinishComposerPromptGuide(expected, accepted ? turn : null); }
                catch (DbException) { settled = false; }
            }
            if (settled && OwnsRow())
            {
                if (outcome == NativeSteerOutcome.Rejected)
                {
                    var text = UiText.T("智能体拒绝了本次引导，草稿已保留。");
                    _queueGuideRejection = (threadId, prompt.Id, visit, text);
                    AttachmentFeedback = text;
                }
                else if (accepted && _queueGuideRejection is { } notice &&
                    notice.ThreadId == threadId && notice.PromptId == prompt.Id && notice.Visit == visit)
                {
                    _queueGuideRejection = null;
                    if (AttachmentFeedback == notice.Text) AttachmentFeedback = "";
                }
            }
            if (queue.IndexOf(prompt) is var index && index >= 0 && ReferenceEquals(queue[index], prompt))
            {
                if (settled && accepted) queue.RemoveAt(index);
                else if (!settled) queue[index] = prompt with { RequiresManualStart = true, NeedsReview = true };
            }
            if (ActiveThread?.ThreadId == threadId) NotifyQueue();
        }
    }
}
