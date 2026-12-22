using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed class NativeFollowUpOwner(CancellationTokenSource run, Guid turnId, ChatTurnViewModel model)
    {
        private ProviderNativeSteerRegistration? _registration;
        internal CancellationTokenSource Run { get; } = run;
        internal Guid TurnId { get; } = turnId;
        internal ChatTurnViewModel Model { get; } = model;
        internal ProviderNativeSteerRegistration? Registration => Volatile.Read(ref _registration);
        internal int AcceptedCount { get; set; }
        internal TaskCompletionSource? PendingReceipt { get; set; }
        internal string? UncertainText { get; set; }
        internal string? UnreadClaudeGuideAtStop { get; set; }
        internal bool AwaitingReceipt { get; set; }
        internal TurnSteerMessage? ReplyBoundary { get; set; }

        internal void Register(ProviderNativeSteerRegistration? registration)
        {
            if (registration is not null && registration.Identity.RunId != TurnId) return;
            Interlocked.Exchange(ref _registration, registration)?.Lease.Retire();
        }
    }

    private readonly Dictionary<string, NativeFollowUpOwner> _nativeFollowUps = new(StringComparer.Ordinal);

    internal const string ConfirmedQueueOnlyAction = "queue-unsupported";

    public bool IsQueueOnlyFollowUp => ConfirmedQueueOnlyOwner() is not null;
    public bool ShowsOrdinaryFollowUp => IsActiveThreadRunning && !IsQueueOnlyFollowUp;

    private void NotifyQueueOnlyFollowUp()
    {
        OnPropertyChanged(nameof(IsQueueOnlyFollowUp));
        OnPropertyChanged(nameof(ShowsOrdinaryFollowUp));
    }

    // Absence of a steer lease is not evidence. Either a known non-steering
    // OpenCode already replied, or a correlated explicit compact is running.
    private (string ThreadId, CancellationTokenSource Run, ProviderExecutionScope Execution, NativeFollowUpOwner? Compact)?
        ConfirmedQueueOnlyOwner()
    {
        if (IsStaticPreview || IsImportedPreview || IsOrchestrationClosing || !CanSendActiveFollowUp ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            ActiveThread is not { Status: ThreadStatus.Running, LocalSideChatParentId: null } thread ||
            thread.ProjectId != project.Id || _archivedThreads.Contains(thread.ThreadId) ||
            _liveRuns.GetValueOrDefault(thread.ThreadId) is not { IsCancellationRequested: false } run ||
            _activeProviderExecutions.GetValueOrDefault(thread.ThreadId) is not
                { IsLocal: true, IsDirectComposerTurn: true } execution ||
            Attachments.Count != 0 || ReplyDraft is not null || HasFreshComposerContext ||
            ComposerText.TrimStart().StartsWith('/') || ComposerTriggerDetection.TryParseSideChat(ComposerText, out _))
            return null;
        var owner = _nativeFollowUps.GetValueOrDefault(thread.ThreadId);
        if (execution.Selection.Driver == ProviderDriverKind.OpenCode && execution.OpenCodeReplyObserved && owner is null)
            return (thread.ThreadId, run, execution, null);
        if (execution.Selection.Driver == ProviderDriverKind.Codex && !IsMultiModel && CurrentSelection() == execution.Selection &&
            OwnsProviderRun(thread.ThreadId, run) && owner is { Registration: null, Model.HasRunningExplicitCodexCompaction: true } &&
            ReferenceEquals(owner.Run, run) && !_pendingActions.ContainsKey(thread.ThreadId) &&
            !_delegations.ListByParent(thread.ThreadId).Any(task => task.IsActive))
            return (thread.ThreadId, run, execution, owner);
        return null;
    }

    private bool IsConfirmedNativeSteerAvailable(string threadId) =>
        CanSendActiveFollowUp && _nativeFollowUps.GetValueOrDefault(threadId) is
            { AwaitingReceipt: false, AcceptedCount: < 8, Registration.Lease.IsAvailable: true } owner &&
        OwnsProviderRun(threadId, owner.Run) && !owner.Run.IsCancellationRequested &&
        (owner.Registration?.PiCompactScope is null || ProviderSetup.TryParsePiCompact(ComposerText, out _));

    private void NotifyNativeSteerAvailability(string threadId)
    {
        void Refresh()
        {
            if (ActiveThread?.ThreadId == threadId) OnPropertyChanged(nameof(CanSteer));
        }
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Refresh();
        else Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
    }

    private Task<bool> TryDispatchSteerAsync(ComposerSubmission submission, ModelSelection selection,
        Func<bool> ownsDraft) => DispatchNativeFollowUpAsync(submission, selection, ownsDraft);

    private async Task<bool> DispatchNativeFollowUpAsync(ComposerSubmission submission, ModelSelection selection,
        Func<bool> ownsDraft, Func<bool>? reserveQueueHead = null, Action<NativeSteerOutcome, string>? completeQueueHead = null,
        Func<bool>? queueStillOwned = null)
    {
        if (ActiveThread is not { } thread)
            return false;
        if (IsStaticPreview)
        {
            _ = AddStaticPreviewRepliesAsync(thread, submission, [selection], steering: true);
            if (ownsDraft())
            {
                ComposerDispatchAccepted?.Invoke();
                ClearComposer();
            }
            return true;
        }
        var threadId = thread.ThreadId;
        if (!_liveRuns.TryGetValue(threadId, out var run) ||
            !_nativeFollowUps.TryGetValue(threadId, out var owner) || !ReferenceEquals(owner.Run, run)) return false;
        if (owner.AwaitingReceipt || owner.UncertainText is not null && owner.UncertainText == submission.Text)
        {
            if (ownsDraft()) AttachmentFeedback = UiText.T(owner.AwaitingReceipt ? "正在确认原生引导…" : "上次引导结果未知，未重复发送。");
            return true;
        }
        if (owner.Registration is not { } registration || owner.AcceptedCount >= 8 || submission.Text.Length > 32_000)
            return false;
        // This identifier belongs to the user's explicit submission, not
        // the native setting request, original turn, or an SDK retry.
        var clientMessageId = selection.Driver == ProviderDriverKind.Codex && selection.ServiceTier == "fast"
            ? "message-" + Guid.NewGuid().ToString("N") : null;
        if (CurrentAdmission() is null || submission.Attachments.Count != 0 || submission.ReplyTo is not null ||
            string.IsNullOrWhiteSpace(submission.Text)) return false;
        var claudeClassifier = selection.Driver == ProviderDriverKind.Claude ? registration.ClaudeNeedsOwnTurn : null;
        if (claudeClassifier?.Invoke(submission.Text) == true)
        {
            if (ownsDraft()) AttachmentFeedback = UiText.T("此 Claude 技能需要单独一轮，草稿已保留。可选择排队。");
            return true;
        }
        var plain = registration.PiCompactScope is not null
            ? selection.Driver == ProviderDriverKind.Pi && ProviderSetup.TryParsePiCompact(submission.Text, out _)
            : !submission.Text.AsSpan().TrimStart().StartsWith("/") &&
                (claudeClassifier is not null || !submission.Text.Any(IsCurrencyPrefix));
        if (!plain || reserveQueueHead?.Invoke() == false) return false;

        owner.AwaitingReceipt = true;
        owner.Model.ShowPendingNativeFollowUp(submission.Text);
        if (ownsDraft()) AttachmentFeedback = UiText.T("正在确认原生引导…");
        NotifyNativeSteerAvailability(threadId);
        var receipt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.PendingReceipt = receipt;
        try
        {
            var outcome = await registration.Lease.TrySendAsync(submission.Text, plain, CurrentAdmission, run.Token);
            completeQueueHead?.Invoke(outcome, owner.Model.Record.TurnId);

            if (outcome == NativeSteerOutcome.Unavailable && ownsDraft() && OwnsProviderRun(threadId, run) &&
                !run.IsCancellationRequested && !IsActiveThreadSettling)
                return false;

            if (outcome is NativeSteerOutcome.Acknowledged or NativeSteerOutcome.AcceptedInSession)
            {
                owner.AcceptedCount++;
                if (OwnsProviderRun(threadId, run) && ReferenceEquals(_nativeFollowUps.GetValueOrDefault(threadId), owner))
                    owner.Model.RecordNativeFollowUp(submission.Text, sessionOnly: outcome == NativeSteerOutcome.AcceptedInSession,
                        observedBoundary: owner.ReplyBoundary);
                if (ownsDraft())
                {
                    ComposerDispatchAccepted?.Invoke();
                    ClearComposer();
                }
                return true;
            }

            if (outcome == NativeSteerOutcome.OutcomeUnknown) owner.UncertainText = submission.Text;
            if (owner.UnreadClaudeGuideAtStop == submission.Text) return true;
            if (ownsDraft())
                AttachmentFeedback = UiText.T(outcome switch
                {
                    NativeSteerOutcome.Rejected => "智能体拒绝了本次引导，草稿已保留。",
                    NativeSteerOutcome.OutcomeUnknown => "上次引导结果未知，未重复发送。",
                    _ => "本轮状态已变化，草稿已保留。"
                });
            return true;
        }
        finally
        {
            owner.AwaitingReceipt = false;
            owner.ReplyBoundary = null;
            owner.Model.ClearPendingNativeFollowUp();
            NotifyNativeSteerAvailability(threadId);
            owner.PendingReceipt = null;
            receipt.TrySetResult();
        }

        NativeSteerAdmission? CurrentAdmission()
        {
            if (queueStillOwned?.Invoke() == false || !OwnsProviderRun(threadId, run) || run.IsCancellationRequested ||
                ReferenceEquals(_nativeFollowUps.GetValueOrDefault(threadId), owner) == false ||
                !ReferenceEquals(owner.Registration, registration) ||
                _activeProviderExecutions.GetValueOrDefault(threadId) is not { IsLocal: true, IsDirectComposerTurn: true } active ||
                active.RuntimeMode != submission.RuntimeCeiling ||
                active.InteractionMode != submission.InteractionCeiling || IsMultiModel ||
                (_pendingActions.ContainsKey(threadId) || _providerQuestions.ContainsKey(threadId)) || _settlementLabels.ContainsKey(threadId) ||
                _delegations.ListByParent(threadId).Any(task => task.IsActive) ||
                registration.PiCompactScope is { } piScope && !IsCurrentPiCompactScope(thread, selection, piScope))
                return null;
            var proposed = new ComposerRunningTurn(selection, active.RuntimeMode, active.InteractionMode);
            if (active.Selection != selection)
            {
                if (!registration.Lease.AcceptsRunningSelection(proposed)) return null;
                if (active.Selection.Driver == ProviderDriverKind.Claude)
                {
                    if (ActiveThread?.ThreadId != threadId || IsOverlayOpen || CurrentSelection() != selection ||
                        active.NativeSessionScope is not { Length: > 0 } claudeScope ||
                        !IsCurrentClaudeResumeScope(thread, selection, claudeScope))
                        return null;
                }
                else if (active.Selection != (selection with { ServiceTier = active.Selection.ServiceTier }))
                    return null;
            }
            return new(registration.Identity, proposed,
                IsLocal: true, HasPendingApproval: false, IsMultiModel: false, HasActiveChildren: false)
            {
                ClientUserMessageId = clientMessageId
            };
        }
    }

    private bool IsCurrentPiCompactScope(ThreadRecord thread, ModelSelection selection, string expected)
    {
        try
        {
            var target = CaptureThreadWorkspaceTarget(thread);
            if (target.Host is not null || target.Path is not { } directory) return false;
            var route = RequireExecutionRoute(thread, selection);
            var provider = ProjectProvider(route.Provider, route.Project, directory);
            var secret = _providerSecrets.Read(provider.InstanceId);
            if (provider.Configuration is { } config && ProviderSetup.Validate(provider.Driver, config, secret) is not null)
                return false;
            return _providerSetup.CreateLaunch(provider, secret) is { Remote: null } local &&
                ProviderSessionScope(provider, local, directory, secret) == expected;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
