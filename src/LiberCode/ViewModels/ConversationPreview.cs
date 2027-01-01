using LiberCode.Core.Projects;
using LiberCode.Core.Git;
using LiberCode.Core.Lifecycle;
using LiberCode.Helpers;
using LiberCode.Providers;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Mcp;
using LiberCode.Core.Persistence;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool OwnsLocalQueuedTimeline =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project &&
        ActiveThread is { LocalSideChatParentId: null, ImportedConversation: null } thread &&
        thread.ProjectId == project.Id;

    private bool IsProjectProviderDisabled(string projectId, string instanceId)
    {
        var configured = PersistentEngine?.ReadSetting(ProjectConfiguration.SettingKey(projectId));
        var policy = configured is null ? Projects.FirstOrDefault(p => p.Id == projectId)?.Configuration :
            ProjectConfiguration.Read(configured);
        return policy?.IsProviderDisabled(instanceId) == true;
    }

    private static string ProjectProviderDisabledFeedback(string instanceId) =>
        TimelineWorkText.Format("项目已停用提供方实例 {0}。未发送消息。", instanceId);

    private (ProviderInstanceInfo Provider, ProjectOption? Project, ExecutionEnvironmentRoute Route) RequireExecutionRoute(
        ThreadRecord thread, ModelSelection selection, ExecutionEnvironmentRoute? prepared = null)
    {
        var project = Projects.FirstOrDefault(item => item.Id == thread.ProjectId);
        var projectHost = project is not null ? project.Configuration.RemoteHost :
            ProjectConfiguration.Read(PersistentEngine?.ReadSetting(ProjectConfiguration.SettingKey(thread.ProjectId))).RemoteHost;
        var route = ExecutionEnvironmentRoute.Resolve(selection, projectHost, Providers, Settings.ProviderDevices);
        if (route.Provider is { } provider)
        {
            if (IsProjectProviderDisabled(thread.ProjectId, provider.InstanceId))
                throw new InvalidOperationException(ProjectProviderDisabledFeedback(provider.InstanceId));
            if (prepared is { } before && !before.IsSameRegistration(route))
                throw new InvalidOperationException(UiText.T("所选执行设备已更改。请确认提供方后重试。"));
            return (provider, project, route);
        }
        throw new InvalidOperationException(UiText.T(route.Error switch
        {
            ExecutionEnvironmentError.EnvironmentMissing => "所选 SSH 设备已不可用。请重新添加该设备或明确选择其他提供方。",
            ExecutionEnvironmentError.HostMismatch => "请选择项目所在 SSH 设备上的提供方。",
            _ => "请先在设置中添加此提供方。"
        }));
    }

    private readonly Dictionary<string, CancellationTokenSource> _liveRuns = [];
    private bool OwnsProviderRun(string threadId, CancellationTokenSource run) =>
        ReferenceEquals(_liveRuns.GetValueOrDefault(threadId), run);
    private readonly Dictionary<string, string> _settlementLabels = [];
    private readonly Dictionary<string, Task<ChatTurnRecord>> _turnWrites = [];

    public bool IsActiveThreadSettling => ActiveThread is { } thread && _settlementLabels.ContainsKey(thread.ThreadId);
    public string ActiveTurnStopLabel => ActiveThread is { } thread && _settlementLabels.TryGetValue(thread.ThreadId, out var label)
        ? UiText.T(label) : UiText.T(IsActiveThreadStopping ? "正在停止…" : "停止生成");

    private void SetSettlementLabel(string threadId, string? label)
    {
        if (label is null) _settlementLabels.Remove(threadId);
        else _settlementLabels[threadId] = label;
        if (ActiveThread?.ThreadId != threadId) return;
        OnPropertyChanged(nameof(IsActiveThreadSettling));
        OnPropertyChanged(nameof(ActiveTurnStopLabel));
        OnPropertyChanged(nameof(CanSteer));
        NotifyComposerStopPresentation(threadId);
    }

    private void WaitForStartedTurnWrites()
    {
        // Only wait for writes already handed to a worker, never provider work
        // or a continuation that needs the UI thread.
        foreach (var task in _turnWrites.Values)
            try { task.GetAwaiter().GetResult(); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Turn persistence failed on exit: {0}", ex.GetType().Name); }
    }
    private readonly ProviderRouter _providerRouter = new();
    private readonly Dictionary<string, CancellationTokenSource> _simulatedRuns = [];
    private readonly Dictionary<string, PendingPreviewAction> _pendingActions = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingPreviewAction))]
    private PendingPreviewAction? _pendingAction;

    public bool HasPendingPreviewAction => PendingAction is not null;

    private void RefreshPendingAction()
    {
        PendingAction = ActiveThread is { } thread ? _pendingActions.GetValueOrDefault(thread.ThreadId) : null;
        RefreshProviderQuestion();
        RefreshAgentRuns();
    }


    // Provider wire IDs can repeat in another session. Resolve only the
    // immutable local approval instance currently projected for this thread.
    private bool TryResolveProviderPendingAction(string threadId, ProviderApproval approval) =>
        _pendingActions.GetValueOrDefault(threadId)?.Approval?.Id == approval.Id &&
        _pendingActions.Remove(threadId);

    private async Task PlayPreviewTurnAsync(ThreadRecord thread, ComposerSubmission submission, ModelSelection selection)
    {
        var tokenSource = new CancellationTokenSource();
        _simulatedRuns.Add(thread.ThreadId, tokenSource);
        NotifyComposerStopPresentation(thread.ThreadId);
        SetLiveThreadStatus(thread.ThreadId, ThreadStatus.Running);
        IReadOnlyList<MessageAttachment> attachments;
        try { attachments = await PersistComposerAttachmentsAsync(submission, tokenSource.Token); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            _simulatedRuns.Remove(thread.ThreadId);
            var resumeAfterAttachmentFailure = ConsumeQueueResumeAfterStop(thread.ThreadId, tokenSource);
            CompleteComposerStop(thread.ThreadId, tokenSource);
            SetLiveThreadStatus(thread.ThreadId, tokenSource.IsCancellationRequested ? ThreadStatus.Interrupted : ThreadStatus.Failed);
            tokenSource.Dispose();
            if (ActiveThread?.ThreadId == thread.ThreadId && ex is not OperationCanceledException)
                AttachmentFeedback = ex is ComposerAttachmentPreparationException attachmentError
                    ? AttachmentSnapshotFeedback(attachmentError.Status, forSend: true)! : UiText.T("无法读取附件或图片。");
            if (resumeAfterAttachmentFailure) TryRunNextQueuedPrompt(thread.ThreadId);
            return;
        }
        var turn = new ChatTurnRecord($"preview:{Guid.NewGuid():N}", submission.Text, "", selection.Driver.ToString(),
            $"{selection.ModelId} · {selection.Effort}", "工作了 4 秒", DateTime.Now.ToString("HH:mm"),
            DemoConversation.Activities, DemoConversation.Files, attachments, ReplyTo: submission.ReplyTo);

        // The eventual adapter will feed these same transitions from provider events.
        // The sample stages are isolated by thread ID so switching conversations during a run is safe.
        ReplaceSidebarThread(thread with { Status = ThreadStatus.Running, Turns = [.. thread.Turns, turn] });
        var model = new ChatTurnViewModel(turn, ComposerAttachmentRoot) { IsLive = true, HideSuccessfulTools = Settings.HideSuccessfulTools };
        _turnModels[turn.TurnId] = model;
        if (ActiveThread?.ThreadId == thread.ThreadId)
            AppendActiveTimelineModel(model);
        model.ShowLiveStage(1);
        var wasStopped = false;
        var resumeAfterStop = false;
        try
        {
            await Task.Delay(900, tokenSource.Token);
            model.ShowLiveStage(3);
            await Task.Delay(900, tokenSource.Token);
            var pause = thread.RuntimeMode == RuntimeMode.ApprovalRequired || thread.InteractionMode == InteractionMode.Plan;
            if (pause && Threads.FirstOrDefault(item => item.ThreadId == thread.ThreadId) is { } waiting)
            {
                var action = new PendingPreviewAction(thread.RuntimeMode == RuntimeMode.ApprovalRequired);
                _pendingActions.Add(thread.ThreadId, action);
                ReplaceSidebarThread(waiting with { Status = ThreadStatus.Waiting });
                RefreshPendingAction();
                wasStopped = !await action.WaitAsync(tokenSource.Token);
                _pendingActions.Remove(thread.ThreadId);
                RefreshPendingAction();
                if (!wasStopped && Threads.FirstOrDefault(item => item.ThreadId == thread.ThreadId) is { } resuming)
                    ReplaceSidebarThread(resuming with { Status = ThreadStatus.Running });
            }
            if (!wasStopped)
            {
                model.ShowLiveStage(5);
                await Task.Delay(850, tokenSource.Token);
                model.ShowLiveStage(turn.Activities.Count);
                model.StreamingText = UiText.T("正在整理验证结果…");
                await Task.Delay(850, tokenSource.Token);
            }
        }
        catch (OperationCanceledException) when (tokenSource.IsCancellationRequested)
        {
            wasStopped = true;
        }
        finally
        {
            _simulatedRuns.Remove(thread.ThreadId);
            resumeAfterStop = ConsumeQueueResumeAfterStop(thread.ThreadId, tokenSource);
            CompleteComposerStop(thread.ThreadId, tokenSource);
            _pendingActions.Remove(thread.ThreadId);
            RefreshPendingAction();
            tokenSource.Dispose();
        }

        var current = Threads.FirstOrDefault(item => item.ThreadId == thread.ThreadId);
        if (current is null)
            return;

        var completed = turn with
        {
            AssistantMarkdown = wasStopped ? "本轮已停止。" : DemoConversation.Markdown,
            Activities = wasStopped ? turn.Activities.Take(model.VisibleActivities.Count).ToArray() : turn.Activities,
            Execution = new TurnExecutionInfo(selection, null, null, Status: wasStopped ? ThreadStatus.Interrupted : ThreadStatus.Completed)
        };
        model.Complete(completed);
        ReplaceSidebarThread(current with
        {
            Status = wasStopped ? ThreadStatus.Interrupted : ThreadStatus.Completed,
            LastActivityAt = DateTimeOffset.UtcNow,
            Turns = current.Turns.Select(candidate => candidate.TurnId == turn.TurnId ? completed : candidate).ToArray()
        });

        if (!wasStopped || resumeAfterStop)
            TryRunNextQueuedPrompt(thread.ThreadId);
    }

    private async Task<ThreadStatus> RunProviderTurnsAsync(ThreadRecord thread, ComposerSubmission submission,
        IReadOnlyList<ModelSelection> selections, DelegatedTaskRecord[]? wakeTasks = null, CancellationToken externalCancellation = default)
    {
        var id = thread.ThreadId;
        if (submission.ThreadDelivery is { } delivery)
            thread = BoundDeliveryPermissions(thread, delivery);
        thread = BoundSubmittedPermissions(thread, submission.RuntimeCeiling, submission.InteractionCeiling);
        using var run = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token, externalCancellation);
        _liveRuns.Add(id, run);
        NotifyComposerStopPresentation(id);
        var status = ThreadStatus.Completed;
        var hasSettledTurn = false;
        var finishedAsOwner = false;
        var resumeAfterStop = false;
        var nativeResumeRefused = false;
        var pending = wakeTasks ?? (submission.FreshContextRequested || submission.ThreadDelivery?.FreshContext == true ||
            submission.SuppressAutomaticContinuation ? [] : PendingAgentResults(id));
        try
        {
            foreach (var selection in selections)
            {
                if (run.IsCancellationRequested)
                {
                    // No later selection was started; keep the outcome of the one
                    // that already finished saving, and stop the rest of the batch.
                    if (!hasSettledTurn) status = ThreadStatus.Interrupted;
                    break;
                }
                var result = await RunProviderTurnAsync(thread, submission, selection, run, pending,
                    onResumeRefused: () => nativeResumeRefused = true);
                if (!OwnsProviderRun(id, run)) break;
                hasSettledTurn = true;
                if (result == ThreadStatus.Completed)
                {
                    if ((submission.Text.Trim().Equals("/reload-skills", StringComparison.OrdinalIgnoreCase) ||
                         submission.Text.Trim().Equals("/reload-plugins", StringComparison.OrdinalIgnoreCase)) &&
                        _composerInventory?.Provider.InstanceId == selection.InstanceId)
                    {
                        _composerInventory = null;
                        if (SelectedProvider?.InstanceId == selection.InstanceId && IsComposerMenuOpen)
                            RefreshComposerSuggestions(ComposerText, _composerCaret, force: true);
                    }
                    foreach (var task in pending) _delegations.MarkWakeDelivered(task.TaskId);
                    pending = [];
                }
                else status = result;
                if (nativeResumeRefused || result == ThreadStatus.Interrupted || UsageLimitBlocksAutomaticWork(id)) break;
            }
        }
        finally
        {
            resumeAfterStop = ConsumeQueueResumeAfterStop(id, run);
            finishedAsOwner = OwnsProviderRun(id, run);
            if (finishedAsOwner)
            {
                _liveRuns.Remove(id);
                CompleteComposerStop(id, run);
                // A stop requested while a reply was settling suppresses its
                // background Done notification, but not a real persisted interruption.
                if (status == ThreadStatus.Completed && run.IsCancellationRequested)
                    _backgroundAnnouncementSettlements.Remove(id);
                SetLiveThreadStatus(id, status == ThreadStatus.Completed && !run.IsCancellationRequested && HasRunningAgentChildren(id)
                    ? ThreadStatus.Waiting : status);
                if (status == ThreadStatus.Interrupted || run.IsCancellationRequested) _delegations.CancelChildren(id);
            }
        }
        if (!finishedAsOwner) return ThreadStatus.Interrupted;
        RefreshUsageLimitBanner();
        InvalidateUsageLimitRecovery();
        if (!_hostLifetime.IsCancellationRequested && submission.ExplicitClaudeCompactionOffer is null)
        {
            var stopped = run.IsCancellationRequested || status == ThreadStatus.Interrupted;
            if (stopped && resumeAfterStop && (!nativeResumeRefused || submission.ManualCodexResume is null))
            {
                // A new user send supplies its own queue admission, independently of
                // the stopped run's scheduled or background continuation policy.
                _restartAfterSteer.Remove(id);
                TryRunNextQueuedPrompt(id);
            }
            else if (!nativeResumeRefused && !submission.IsAgentWake && !submission.SuppressAutomaticContinuation)
            {
                if (stopped)
                {
                    if (_restartAfterSteer.Remove(id)) TryRunNextQueuedPrompt(id);
                }
                else if (status == ThreadStatus.Completed) ContinueAfterAgentUpdate(id);
                else if (status == ThreadStatus.Failed && !HasRunningAgentChildren(id)) TryRunNextQueuedPrompt(id);
            }
        }
        return status;
    }

    private sealed class TerminalUsageLimitException() : Exception;
    private sealed class ConfirmedCodexStopException() : Exception;

    private readonly Dictionary<string, QueuedCodexStop> _queuedCodexStops = new();

    private sealed class QueuedCodexStop(CancellationTokenSource owner) : IDisposable
    {
        private readonly object _sync = new();
        private readonly CancellationTokenSource _signal = new();
        private readonly CancellationTokenSource _watchdog = new();
        private bool _available;
        private bool _requested;
        private bool _disposed;
        public CancellationTokenSource Owner { get; } = owner;
        public CancellationToken Token => _signal.Token;

        public void SetAvailable(bool available)
        {
            lock (_sync)
                if (!_disposed && !_requested) _available = available;
        }

        public bool Request()
        {
            lock (_sync)
            {
                if (_disposed || !_available || _requested) return false;
                _requested = true;
                _ = BackgroundCancellation.Request(_signal);
                _ = GuardAsync(_watchdog.Token);
                return true;
            }
        }

        private async Task GuardAsync(CancellationToken token)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(6), token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            lock (_sync)
                if (!_disposed && !token.IsCancellationRequested) _ = BackgroundCancellation.Request(Owner);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _watchdog.Cancel();
                _watchdog.Dispose();
                _signal.Dispose();
            }
        }
    }

    private sealed class OversizedProviderRequestException : Exception;

    private sealed class NativeResumeRefusedException(ProviderResumeRefusal refusal) : Exception
    {
        public ProviderResumeRefusal Refusal { get; } = refusal;
    }

    private sealed class UnattendedScheduleInteractionException()
        : InvalidOperationException(UiText.T("后台任务需要人工确认，已拒绝并结束。"));

    internal static bool TryRejectUnattendedProviderInteraction(ProviderStreamEvent evt)
    {
        if (evt.Kind == ProviderStreamEventKind.ApprovalRequired)
        {
            evt.Approval?.TryDecide(ProviderApprovalDecision.Deny);
            return true;
        }
        if (evt.Kind == ProviderStreamEventKind.UserQuestionRequired)
        {
            evt.UserQuestion?.TryCancel();
            return true;
        }
        return evt.Kind == ProviderStreamEventKind.UserQuestionUnavailable;
    }

    private async Task<ThreadStatus> RunProviderTurnAsync(ThreadRecord thread, ComposerSubmission submission,
        ModelSelection selection, CancellationTokenSource run, IReadOnlyList<DelegatedTaskRecord>? deliveredTasks = null,
        Action? onResumeRefused = null)
    {
        var id = thread.ThreadId;
        var token = run.Token;
        if (!OwnsProviderRun(id, run)) return ThreadStatus.Interrupted;
        var inbound = submission.ThreadDelivery;
        var delegatedTask = _delegations.FindByChild(id);
        var manualResume = submission.ManualCodexResume;
        if (delegatedTask is not null)
            thread = BoundSubmittedPermissions(thread, delegatedTask.RuntimeCeiling ?? RuntimeMode.ApprovalRequired,
                delegatedTask.InteractionCeiling ?? _engine.GetThread(delegatedTask.ParentThreadId)?.InteractionMode);
        var prompt = submission.IsAgentWake ? "收到子智能体结果" : submission.Text;
        // Preparation failures can still describe the last known provider.
        var durableBeforeTurn = _engine.GetThread(id);
        var previous = (durableBeforeTurn?.Turns ?? thread.Turns)
            .LastOrDefault(item => item.Execution?.Started == true)?.Execution?.Selection;
        var workStartedAt = DateTimeOffset.Now;
        var providerClock = new ProviderTurnClock();
        var turn = new ChatTurnRecord(Guid.NewGuid().ToString("N"), prompt, "", selection.Driver.ToString(),
            selection.ModelId, "", DateTime.Now.ToString("HH:mm"), [], [],
            Execution: new(selection, null, null, IsAgentWake: submission.IsAgentWake, Started: false, DeliveryRunId: inbound?.RunId,
                SenderThreadId: inbound?.SenderThreadId, SenderTitle: inbound?.SenderTitle, UserMessageAt: workStartedAt,
                UsageLimitRecoveryOf: submission.UsageLimitRecovery?.SourceTurnId, ComposerQueueId: submission.ComposerQueueId)
            { ScheduledPrompt = submission.ScheduledPrompt }, ReplyTo: submission.ReplyTo);
        var model = CreateProviderTimelinePresentation(turn, thread, durableBeforeTurn, submission,
            delegated: delegatedTask is not null);
        model.BeginActivityClock();
        var startupProvider = Providers.FirstOrDefault(candidate =>
            candidate.InstanceId == selection.InstanceId && candidate.Driver == selection.Driver);
        model.ConfigureLiveActivity(startupProvider?.DisplayName ?? (selection.Driver == ProviderDriverKind.Claude
            ? "Claude Code" : selection.Driver.ToString()));
        _turnModels[turn.TurnId] = model;
        if (ActiveThread?.ThreadId == id)
            AppendActiveTimelineModel(model);
        if (Threads.FirstOrDefault(item => item.ThreadId == id) is { } current)
            ReplaceSidebarThread(current with { Status = ThreadStatus.Running, Turns = [.. current.Turns, turn] });
        RefreshSideConversationPresentation(id);

        var status = ThreadStatus.Completed;
        var activities = new List<TurnActivityItem>();
        var toolActivities = new ToolActivityProjection();
        var pendingCodexChoices = new List<CodexAsyncQuestion>();
        using var checklistPreview = selection.Driver == ProviderDriverKind.Claude
            ? new ChecklistReplacementPreview(this) : null;
        IReadOnlyList<MessageAttachment> attachments = [];
        string? sessionScope = null;
        string? continuationScope = null;
        string? sessionId = null;
        string? reportedSessionId = null;
        ClaudeContextSnapshot? measuredClaudeContext = null;
        ClaudeContextCompactionSnapshot? recordedClaudeCompaction = null;
        ClaudeNativeTitleSyncReceipt? observedClaudeTitle = null;
        string? museCredentialProof = null;
        string? reportedNativeTurn = null;
        string? explicitlyStoppedCodexTurn = null;
        (string Directory, string Binding)? gitCheckpointTarget = null;
        string? requestedNativeSessionId = null;
        var carriesProvenExactAnchor = false;
        string? handoffStrategy = null;
        ProviderUsageLimit? usageLimit = null;
        UsageLimitResumeAnchor? usageLimitAnchor = null;
        var canAnchorUsageLimit = false;
        var recoveryPromptAcknowledged = false;
        var contextTransferAttached = false;
        var sharedContinuation = false;
        NativeFollowUpOwner? nativeFollowUpOwner = null;
        QueuedCodexStop? queuedCodexStop = null;
        DirectStartupOwner? startupOwner = null;
        var startupRefused = false;
        var startupComposerVisit = _composerDraftVisit;
        var acpCompactIntent = submission.AcpCompactIntent;
        var explicitlyRequestedAcpCompact = acpCompactIntent is not null;
        var started = false;
        PeerCompletionUnreadOwner? peerUnreadOwner = null;
        ProviderResumeRefusal? resumeRefusal = null;
        var providerRequestTooLarge = false;
        var providerStreamEndedEarly = false;
        DelegatedTaskRecord[] restartNoticeTasks = [];

        void RequireOriginalResumeVisit()
        {
            // Leaving the composer revokes an empty Continue, not the interrupted
            // turn. Use the same unsent refusal as a late native authorization
            // check so no failed placeholder can replace the last valid anchor.
            if (manualResume is { } intent && (intent.DraftVisit != _composerDraftVisit || ActiveThread?.ThreadId != id))
                throw new NativeResumeRefusedException(ProviderResumeRefusal.CodexManualAuthorizationChanged);
        }

        try
        {
            _preparingProviderExecutions[id] = selection;
            RefreshProviderRuntimePicker(id);
            var preparedRoute = RequireExecutionRoute(thread, selection);
            if (submission.RequiredLocalCheckout is { } originalCheckout &&
                !MatchesRequiredLocalCheckout(thread, selection, originalCheckout, preparedRoute.Provider))
                throw new InvalidOperationException(UiText.T("原本机检出目录或提供方已变化，未发送消息。"));
            model.SetLivePauseLabel("正在准备工作区…");
            var preparedWorkspace = await RestoreWorktreeBeforeTurnAsync(thread, token,
                submission.SuppressAutomaticWorkspaceRestore || submission.RequiredLocalCheckout is not null);
            model.SetLivePauseLabel(null);
            if (!OwnsProviderRun(id, run)) return ThreadStatus.Interrupted;
            RequireOriginalResumeVisit();
            attachments = await PersistComposerAttachmentsAsync(submission, token);
            if (!OwnsProviderRun(id, run)) return ThreadStatus.Interrupted;
            model.SetMessageAttachments(attachments);
            if (attachments.Count > 0 && ActiveThread?.ThreadId == id && IsThreadFindOpen)
                QueueThreadFind(preserveSelection: true);
            if (ValidateAttachments(submission.Attachments, selection, prepared: submission.PreparedAttachments is not null) is { } feedback)
                throw new InvalidOperationException(feedback);
            var driver = _providerRouter.Resolve(selection.Driver)
                ?? throw new InvalidOperationException($"{selection.Driver} 没有可用的流式驱动。");
            var directory = RequireTurnWorkspacePath(thread, preparedWorkspace);
            var currentRoute = RequireExecutionRoute(thread, selection, preparedRoute.Route);
            var provider = ProjectProvider(currentRoute.Provider, currentRoute.Project, directory);
            EnsureDeliveryAdapter(thread, provider, inbound?.EnforceLimits == true);
            var credentials = _providerSecrets.Read(provider.InstanceId);
            var remoteAcpPreview = selection.Driver == ProviderDriverKind.AcpRegistry &&
                provider.Configuration is { AcpV2Preview: true, RemoteHost.Length: > 0 };
            if (remoteAcpPreview && (inbound is not null || delegatedTask is not null || submission.IsAgentWake ||
                submission.IsUnattendedSchedule || submission.IsWebhookSchedule))
                throw new InvalidOperationException(UiText.T("SSH ACP v2 预览仅支持手动发送的对话。未发送消息。"));
            var registeredProject = currentRoute.Route.Registration is { } device &&
                currentRoute.Project?.Configuration.RemoteHost == device.Host ? device : null;
            var launch = await _providerSetup.PrepareTurnLaunchAsync(provider, credentials, token,
                    registeredProject, registeredProject is null ? null : directory)
                ?? throw new InvalidOperationException("未找到此提供方的可执行文件。请在设置中检查路径。");
            if (!OwnsProviderRun(id, run)) return ThreadStatus.Interrupted;
            var externallyTriggeredSchedule = submission.IsUnattendedSchedule || submission.IsWebhookSchedule;
            if (externallyTriggeredSchedule)
            {
                if (submission.IsUnattendedSchedule != IsScheduledWorker || selection.Driver != ProviderDriverKind.Codex ||
                    thread.RuntimeMode != RuntimeMode.ApprovalRequired || launch.Remote is not null ||
                    launch.Arguments.Count != 0 || thread.Turns.Count != 0)
                    throw new InvalidOperationException(UiText.T("自动触发任务仅支持本机 Codex 的只读新会话。"));
                launch = launch with { Environment = new Dictionary<string, string>(launch.Environment) { ["MISE_OFFLINE"] = "1" } };
            }
            // Launch preparation can yield. Recheck the exact local or
            // remote registration before any further provider-specific work.
            RequireExecutionRoute(thread, selection, currentRoute.Route);
            // Incoming and externally triggered text is a message, not authorization to run a local composer command.
            var expandPiSkills = selection.Driver == ProviderDriverKind.Pi && launch.Remote is null &&
                Path.IsPathFullyQualified(launch.Executable) && inbound is null && delegatedTask is null &&
                !submission.IsAgentWake && !externallyTriggeredSchedule && submission.ProviderId == provider.InstanceId;
            var localClaudeSkills = selection.Driver == ProviderDriverKind.Claude && launch.Remote is null &&
                Path.IsPathFullyQualified(launch.Executable) && inbound is null && delegatedTask is null &&
                !submission.IsAgentWake && !externallyTriggeredSchedule && submission.ProviderId == provider.InstanceId;
            var explicitClaudeCompaction = submission.ExplicitClaudeCompactionOffer;
            var (input, command, arguments, trailingCommandText, claudeSkillAttachmentContext) =
                submission.CodexGoal is not null ? (submission.Text, null, null, null, false) :
                explicitClaudeCompaction is not null || explicitlyRequestedAcpCompact ? ("/compact", null, null, null, false) :
                inbound is null && !externallyTriggeredSchedule
                    ? await ResolveComposerDispatchAsync(submission, provider, directory, token, expandPiSkills, localClaudeSkills)
                    : (submission.Text, null, null, null, false);
            if (!OwnsProviderRun(id, run)) return ThreadStatus.Interrupted;
            token.ThrowIfCancellationRequested();
            RequireOriginalResumeVisit();
            var admission = RequireExecutionRoute(thread, selection, currentRoute.Route);
            if (externallyTriggeredSchedule && submission.ConfirmUnattendedAdmission?.Invoke() != true)
                throw new InvalidOperationException(UiText.T("自动触发任务未获准继续，未发送消息。"));
            if (submission.SuppressAutomaticWorkspaceRestore && (!admission.Provider.IsAvailable ||
                !admission.Provider.IsAuthenticated ||
                !admission.Provider.Models.Any(item => item.Id == selection.ModelId)))
                throw new InvalidOperationException(UiText.T(submission.UsageLimitRecovery is null
                    ? "定时任务的提供方或模型在准备期间已不可用。" : "原智能体会话不可安全续跑，未发送消息。"));
            RequireTurnWorkspacePath(thread, preparedWorkspace);
            // An unchanged instance registration does not prove its stored credential stayed unchanged.
            if (!string.Equals(credentials, _providerSecrets.Read(provider.InstanceId), StringComparison.Ordinal))
                throw new InvalidOperationException("提供方凭据在准备期间已更改，未发送消息。请重试。");
            if (selection.Driver == ProviderDriverKind.Pi && command == "compact" &&
                (submission.ReplyTo is not null || attachments.Count > 0))
                throw new InvalidOperationException(UiText.T("Pi 压缩上下文不接受附件或引用消息。"));
            if (command is null && trailingCommandText is null && inbound is null && !externallyTriggeredSchedule &&
                !submission.IsAgentWake && delegatedTask is null && submission.Attachments.Count > 0 &&
                submission.Attachments.Count == attachments.Count)
                input = ComposerContextPresentation.RestoreAttachmentOnlyBootstrap(input, attachments);
            if (submission.ReplyTo is { } reply)
            {
                if (!ValidateComposerReplyForSend(id, reply))
                    throw new InvalidOperationException("The local reply source is no longer available in this conversation.");
                // Keep the reply reference separate from the visible user message and treat the excerpt as quoted context.
                if (command is not null) arguments = ComposerSubmissionValidator.AppendReplyReference(arguments ?? "", reply);
                else input = ComposerSubmissionValidator.AppendReplyReference(input, reply);
            }
            var renderedValidation = ComposerSubmissionValidator.ValidateProviderTurn(submission.Text,
                providerUserInput: command is null ? input : (arguments ?? "") + (trailingCommandText ?? ""));
            if (!renderedValidation.CanDispatch)
            {
                if (ActiveThread?.ThreadId == id)
                    AttachmentFeedback = TimelineWorkText.Format("提示词超出 {0} 个字符（上限 {1}）。请缩短或分开发送。",
                        renderedValidation.ExcessCharacters, ComposerSubmissionValidator.ProviderTurnLimit);
                throw new InvalidOperationException("The rendered user input exceeds the composer limit.");
            }
            var usingAcpPreview = selection.Driver == ProviderDriverKind.AcpRegistry && provider.Configuration?.AcpV2Preview == true;
            var managedAntigravity = selection.Driver == ProviderDriverKind.Antigravity &&
                AcpClientDriver.CanAttemptManagedAntigravityResume(launch);
            var usingCursorSdk = selection.Driver == ProviderDriverKind.Cursor && provider.Configuration?.LoginMethod == "sdk" && launch.Remote is null;
            var usingOpenCodeServer = selection.Driver == ProviderDriverKind.OpenCode && launch.Remote is null &&
                (provider.Configuration?.ServerUrl is { Length: > 0 } ||
                 OpenCodeDriver.UsesOwnedServer(launch, provider.Configuration, thread.RuntimeMode, thread.InteractionMode,
                    delegatedTask is not null || inbound?.EnforceLimits == true));
            var usingMuseNative = selection.Driver == ProviderDriverKind.Muse && ProviderSetup.SupportsMuseNativeContinuation(launch);
            var usingManagedPi = selection.Driver == ProviderDriverKind.Pi && launch.Remote is null &&
                PersistentEngine is not null && inbound is null && delegatedTask is null &&
                !submission.IsAgentWake && !externallyTriggeredSchedule;
            var supportsNative = selection.Driver is ProviderDriverKind.Codex or ProviderDriverKind.Claude ||
                usingMuseNative || usingManagedPi || usingCursorSdk || usingAcpPreview || managedAntigravity || usingOpenCodeServer;
            var canResume = supportsNative && ProviderContinuationScope.IsExactEndpoint(selection, admission.Provider);
            var endpointReady = ProviderContinuationScope.IsSelectedEndpointReady(selection, admission.Provider);
            var scope = ProviderSessionScope(provider, launch, directory, credentials);
            var exactRestartNoticeRoute = HasExactRestartNoticeCredential(provider, launch, credentials);
            var usageRetry = submission.UsageLimitRecovery;
            if (usageRetry is { Anchor: { } originalPermissions } && _engine.GetThread(id) is { } currentThread)
                thread = BoundSubmittedPermissions(currentThread, originalPermissions.RuntimeMode, originalPermissions.InteractionMode);
            if (usingMuseNative)
                scope = ProviderSetup.MuseNativeResumeScope(scope, launch, thread.RuntimeMode, thread.InteractionMode, directory) ??
                    throw new InvalidOperationException("无法确认原会话可续接，未发送消息，也未新建会话。");
            OrchestratorPipe? runPipe = null;
            var orchestrator = usingAcpPreview || externallyTriggeredSchedule || manualResume is not null || explicitClaudeCompaction is not null
                ? null : CreateOrchestrator(thread, turn.TurnId, selection, directory, launch, token, out runPipe);
            using var pipe = runPipe;
            canAnchorUsageLimit = canResume && endpointReady && !usingOpenCodeServer && !usingMuseNative && launch.Remote is null && inbound is null && delegatedTask is null &&
                !submission.IsAgentWake && !externallyTriggeredSchedule;
            var usageCredentialProof = canAnchorUsageLimit ? ProviderSetup.UsageRecoveryCredentialProof(provider, launch) : null;
            canAnchorUsageLimit &= usageCredentialProof is not null;
            if (usageRetry is not null &&
                (!canAnchorUsageLimit || !UsageLimitRecoveryPolicy.MatchesRoute(usageRetry, scope, selection, usageCredentialProof) ||
                    _pendingPickerSelections.ContainsKey(id) || _archivedThreads.Contains(id) ||
                    PersistentEngine?.TryClaimUsageLimitRecovery(usageRetry, DateTimeOffset.UtcNow, Settings.AutoResumeLimitedThreads) != true))
                throw new InvalidOperationException(UiText.T("原智能体会话不可安全续跑，未发送消息。"));
            continuationScope = canResume && endpointReady ? SharedProviderContinuationScope(provider, launch, directory, credentials) : null;
            var fresh = submission.FreshContextRequested || inbound?.FreshContext == true;
            // Queue entries store input and the picker choice, not authority
            // to resume a native ID. Preparation can await disk/device work;
            // take a current committed transcript at request admission.
            var committed = _engine.GetThread(id) ?? throw new InvalidOperationException("会话已不可用，未发送消息。");
            var history = committed.Turns;
            var priorExecution = history.LastOrDefault(item => item.Execution?.Started == true)?.Execution;
            previous = priorExecution?.Selection;
            var previousFresh = history.LastOrDefault(item => item.Execution is { Started: true, FreshContext: true });
            var contextHistory = previousFresh is null ? history : history.SkipWhile(item => item.TurnId != previousFresh.TurnId).ToArray();
            if (!fresh && inbound is null && !submission.IsAgentWake &&
                ProviderSetup.HasPiScopeDrift(contextHistory, selection, usingManagedPi ? scope : null))
            {
                const string piScopeChanged = "原 Pi 会话的工作区或配置已更改。未发送消息；如需继续，请明确开启新上下文。";
                if (ActiveThread?.ThreadId == id) AttachmentFeedback = UiText.T(piScopeChanged);
                throw new InvalidOperationException(piScopeChanged);
            }
            var checkpoint = canResume && !fresh
                ? ProviderHandoffPlanner.FindCheckpoint(contextHistory, scope, continuationScope) ??
                    (endpointReady && !usingAcpPreview && !managedAntigravity && !usingOpenCodeServer &&
                        !usingMuseNative && !usingManagedPi
                        ? ImportedCheckpoint(committed, contextHistory, provider, launch, directory, scope) : null)
                : null;
            bool OwnsAuthorizedAcpCompact()
            {
                if (acpCompactIntent is not { } authorized || !OwnsProviderRun(id, run) ||
                    token.IsCancellationRequested || !CanOwnAcpCompactDraft(id, authorized.Visit, authorized.RawText) ||
                    CurrentSelection() != authorized.Selection || ActiveThread is not { } foreground ||
                    foreground.RuntimeMode != RuntimeMode.FullAccess || foreground.InteractionMode != InteractionMode.Default)
                    return false;
                try
                {
                    RequireExecutionRoute(foreground, selection, currentRoute.Route);
                    RequireTurnWorkspacePath(foreground, preparedWorkspace);
                    return string.Equals(credentials, _providerSecrets.Read(provider.InstanceId), StringComparison.Ordinal);
                }
                catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or
                    System.Data.Common.DbException) { return false; }
            }
            bool OwnsManualResume()
            {
                if (manualResume is not { } captured || !OwnsProviderRun(id, run) || token.IsCancellationRequested ||
                    captured.DraftVisit != _composerDraftVisit || !ManualResumeComposerIsClear(id) ||
                    CurrentSelection() != selection || ActiveThread is not { } foreground ||
                    foreground.RuntimeMode != captured.Anchor.RuntimeMode ||
                    foreground.InteractionMode != captured.Anchor.InteractionMode ||
                    captured.RequiredStop is not null && !IsEmptyResumeEditor() ||
                    _engine.GetThread(id) is not { } latest ||
                    ReadManualResumeAnchor(latest, selection, captured.RequiredStop) != captured.Anchor ||
                    captured.Anchor.SessionScope != scope || !string.Equals(credentials, _providerSecrets.Read(provider.InstanceId), StringComparison.Ordinal))
                    return false;
                try
                {
                    RequireExecutionRoute(foreground, selection, currentRoute.Route);
                    RequireTurnWorkspacePath(foreground, preparedWorkspace);
                    return true;
                }
                catch (InvalidOperationException) { return false; }
            }

            if (manualResume is not null && (!canResume || !endpointReady || launch.Remote is not null ||
                inbound is not null || delegatedTask is not null || submission.IsAgentWake || externallyTriggeredSchedule ||
                usageRetry is not null || fresh || attachments.Count != 0 || command is not null || !OwnsManualResume()))
                throw new InvalidOperationException("原 Codex 会话的归属或权限已变更，未发送消息。");

            var handoff = manualResume is { } resume
                ? new ProviderHandoff(resume.Anchor.SessionId, null, null)
                : usageRetry is { Anchor: { } retryAnchor }
                ? new ProviderHandoff(retryAnchor.SessionId, null, null)
                : ProviderHandoffPlanner.Plan(fresh ? [] : contextHistory, scope, checkpoint);
            if (submission.CodexGoal is not null &&
                (selection.Driver != ProviderDriverKind.Codex || launch.Remote is not null || launch.Arguments.Count != 0 ||
                 fresh || delegatedTask is not null || inbound is not null || submission.IsAgentWake || externallyTriggeredSchedule ||
                 attachments.Count != 0 || submission.ReplyTo is not null || thread.InteractionMode == InteractionMode.Plan ||
                 handoff.Context is not null || history.Count != 0 && (checkpoint is null || checkpoint.ImportedAnchor ||
                    checkpoint.Scope != scope || handoff.NativeSessionId != checkpoint.SessionId)))
                throw new InvalidOperationException(UiText.T("无法确认 Codex 会话归属，未执行目标命令。"));
            if (explicitClaudeCompaction is { } compact &&
                (!canResume || !endpointReady || launch.Remote is not null || fresh || inbound is not null ||
                 delegatedTask is not null || externallyTriggeredSchedule || submission.IsAgentWake ||
                 attachments.Count != 0 || submission.ReplyTo is not null || compact.Scope != scope ||
                 handoff.NativeSessionId != compact.Snapshot.NativeSessionId || handoff.Context is not null ||
                 !OwnsClaudeCompactionIntent(compact, selection)))
                throw new InvalidOperationException(UiText.T("无法确认原 Claude 会话，未发送压缩命令。"));
            if (acpCompactIntent is { } compactIntent &&
                (!usingAcpPreview || launch.Remote is not null || !canResume || !endpointReady || fresh || usageRetry is not null || submission.ReplyTo is not null ||
                 attachments.Count != 0 || !CanOwnAcpCompactDraft(id, compactIntent.Visit, compactIntent.RawText) ||
                 compactIntent.ThreadId != id || compactIntent.Selection != selection ||
                 thread.RuntimeMode != RuntimeMode.FullAccess || thread.InteractionMode != InteractionMode.Default ||
                 checkpoint is null || checkpoint.ImportedAnchor || handoff.NativeSessionId != checkpoint.SessionId ||
                 handoff.Context is not null ||
                 !contextHistory.Any(prior => prior.TurnId == checkpoint.LastTurnId && !prior.IsInherited &&
                     prior.Execution is { Started: true, NativeSessionConfirmed: true } owned &&
                     owned.SessionScope == scope && owned.Selection == selection && owned.SessionId == checkpoint.SessionId)))
                throw new NativeResumeRefusedException(ProviderResumeRefusal.AcpCompactUnsupported);
            if (!fresh && canResume && handoff.NativeSessionId is null &&
                ProviderHandoffPlanner.HasKnownExactSession(contextHistory, scope))
            {
                const string blocked = "无法确认原智能体会话。未发送消息、重放历史或新建会话。";
                if (ActiveThread?.ThreadId == id) AttachmentFeedback = UiText.T(blocked);
                throw new InvalidOperationException(blocked);
            }
            if (!fresh && selection.Driver == ProviderDriverKind.Muse && handoff.NativeSessionId is null &&
                contextHistory.Any(item => item.Execution is { Started: true, NativeSessionConfirmed: true } prior &&
                    prior.Selection.Driver == ProviderDriverKind.Muse && prior.Selection.InstanceId == selection.InstanceId &&
                    ProviderSessionCheckpoint.IsNativeSessionId(prior.SessionId)))
            {
                // Changing the runtime scope cannot silently create a replacement
                // or replay the saved native transcript into an unverified account.
                const string blocked = "原 Muse 会话的运行配置已变更，未发送消息。请恢复原配置或新开会话。";
                if (ActiveThread?.ThreadId == id) AttachmentFeedback = UiText.T(blocked);
                throw new InvalidOperationException(blocked);
            }
            requestedNativeSessionId = handoff.NativeSessionId;
            var manualBusyRetry = submission.AcpBusyRetryIntent is { } manualAcp &&
                manualAcp.ThreadId == id && manualAcp.Selection == selection && usingAcpPreview && launch.Remote is null &&
                !fresh && !externallyTriggeredSchedule && !submission.IsAgentWake && submission.ComposerQueueId is null &&
                inbound is null && delegatedTask is null && command is null && acpCompactIntent is null &&
                thread.RuntimeMode == RuntimeMode.FullAccess && thread.InteractionMode == InteractionMode.Default &&
                handoff.Context is null && checkpoint is { ImportedAnchor: false } manualAcpAnchor &&
                requestedNativeSessionId == manualAcpAnchor.SessionId && contextHistory.Any(item =>
                    item.TurnId == manualAcpAnchor.LastTurnId && !item.IsInherited &&
                    item.Execution is { Started: true, NativeSessionConfirmed: true, Status: ThreadStatus.Completed } execution &&
                    execution.Selection == selection && execution.SessionScope == scope);

            bool OwnsManualAcpBusyRetry()
            {
                // The ordinary Composer owns this pipeline on the dispatcher.
                // An off-dispatcher worker is not a substitute for that authority.
                if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess() || !manualBusyRetry ||
                    submission.AcpBusyRetryIntent is not { } intent || intent.Visit != _composerDraftVisit ||
                    token.IsCancellationRequested || !OwnsProviderRun(id, run) || IsOrchestrationClosing ||
                    _archivedThreads.Contains(id) || CurrentSelection() != intent.Selection ||
                    ActiveThread is not { } current || current.ThreadId != id ||
                    current.RuntimeMode != RuntimeMode.FullAccess || current.InteractionMode != InteractionMode.Default)
                    return false;
                try
                {
                    RequireExecutionRoute(current, selection, currentRoute.Route);
                    RequireTurnWorkspacePath(current, preparedWorkspace);
                    return string.Equals(credentials, _providerSecrets.Read(provider.InstanceId), StringComparison.Ordinal) &&
                        _engine.GetThread(id) is { } latest &&
                        ProviderHandoffPlanner.FindCheckpoint(latest.Turns, scope, continuationScope) == checkpoint;
                }
                catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or
                    System.Data.Common.DbException) { return false; }
            }

            carriesProvenExactAnchor = requestedNativeSessionId is not null &&
                (usageRetry is not null || checkpoint is { ImportedAnchor: false } anchor &&
                    contextHistory.Any(item => item.TurnId == anchor.LastTurnId && item.Execution?.SessionScope == scope));
            sharedContinuation = handoff.NativeSessionId is not null && continuationScope is not null &&
                priorExecution?.ContinuationScope == continuationScope && previous is not null &&
                previous.Driver == selection.Driver && previous.InstanceId != selection.InstanceId;
            if (inbound is not null)
            {
                var routeBack = orchestrator is null ? "" : " If a reply is needed, call t3_thread_send with that threadId.";
                input = $"Message from LiberCode conversation {inbound.SenderThreadId}.{routeBack}\n\n{input}";
            }
            MuseMissingSessionRecovery? museRecovery = null;
            if (usingMuseNative) museCredentialProof = ProviderSetup.MuseExactCredentialProof(launch);
            ModelSelection? museRecoverySource = null;
            if (usingMuseNative && carriesProvenExactAnchor && handoff.NativeSessionId is { } museId &&
                command is null && inbound is null && delegatedTask is null && !submission.IsAgentWake &&
                usageRetry is null && museCredentialProof is not null &&
                ConversationContextHandoff.PlanMuseMissingSessionRecovery(contextHistory, scope, museId, museCredentialProof) is { } recoverable)
            {
                var recoveryPrompt = recoverable.Context + "\n\nLatest request:\n" + input;
                if (ComposerSubmissionValidator.ValidateProviderTurn(submission.Text, providerUserInput: recoveryPrompt).CanDispatch)
                {
                    museRecovery = new(museId, recoveryPrompt, submission.Text, museCredentialProof);
                    museRecoverySource = recoverable.Source;
                }
            }
            if (!usingAcpPreview && handoff.Context is { } context)
            {
                contextTransferAttached = true;
                if (command is not null) arguments = (arguments ?? "") + "\n\n" + context;
                input = input.StartsWith("/skill:", StringComparison.Ordinal)
                    ? input + "\n\n" + context
                    : context + "\n\nLatest request:\n" + input;
            }
            if (!remoteAcpPreview && !submission.IsAgentWake && deliveredTasks is { Count: > 0 })
                input += "\n\n" + BuildAgentWake(selection, deliveredTasks).Text;
            if (exactRestartNoticeRoute && !fresh && !externallyTriggeredSchedule && !submission.IsAgentWake &&
                !submission.SuppressAutomaticContinuation && inbound is null && delegatedTask is null &&
                command is null && usageRetry is null && checkpoint is { ImportedAnchor: false } exactCheckpoint &&
                exactCheckpoint.Scope == scope && handoff.NativeSessionId == exactCheckpoint.SessionId)
            {
                var candidates = RestartInterruptedNativeTasks(committed, selection, scope, exactCheckpoint.SessionId);
                if (candidates.Length > 0)
                {
                    var notes = string.Join("\n", candidates.Select(task => "- " + RestartTaskLabel(task.Title)));
                    var withNotice = input + "\n\nBackground work interrupted by the previous host exit; these tasks did not finish:\n" + notes;
                    if (ComposerSubmissionValidator.ValidateProviderTurn(submission.Text, providerUserInput: withNotice).CanDispatch)
                    {
                        input = withNotice;
                        restartNoticeTasks = candidates;
                    }
                }
            }
            var machine = ProviderSetup.ProjectMachineFor(launch.Remote?.Host);
            var additionalDirectories = !externallyTriggeredSchedule && submission.RequiredLocalCheckout is null &&
                PersistentEngine?.ReadManagedWorktree(directory) is { } workspace && workspace.Host == machine.Host
                ? workspace.Checkouts.Select(checkout => checkout.Path)
                    .Where(path => !machine.Contains(directory, path) && machine.Contains(workspace.Root, path)).Distinct().ToArray()
                : [];
            if (manualResume is not null && (additionalDirectories.Length != 0 || !OwnsManualResume()))
                throw new InvalidOperationException("原 Codex 会话的归属或权限已变更，未发送消息。");
            if (additionalDirectories.Length > 0)
                input += "\n\nAdditional Git checkouts belonging to this workspace:\n" +
                    string.Join('\n', additionalDirectories.Select(path => "- " + path));
            if (!IsStaticPreview && PersistentEngine is not null && canResume && endpointReady &&
                selection.Driver == ProviderDriverKind.Codex && launch.Remote is null && additionalDirectories.Length == 0 &&
                inbound is null && delegatedTask is null && !submission.IsAgentWake && !externallyTriggeredSchedule && usageRetry is null)
            {
                if (await BindCheckpointCheckoutAsync(directory, token) is { } gitBinding)
                    gitCheckpointTarget = (directory, gitBinding);
                if (!OwnsProviderRun(id, run)) return ThreadStatus.Interrupted;
                RequireExecutionRoute(thread, selection, currentRoute.Route);
                RequireTurnWorkspacePath(thread, preparedWorkspace);
                if (!string.Equals(credentials, _providerSecrets.Read(provider.InstanceId), StringComparison.Ordinal))
                    throw new InvalidOperationException("提供方凭据在准备期间已更改，未发送消息。请重试。");
            }
            token.ThrowIfCancellationRequested();
            RequireOriginalResumeVisit();
            // Live stdio/ACP alone is not proof that the provider accepts guidance.
            // Pi only opts in for a scoped compact command on a verified native session.
            if (manualResume is null && explicitClaudeCompaction is null &&
                (selection.Driver is (ProviderDriverKind.Codex or ProviderDriverKind.Claude or ProviderDriverKind.Antigravity) ||
                 usingManagedPi && command != "compact" && handoff.NativeSessionId is not null) && launch.Remote is null &&
                inbound is null && delegatedTask is null && !submission.IsAgentWake && !externallyTriggeredSchedule)
            {
                nativeFollowUpOwner = new(run, Guid.ParseExact(turn.TurnId, "N"), model);
                _nativeFollowUps[id] = nativeFollowUpOwner;
            }
            if (selection.Driver == ProviderDriverKind.Codex && launch.Remote is null && command is null &&
                manualResume is null && inbound is null && delegatedTask is null &&
                !submission.IsAgentWake && !externallyTriggeredSchedule)
            {
                queuedCodexStop = new(run);
                _queuedCodexStops[id] = queuedCodexStop;
            }
            if (queuedCodexStop is not null && !IsScheduledWorker && !submission.IsUnattendedSchedule &&
                orchestrator is not null && launch.Arguments.Count == 0 && submission.ComposerQueueId is null &&
                usageRetry is null && PersistentEngine is { } startupStore)
            {
                var receipt = await Task.Run(() => startupStore.TryReserveProviderStartup(id, turn.TurnId, scope), token);
                if (receipt is null)
                {
                    startupRefused = true;
                    throw new InvalidOperationException("Local Codex startup ownership reservation was refused.");
                }
                startupOwner = new(startupStore, receipt);
                _directStartupOwners[id] = (run, startupOwner);
                if (!OwnsProviderRun(id, run) || token.IsCancellationRequested)
                {
                    await startupOwner.ReleaseUnsentAsync();
                    return ThreadStatus.Interrupted;
                }
            }
            ClaudeTitleSyncIntent? claudeTitleSync = null;
            if (selection.Driver == ProviderDriverKind.Claude && submission.AuthorizesClaudeTitleSync &&
                launch.Remote is null && PersistentEngine is not null && ActiveThread?.ThreadId == id &&
                !fresh && explicitClaudeCompaction is null && inbound is null && delegatedTask is null &&
                !submission.IsAgentWake && !externallyTriggeredSchedule && submission.ComposerQueueId is null &&
                checkpoint?.ImportedAnchor != true && _engine.GetThread(id) is { } titled && titled.ImportedConversation is null &&
                titled.ForkedFrom is null && titled.LocalSideChatParentId is null)
            {
                var titleAtSend = titled.Title;
                var exactSession = handoff.NativeSessionId;
                var priorTitle = exactSession is null ? null : contextHistory.LastOrDefault(prior =>
                    !prior.IsInherited && prior.Execution is { NativeSessionConfirmed: true } execution &&
                    execution.Selection == selection && execution.SessionScope == scope && execution.SessionId == exactSession &&
                    execution.ClaudeTitleSync?.SessionId == exactSession)?.Execution?.ClaudeTitleSync?.LocalTitle;

                claudeTitleSync = new(titleAtSend, priorTitle, exactSession, () =>
                {
                    if (!OwnsProviderRun(id, run) || ActiveThread is not { } foreground || foreground.ThreadId != id ||
                        token.IsCancellationRequested || CurrentSelection() != selection || _archivedThreads.Contains(id) ||
                        foreground.RuntimeMode != thread.RuntimeMode || foreground.InteractionMode != thread.InteractionMode ||
                        IsProjectProviderDisabled(foreground.ProjectId, selection.InstanceId)) return false;
                    try
                    {
                        RequireExecutionRoute(foreground, selection, currentRoute.Route);
                        RequireTurnWorkspacePath(foreground, preparedWorkspace);
                        return _engine.GetThread(id)?.Title == titleAtSend &&
                            string.Equals(credentials, _providerSecrets.Read(provider.InstanceId), StringComparison.Ordinal);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
                        System.Data.Common.DbException) { return false; }
                });
            }
            if (submission.RequiredLocalCheckout is { } exactCheckout &&
                (launch.Remote is not null || directory != exactCheckout ||
                    !MatchesRequiredLocalCheckout(thread, selection, exactCheckout, provider)))
                throw new InvalidOperationException(UiText.T("原本机检出目录或提供方已变化，未发送消息。"));
            var request = new ProviderTurnRequest(launch.Remote?.Directory ?? directory, input, selection,
                thread.RuntimeMode, thread.InteractionMode, launch, provider.Configuration,
                usingCursorSdk ? _providerSetup.CursorSessionDirectory(id, scope) :
                usingManagedPi ? _providerSetup.PiSessionStorageRoot() : null,
                attachments, command, arguments, trailingCommandText, handoff.NativeSessionId, orchestrator,
                IsDelegated: delegatedTask is not null || inbound?.EnforceLimits == true,
                AdditionalWorkingDirectories: explicitClaudeCompaction is null ? additionalDirectories : null,
                ConversationOwnerId: id,
                CodexThreadReuseScope: selection.Driver == ProviderDriverKind.Codex ? scope : null,
                NativeSteerRunId: nativeFollowUpOwner?.TurnId,
                RegisterNativeSteer: nativeFollowUpOwner is not { } steerOwner ? null : registration =>
                {
                    steerOwner.Register(registration);
                    NotifyNativeSteerAvailability(id);
                },
                RequireExactResume: manualBusyRetry || explicitlyRequestedAcpCompact || explicitClaudeCompaction is not null || manualResume is not null || usageRetry is not null ||
                    (managedAntigravity || usingMuseNative) && handoff.NativeSessionId is not null ||
                    usingManagedPi && command == "compact",
                CodexOrchestrator: selection.Driver == ProviderDriverKind.Codex ? pipe?.Server : null,
                PiSessionScope: usingManagedPi ? scope : null,
                MuseRecovery: museRecovery)
            {
                CodexGoal = submission.CodexGoal,
                ExpandPiSkillReferences = expandPiSkills,
                ExplicitCodexStop = queuedCodexStop?.Token ?? default,
                SetCodexQueuedStopAvailable = queuedCodexStop is null ? null : queuedCodexStop.SetAvailable,
                ClaudeSkillAttachmentContext = claudeSkillAttachmentContext,
                ExplicitClaudeCompaction = explicitClaudeCompaction is not null,
                ConfirmExplicitClaudeCompaction = explicitClaudeCompaction is not { } capturedCompact ? null :
                    () => OwnsProviderRun(id, run) && !token.IsCancellationRequested &&
                        OwnsClaudeCompactionIntent(capturedCompact, selection),
                ImportedNativeSession = selection.Driver == ProviderDriverKind.Claude &&
                    checkpoint is { ImportedAnchor: true } && checkpoint.SessionId == handoff.NativeSessionId,
                ManualCodexResume = manualResume?.Anchor,
                ConfirmManualCodexResume = manualResume is null ? null : OwnsManualResume,
                StartupBoundary = startupOwner?.Gate,
                ClaudeTitleSync = claudeTitleSync,
                ExplicitAcpCompaction = explicitlyRequestedAcpCompact,
                ConfirmExplicitAcpCompaction = acpCompactIntent is null ? null : OwnsAuthorizedAcpCompact,
                ConfirmManualAcpBusyRetry = manualBusyRetry ? OwnsManualAcpBusyRetry : null
            };
            if (IsProjectProviderDisabled(thread.ProjectId, selection.InstanceId))
                throw new InvalidOperationException(ProjectProviderDisabledFeedback(selection.InstanceId));
            // A started portable attempt is still a barrier in the exact
            // instance's history; unverified readiness grants no shared group.
            sessionScope = supportsNative ? scope : null;
            sessionId = handoff.NativeSessionId;
            handoffStrategy = handoff.Strategy;
            started = true;
            model.SetExecution(turn.Execution! with
            {
                PreviousSelection = previous, Handoff = handoffStrategy, Started = true, Status = ThreadStatus.Running,
                ContinuationScope = continuationScope, ContextTransferAttached = contextTransferAttached, FreshContext = fresh,
                SharedContinuation = sharedContinuation
            });
            if (ActiveThread?.ThreadId == id) RefreshPendingHandoffPresentation();
            if (inbound is not null) _threadMailbox.SetStatus(inbound.RunId, ThreadStatus.Running);
            _delegations.ReportRunState(id, DelegatedTaskState.Running);
            _activeProviderExecutions[id] = new(selection, thread.RuntimeMode, thread.InteractionMode,
                launch.Remote is null, inbound is null && delegatedTask is null && !submission.IsAgentWake, launch.Remote?.Host)
            { NativeSessionScope = sessionScope };
            _preparingProviderExecutions.Remove(id);
            RefreshProviderRuntimePicker(id);
            if (launch.Remote is null && preparedWorkspace.Host is null && inbound is null && delegatedTask is null && !submission.IsAgentWake &&
                submission.ScheduledPrompt is null && thread.LocalSideChatParentId is null && thread.ImportedConversation is null &&
                PersistentEngine is not null && !IsScheduledWorker && !token.IsCancellationRequested && OwnsProviderRun(id, run))
                ForegroundThreadActivityRequested?.Invoke(this, id, turn.TurnId, null);
            if (launch.Remote is null && preparedWorkspace.Host is null && command is null &&
                additionalDirectories.Length == 0 && !request.IsDelegated &&
                inbound is null && delegatedTask is null && deliveredTasks is not { Count: > 0 } &&
                !token.IsCancellationRequested && OwnsProviderRun(id, run))
                peerUnreadOwner = CapturePeerCompletionUnreadOwner(thread, turn, submission, directory);
            providerClock.Start();
            var parkedEdit = launch.Remote is null && inbound is null && delegatedTask is null ? submission.ParkedQueueEdit : null;
            var parkedRunAccepted = false;
            await foreach (var evt in driver.ExecuteTurnAsync(request, token))
            {
                var ownsRun = OwnsProviderRun(id, run);
                var ownsAssistantProgressEvent = selection.Driver == ProviderDriverKind.Codex && preparedWorkspace.Host is null &&
                    !request.IsDelegated && ownsRun && !token.IsCancellationRequested &&
                    !providerClock.ProviderCompleted && nativeFollowUpOwner?.AwaitingReceipt != true;
                if (ownsRun && explicitClaudeCompaction is { } compactTurn && evt.Kind == ProviderStreamEventKind.Completed &&
                    (evt.ClaudeCompaction is not { } receipt || receipt.NativeSessionId != compactTurn.Snapshot.NativeSessionId))
                    throw new InvalidOperationException(UiText.T("未收到 Claude 的本机压缩确认，草稿尚未发送。"));
                if (!providerClock.ObserveProviderEvent(evt.Kind == ProviderStreamEventKind.Completed, token, ownsRun))
                {
                    if (evt.Kind == ProviderStreamEventKind.ApprovalRequired)
                        evt.Approval?.TryDecide(ProviderApprovalDecision.Deny);
                    if (evt.Kind == ProviderStreamEventKind.UserQuestionRequired)
                        evt.UserQuestion?.TryCancel();
                    if (!ownsRun) return ThreadStatus.Interrupted;
                    continue;
                }
                if (parkedEdit is { } recovery && recovery.Original.Id == submission.ComposerQueueId &&
                    recovery.Original.ThreadId == id && (parkedRunAccepted |= QueueDispatchWasAccepted(selection.Driver, evt)) &&
                    RecoverParkedQueuedEditAfterAcceptance(recovery))
                    parkedEdit = null;
                if (!recoveryPromptAcknowledged && usageRetry?.Anchor is { } pendingReceipt && canResume &&
                    requestedNativeSessionId == pendingReceipt.SessionId &&
                    ProviderPromptDelivery.IsConfirmed(selection.Driver, pendingReceipt.SessionId, evt) &&
                    usageCredentialProof is not null && usageCredentialProof == ProviderSetup.UsageRecoveryCredentialProof(provider, launch))
                    recoveryPromptAcknowledged = true;
                if (submission.IsUnattendedSchedule && TryRejectUnattendedProviderInteraction(evt))
                    throw new UnattendedScheduleInteractionException();
                if (usingMuseNative && evt.Kind == ProviderStreamEventKind.Completed &&
                    ProviderSetup.MuseExactCredentialProof(launch) != museCredentialProof)
                    museCredentialProof = null;
                if (selection.Driver == ProviderDriverKind.Codex && evt.CodexUsage is { } codexUsage)
                    model.SetExecution(model.Record.Execution! with { CodexUsage = codexUsage });
                if (selection.Driver == ProviderDriverKind.Claude && evt.ClaudeUsage is { } claudeUsage)
                    model.SetExecution(model.Record.Execution! with { ClaudeUsage = claudeUsage });
                if (evt.Kind == ProviderStreamEventKind.Completed && selection.Driver == ProviderDriverKind.Claude &&
                    launch.Remote is null && inbound is null && delegatedTask is null && !submission.IsAgentWake &&
                    !externallyTriggeredSchedule && command is null && evt.ClaudeContext is { } measured &&
                    measured.NativeSessionId == reportedSessionId)
                    measuredClaudeContext = measured;
                // This only records the already-authorized successful local
                // manual receipt; never infer a boundary from title, prompt,
                // usage totals, or a generic system message.
                if (explicitClaudeCompaction is { } confirmedCompact &&
                    evt.Kind == ProviderStreamEventKind.Completed && selection.Driver == ProviderDriverKind.Claude &&
                    launch.Remote is null && preparedWorkspace.Host is null &&
                    inbound is null && delegatedTask is null && !submission.IsAgentWake && !externallyTriggeredSchedule &&
                    evt.ClaudeCompaction is { } compactReceipt && compactReceipt.NativeSessionId == reportedSessionId &&
                    compactReceipt.NativeSessionId == confirmedCompact.Snapshot.NativeSessionId &&
                    evt.ClaudeCompactionObservedAt is { } compactObservedAt)
                    recordedClaudeCompaction = ContextWindowTokens.RecordCompaction(compactReceipt, compactObservedAt);
                if (claudeTitleSync is not null && evt.Kind == ProviderStreamEventKind.Completed &&
                    evt.ClaudeTitleSync is { } titleReceipt && titleReceipt.SessionId == reportedSessionId)
                    observedClaudeTitle = titleReceipt;
                switch (evt.Kind)
                {
                    case ProviderStreamEventKind.StartupPhase:
                        model.ApplyLiveStartupPhase(evt.Text);
                        break;
                    case ProviderStreamEventKind.ProviderRetryUpdated when evt.ProviderRetry is { } retry:
                        model.ObserveLiveProviderOutput();
                        model.SetExecution(model.Record.Execution! with { ProviderRetry = retry });
                        break;
                    case ProviderStreamEventKind.Error when evt.UsageLimit is { } quota:
                        var observedAt = quota.ObservedAt ?? DateTimeOffset.UtcNow;
                        usageLimit = quota with { ObservedAt = observedAt };
                        if (canAnchorUsageLimit && sessionScope is { } exactScope &&
                            ProviderSessionCheckpoint.IsNativeSessionId(sessionId) &&
                            // Initial resume arguments are not evidence by themselves. A quota
                            // turn must have acknowledged the native session before settlement.
                            reportedSessionId == sessionId && usageCredentialProof is not null &&
                            usageCredentialProof == ProviderSetup.UsageRecoveryCredentialProof(provider, launch))
                            usageLimitAnchor = new(sessionId!, exactScope, observedAt, thread.RuntimeMode, thread.InteractionMode,
                                usageCredentialProof);
                        throw new TerminalUsageLimitException();
                    case ProviderStreamEventKind.Error when selection.Driver == ProviderDriverKind.Claude &&
                        evt.ResumeRefusal is ProviderResumeRefusal.EmptyClaudeTranscript or ProviderResumeRefusal.MissingImportedClaudeTranscript:
                        throw new NativeResumeRefusedException(evt.ResumeRefusal.Value);
                    case ProviderStreamEventKind.Error when manualResume is not null && reportedSessionId is null &&
                        evt.ResumeRefusal is ProviderResumeRefusal.CodexManualAuthorizationChanged or
                            ProviderResumeRefusal.CodexManualNativeIdentityChanged or ProviderResumeRefusal.CodexManualNativeThreadInUse:
                        throw new NativeResumeRefusedException(evt.ResumeRefusal.Value);
                    case ProviderStreamEventKind.Error when explicitlyRequestedAcpCompact && reportedSessionId is null &&
                        evt.ResumeRefusal == ProviderResumeRefusal.AcpCompactUnsupported:
                        throw new NativeResumeRefusedException(ProviderResumeRefusal.AcpCompactUnsupported);
                    case ProviderStreamEventKind.Error when evt.ExplicitCodexStopConfirmed &&
                        selection.Driver == ProviderDriverKind.Codex && queuedCodexStop?.Token.IsCancellationRequested == true:
                        if (!token.IsCancellationRequested && reportedSessionId is not null && reportedNativeTurn is not null &&
                            evt.NativeTurnId == reportedNativeTurn)
                            explicitlyStoppedCodexTurn = reportedNativeTurn;
                        throw new ConfirmedCodexStopException();
                    case ProviderStreamEventKind.Error when ProviderRequestSizeFailure.IsOversized(evt.Text):
                        // The retry would resend the same oversized history. Do not
                        // echo or log the untrusted HTML response.
                        throw new OversizedProviderRequestException();
                    case ProviderStreamEventKind.Error:
                        throw new InvalidOperationException(UiText.T(evt.Text));
                    case ProviderStreamEventKind.ApprovalRequired when evt.Approval is { } approval:
                        model.ObserveLiveProviderOutput();
                        model.SetLivePauseLabel("等待审批");
                        _pendingActions[id] = new PendingPreviewAction(true) { Approval = approval };
                        SetLiveThreadStatus(id, ThreadStatus.Waiting);
                        _delegations.ReportRunState(id, DelegatedTaskState.Waiting, approval.Id);
                        if (inbound is not null) _threadMailbox.SetStatus(inbound.RunId, ThreadStatus.Waiting);
                        RefreshPendingAction();
                        break;
                    case ProviderStreamEventKind.ApprovalResolved when evt.Approval is { } resolved &&
                        TryResolveProviderPendingAction(id, resolved):
                        model.SetLivePauseLabel(null);
                        SetLiveThreadStatus(id, ThreadStatus.Running);
                        _delegations.ReportRunState(id, DelegatedTaskState.Running);
                        if (inbound is not null) _threadMailbox.SetStatus(inbound.RunId, ThreadStatus.Running);
                        RefreshPendingAction();
                        break;
                    case ProviderStreamEventKind.UserQuestionRequired when evt.UserQuestion is { } question:
                        if (!ShowProviderQuestion(id, run, question))
                        {
                            question.TryCancel();
                            break;
                        }
                        model.ObserveLiveProviderOutput();
                        model.SetLivePauseLabel("等待你的回答");
                        SetLiveThreadStatus(id, ThreadStatus.Waiting);
                        _delegations.ReportRunState(id, DelegatedTaskState.Waiting);
                        if (inbound is not null) _threadMailbox.SetStatus(inbound.RunId, ThreadStatus.Waiting);
                        break;
                    case ProviderStreamEventKind.UserQuestionResolved when evt.UserQuestion is { } answered &&
                        ClearProviderQuestion(id, answered):
                        model.SetLivePauseLabel(null);
                        SetLiveThreadStatus(id, ThreadStatus.Running);
                        _delegations.ReportRunState(id, DelegatedTaskState.Running);
                        if (inbound is not null) _threadMailbox.SetStatus(inbound.RunId, ThreadStatus.Running);
                        break;
                    case ProviderStreamEventKind.UserQuestionUnavailable:
                        activities.Add(new(Guid.NewGuid().ToString("N"), ActivityKind.Tool, UiText.T("智能体问题"),
                            UiText.T("此问题无法在 LiberCode 中回答。"), DateTimeOffset.UtcNow.ToString("O")));
                        model.SetLiveActivities(activities);
                        break;
                    case ProviderStreamEventKind.PlanUpdated when evt.Plan is { } plan:
                        model.ObserveLiveProviderOutput();
                        if (ProviderTurnPlanProjection.Apply(activities, plan, DateTimeOffset.UtcNow.ToString("O")))
                        {
                            if (checklistPreview is { Candidate: null } transition && launch.Remote is null &&
                                carriesProvenExactAnchor && reportedSessionId is { } exact && exact == requestedNativeSessionId &&
                                sessionScope is { } checklistScope && inbound is null && delegatedTask is null &&
                                !submission.IsAgentWake && !submission.IsUnattendedSchedule && !externallyTriggeredSchedule &&
                                ClaudeChecklistLifecycle.Propose(thread.Turns, selection, checklistScope, exact, plan) is { } replacement)
                                transition.Show(replacement);
                            model.SetLiveActivities(activities);
                        }
                        break;
                    case ProviderStreamEventKind.CodexAsyncQuestion when evt.CodexAsyncQuestion is { } choice &&
                        selection.Driver == ProviderDriverKind.Codex && launch.Remote is null &&
                        inbound is null && delegatedTask is null && !submission.IsAgentWake && !submission.IsUnattendedSchedule &&
                        reportedSessionId == choice.NativeThreadId && reportedNativeTurn == choice.NativeTurnId &&
                        pendingCodexChoices.Count < 16 &&
                        !pendingCodexChoices.Any(previousChoice => previousChoice.NativeItemId == choice.NativeItemId):
                        pendingCodexChoices.Add(choice);
                        break;
                    case ProviderStreamEventKind.PermissionNotice when evt.CodexMcpStartup is { } mcpNotice:
                        activities.Add(new(Guid.NewGuid().ToString("N"), ActivityKind.Tool,
                            TimelineWorkText.Format("MCP 服务 {0} 启动失败", mcpNotice.Server),
                            mcpNotice.RequiresSignIn ? UiText.T("此 MCP 服务需要登录。") : "",
                            DateTimeOffset.UtcNow.ToString("O")));
                        model.SetLiveActivities(activities);
                        break;
                    case ProviderStreamEventKind.PermissionNotice:
                        activities.Add(new(Guid.NewGuid().ToString("N"), ActivityKind.Tool, UiText.T("运行权限"),
                            UiText.T(evt.Text), DateTimeOffset.UtcNow.ToString("O")));
                        model.SetLiveActivities(activities);
                        break;
                    case ProviderStreamEventKind.MuseSessionRecovered when usingMuseNative && museRecovery is not null:
                        if (!ProviderSessionCheckpoint.IsNativeSessionId(evt.Text) || evt.Text == requestedNativeSessionId ||
                            reportedSessionId is not null)
                            throw new InvalidOperationException("提供方返回了不同的原生会话，已中止本轮。");
                        requestedNativeSessionId = null;
                        carriesProvenExactAnchor = false;
                        reportedSessionId = sessionId = evt.Text;
                        previous = museRecoverySource;
                        handoffStrategy = ConversationContextHandoff.MuseMissingSessionRecovery;
                        contextTransferAttached = true;
                        model.SetExecution(model.Record.Execution! with
                        {
                            PreviousSelection = previous, Handoff = handoffStrategy, ContextTransferAttached = true
                        });
                        break;
                    case ProviderStreamEventKind.SessionIdentity:
                        // These drivers publish the session only after submitting this prompt.
                        // Other adapters may publish it before sending a prompt.
                        if (selection.Driver is ProviderDriverKind.Codex or ProviderDriverKind.Claude)
                            model.ApplyLiveStartupPhase("ready");
                        if (canResume)
                        {
                            if (requestedNativeSessionId is not null && evt.Text != requestedNativeSessionId)
                            {
                                carriesProvenExactAnchor = false;
                                reportedSessionId = sessionId = null;
                                throw new InvalidOperationException("提供方返回了不同的原生会话，已中止本轮。");
                            }
                            reportedSessionId = sessionId = ProviderSessionCheckpoint.IsNativeSessionId(evt.Text) ? evt.Text : null;
                            if (selection.Driver == ProviderDriverKind.Codex && reportedSessionId is not null &&
                                ProviderSessionCheckpoint.IsNativeSessionId(evt.NativeTurnId))
                                reportedNativeTurn = evt.NativeTurnId;
                        }
                        break;
                    case ProviderStreamEventKind.Subagent when evt.Subagent is { } child:
                        model.ObserveLiveProviderOutput("正在执行工具…");
                        _delegations.ApplyNative(id, turn.TurnId, child.Id, child.Title,
                            child.ProjectSelection(selection), ToDelegationState(child.Status), child.Detail,
                            child.IsStart, sessionId is null ? scope : $"{scope}:{sessionId}",
                            exactRestartNoticeRoute && sessionId is not null ? scope : null,
                            exactRestartNoticeRoute ? sessionId : null);
                        break;
                    case ProviderStreamEventKind.GeneratedImage when evt.Image is { } image && selection.Driver == ProviderDriverKind.Codex:
                        var snapshot = image.SavedPath is { } savedImage
                            ? await GeneratedImageStore.SnapshotCodexPngAsync(image.CodexHome, image.ThreadId, savedImage,
                                ComposerAttachmentRoot, token)
                            : image.InlineBase64 is { } encodedImage
                                ? await GeneratedImageStore.SnapshotInlinePngAsync(encodedImage, ComposerAttachmentRoot, token)
                                : null;
                        if (snapshot is { } generated && OwnsProviderRun(id, run) &&
                            !activities.Any(activity => activity.GeneratedImage == generated))
                        {
                            activities.Add(new(Guid.NewGuid().ToString("N"), ActivityKind.Tool, "生成图片", "", DateTimeOffset.UtcNow.ToString("O"),
                                Lifecycle: TurnActivityLifecycle.Completed, GeneratedImage: generated,
                                GeneratedImageSourceKey: image.SavedPath is { } original
                                    ? GeneratedImageMarkdown.PathIdentity(original) : null));
                            model.SetLiveActivities(activities);
                        }
                        break;
                    case ProviderStreamEventKind.NativeFollowUpReplyBoundary:
                        if (nativeFollowUpOwner is { AwaitingReceipt: true, ReplyBoundary: null } pendingFollowUp)
                            pendingFollowUp.ReplyBoundary = model.CaptureNativeFollowUpBoundary();
                        break;
                    case ProviderStreamEventKind.TextDelta:
                        if (selection.Driver == ProviderDriverKind.Claude && evt.StartsMessage &&
                            nativeFollowUpOwner?.PendingReceipt is { } steerReceipt)
                            await steerReceipt.Task;
                        if (!string.IsNullOrWhiteSpace(evt.Text))
                        {
                            model.ObserveLiveProviderOutput("正在回复…");
                            if (selection.Driver == ProviderDriverKind.OpenCode &&
                                _activeProviderExecutions.GetValueOrDefault(id) is
                                    { IsLocal: true, IsDirectComposerTurn: true, OpenCodeReplyObserved: false } observedExecution &&
                                OwnsProviderRun(id, run) && !token.IsCancellationRequested)
                            {
                                _activeProviderExecutions[id] = observedExecution with { OpenCodeReplyObserved = true };
                                NotifyQueueOnlyFollowUp();
                            }
                        }
                        if (evt.MessageId is { } messageId)
                            model.ApplyKeyedReply(messageId, evt.Text, evt.ReplacesMessage);
                        else if (evt.OwnedAssistantItemId is { } assistantItem && evt.NativeTurnId is { } assistantTurn &&
                            ownsAssistantProgressEvent)
                            model.AppendOwnedAssistantReply(evt.Text, evt.StartsMessage, assistantTurn, assistantItem);
                        else
                            model.AppendReply(evt.Text, evt.StartsMessage);
                        break;
                    case ProviderStreamEventKind.OwnedAssistantMessageCompleted:
                        if (evt.OwnedAssistantItemId is { } completedItem && evt.NativeTurnId is { } completedTurn &&
                            ownsAssistantProgressEvent)
                            model.CompleteOwnedAssistantReply(completedTurn, completedItem);
                        break;
                    case ProviderStreamEventKind.Completed:
                        if (selection.Driver == ProviderDriverKind.Codex && evt.CodexWatchReply is not null)
                            model.ObserveWatchReply(toolActivities, evt);
                        model.StopActivityClock();
                        model.SetLivePauseLabel("提供方已完成，正在收尾。");
                        _activeProviderExecutions.Remove(id);
                        RefreshProviderRuntimePicker(id);
                        SetSettlementLabel(id, "提供方已完成，正在收尾。停止只会取消后续工作。");
                        model.SetExecution(model.Record.Execution! with { ProviderCompletedAt = providerClock.ProviderCompletedAt });
                        if (model.StreamingText.Length == 0 && model.ProgressMessages.Count == 0) model.AppendReply(evt.Text);
                        break;
                    case ProviderStreamEventKind.ReasoningDelta:
                        if (!string.IsNullOrWhiteSpace(evt.Text)) model.ObserveLiveProviderOutput();
                        CaptureActivity(evt);
                        break;
                    case ProviderStreamEventKind.ToolCallStarted:
                    case ProviderStreamEventKind.ToolCallCompleted:
                        var recordedEventAt = DateTimeOffset.Now;
                        // Capture authority before the general timeline projection
                        // can merge incoming ChangedFiles onto an existing row.
                        var ownsTruncatedRecord = preparedWorkspace.Host is null && !request.IsDelegated &&
                            ownsRun && !token.IsCancellationRequested &&
                            (selection.Driver == ProviderDriverKind.Muse ||
                             selection.Driver == ProviderDriverKind.Codex && evt.IsOwnedCodexRecordedEdit) &&
                            evt is { Kind: ProviderStreamEventKind.ToolCallCompleted, Activity: ActivityKind.FileEdit,
                                ToolFailed: false, NativeFileChange: { } recordedChange, ChangedFiles: [var recordedPath] } &&
                            recordedChange.File == recordedPath &&
                            toolActivities.CanBindFirstFileCompletion(activities, evt.ActivityId, recordedPath);
                        CaptureActivity(evt, recordedEventAt,
                            evt.IsOwnedAssistantContinuationWork && ownsAssistantProgressEvent ? evt.NativeTurnId : null);
                        // This receipt has already passed the first, successful, exact native
                        // file-change ownership check. Refresh only the visible existing local
                        // tree for this direct run; never resolve the event's path label.
                        if (ownsTruncatedRecord && selection.Driver == ProviderDriverKind.Codex &&
                            launch.Remote is null && inbound is null && delegatedTask is null && !submission.IsAgentWake &&
                            submission.ScheduledPrompt is null && !providerClock.ProviderCompleted)
                            RefreshFilesAfterOwnedLocalEdit(id, thread.ProjectId, directory);
                        if (evt.CodexViewedImageIndex is not null && preparedWorkspace.Host is null && !request.IsDelegated &&
                            selection.Driver == ProviderDriverKind.Codex && ownsRun && !token.IsCancellationRequested)
                            model.ObserveViewedImage(toolActivities, evt, attachments, reportedNativeTurn);
                        if (preparedWorkspace.Host is null && selection.Driver is ProviderDriverKind.Muse or ProviderDriverKind.Codex)
                            model.ObserveOwnedRecordedEdit(toolActivities, evt, directory, ownsTruncatedRecord);
                        if (preparedWorkspace.Host is null && !request.IsDelegated &&
                            selection.Driver == ProviderDriverKind.Codex && ownsRun && !token.IsCancellationRequested)
                            model.ObservePendingRecordedEdit(toolActivities, evt, directory, id, recordedEventAt);
                        break;
                }
                RefreshSideConversationPresentation(id);
            }
            if (!providerClock.ProviderCompleted)
            {
                // This point is reached only after normal enumeration, never on an Error event
                // or a driver exception. Some drivers also end silently in response to Stop.
                providerStreamEndedEarly = !token.IsCancellationRequested && !_hostLifetime.IsCancellationRequested &&
                    queuedCodexStop?.Token.IsCancellationRequested != true;
                throw new InvalidOperationException(UiText.T("提供方未返回完成状态。"));
            }
        }
        catch (Exception ex) when (providerClock.IsCancelledTeardownAfterSuccess(ex, token))
        {
            // Confirmed success has already arrived; cancellation during stream
            // teardown does not turn it into an interrupted provider execution.
        }
        catch (UnattendedScheduleInteractionException error)
        {
            status = ThreadStatus.Failed;
            AppDiagnostics.Event("scheduled.worker_manual_interaction_required", error);
        }
        catch (Exception) when (!providerClock.ProviderCompleted && token.IsCancellationRequested)
        {
            status = _delegations.FindByChild(id)?.State == DelegatedTaskState.Cancelled
                ? ThreadStatus.Cancelled : ThreadStatus.Interrupted;

        }
        catch (ConfirmedCodexStopException)
        {
            status = ThreadStatus.Interrupted;
        }
        catch (TerminalUsageLimitException)
        {
            status = ThreadStatus.Failed;
            AppDiagnostics.Event("conversation.provider.usage_limit");
        }
        catch (OversizedProviderRequestException)
        {
            status = ThreadStatus.Failed;
            providerRequestTooLarge = true;
            AppDiagnostics.Event("conversation.provider.request_too_large");
        }
        catch (NativeResumeRefusedException error)
        {
            status = ThreadStatus.Failed;
            started = false;
            resumeRefusal = error.Refusal;
            onResumeRefused?.Invoke();
        }
        catch (ComposerAttachmentPreparationException error)
        {
            status = ThreadStatus.Failed;
            if (ActiveThread?.ThreadId == id)
                AttachmentFeedback = AttachmentSnapshotFeedback(error.Status, forSend: true) ?? "";
        }
        catch (Exception ex)
        {
            status = ThreadStatus.Failed;
            AppDiagnostics.Event(started ? "conversation.provider.failed" : "conversation.prepare.failed", ex);
        }
        finally
        {
            if (startupOwner is not null && _directStartupOwners.TryGetValue(id, out var direct) &&
                ReferenceEquals(direct.Startup, startupOwner))
                _directStartupOwners.Remove(id);
            if (startupOwner is not null && !OwnsProviderRun(id, run))
                await startupOwner.ReleaseUnsentAsync();
            if (queuedCodexStop is not null)
            {
                if (ReferenceEquals(_queuedCodexStops.GetValueOrDefault(id), queuedCodexStop))
                    _queuedCodexStops.Remove(id);
                queuedCodexStop.Dispose();
            }
            model.StopActivityClock();
            if (nativeFollowUpOwner is not null)
            {
                nativeFollowUpOwner.Register(null);
                NotifyNativeSteerAvailability(id);
                // The native receiver can acknowledge immediately before completion.
                // Let the UI publish that exact receipt before snapshotting the turn.
                if (nativeFollowUpOwner.PendingReceipt is { } receipt) await receipt.Task;
                if (ReferenceEquals(_nativeFollowUps.GetValueOrDefault(id), nativeFollowUpOwner))
                    _nativeFollowUps.Remove(id);
            }
            if (OwnsProviderRun(id, run))
            {
                if (status != ThreadStatus.Completed) model.StopLiveActivity();
                _preparingProviderExecutions.Remove(id);
                _activeProviderExecutions.Remove(id);
                RefreshProviderRuntimePicker(id);
                providerClock.BeginLocalSettlement();
                model.SetExecution(model.Record.Execution! with { LocalSettlementStartedAt = providerClock.LocalSettlementStartedAt });
                if (_pendingActions.Remove(id)) _delegations.ReportRunState(id, DelegatedTaskState.Running);
                var stoppingQuestion = _providerQuestions.GetValueOrDefault(id);
                var clearedQuestion = ClearProviderQuestion(id);
                FinishQuestionStopDraft(id, run, status, clearedQuestion ? stoppingQuestion : null);
                _delegations.InterruptNative(id, turn.TurnId);
                RefreshPendingAction();
            }
            else
                FinishQuestionStopDraft(id, run, status, clearedQuestion: null);
        }
        if (!OwnsProviderRun(id, run)) return ThreadStatus.Interrupted;
        if (explicitlyRequestedAcpCompact && resumeRefusal == ProviderResumeRefusal.AcpCompactUnsupported)
        {
            _turnModels.Remove(turn.TurnId);
            if (ActiveThread?.ThreadId == id)
            {
                ActiveTurns.Remove(model);
                AttachmentFeedback = UiText.T("目标 ACP 会话当前未确认可压缩。未发送命令。");
            }
            if (_engine.GetThread(id) is not { } durable) return ThreadStatus.Interrupted;
            ReplaceSidebarThread(durable);
            RefreshSideConversationPresentation(id);
            return durable.Status;
        }

        if (startupRefused)
        {
            onResumeRefused?.Invoke(); // Suppress queue or another model after a rejected native start.
            _turnModels.Remove(turn.TurnId);
            if (ActiveThread?.ThreadId == id)
            {
                ActiveTurns.Remove(model);
                if (ComposerContextId == id && _composerDraftVisit == startupComposerVisit &&
                    ComposerText.Length == 0 && Attachments.Count == 0 && ReplyDraft is null)
                {
                    ComposerText = submission.Text;
                    foreach (var attachment in submission.Attachments) Attachments.Add(attachment);
                    ReplyDraft = submission.ReplyTo;
                }
                AttachmentFeedback = UiText.T("此会话已有未结算的本机 Codex 启动请求。未发送提示；如不能确认旧请求状态，请使用新会话。");
            }
            if (_engine.GetThread(id) is not { } durable) return ThreadStatus.Interrupted;
            ReplaceSidebarThread(durable);
            RefreshSideConversationPresentation(id);
            return durable.Status;
        }
        if (manualResume is not null && resumeRefusal is ProviderResumeRefusal.CodexManualAuthorizationChanged or
            ProviderResumeRefusal.CodexManualNativeIdentityChanged or ProviderResumeRefusal.CodexManualNativeThreadInUse)
        {
            // The native load was refused before turn/start. Keep the last
            // confirmed durable turn as the retry anchor, not an unsent placeholder.
            _turnModels.Remove(turn.TurnId);
            if (ActiveThread?.ThreadId == id)
            {
                ActiveTurns.Remove(model);
                AttachmentFeedback = UiText.T(resumeRefusal switch
                {
                    ProviderResumeRefusal.CodexManualNativeIdentityChanged => "Codex 返回了不匹配的会话 ID，未发送消息。",
                    ProviderResumeRefusal.CodexManualNativeThreadInUse =>
                        "此会话正在另一个 Codex 客户端中使用。关闭另一客户端中的会话后可重试；未发送消息。",
                    _ => "原 Codex 会话的归属或权限已变更，未发送消息。"
                });
            }
            if (_engine.GetThread(id) is { } durable)
            {
                ReplaceSidebarThread(durable);
                if (ActiveThread?.ThreadId == id) RefreshPendingHandoffPresentation();
                RefreshSideConversationPresentation(id);
                return durable.Status;
            }
            return ThreadStatus.Interrupted;
        }

        if (submission.UsageLimitRecovery is { } abandoned && !recoveryPromptAcknowledged)
        {
            // A rejected or ambiguous native opening must not present a
            // confirmed sent message. A consumed claim remains consumed even
            // when the transport did not establish a delivery receipt.
            try { PersistentEngine?.TrySetUsageLimitAutoResume(abandoned, false, DateTimeOffset.UtcNow); }
            catch (Exception saveError) { AppDiagnostics.Event("conversation.usage_limit.revoke_failed", saveError); }
            _turnModels.Remove(turn.TurnId);
            if (ActiveThread?.ThreadId == id) ActiveTurns.Remove(model);
            if (_engine.GetThread(id) is { } durable)
            {
                ReplaceSidebarThread(durable);
                RefreshSideConversationPresentation(id);
                return durable.Status;
            }
            return ThreadStatus.Interrupted;
        }

        var retainedSession = resumeRefusal is not null ? null :
            ProviderHandoffPlanner.RetainExactSession(reportedSessionId, requestedNativeSessionId,
            carriesProvenExactAnchor, status);
        GitTurnCheckpoint? gitCheckpoint = null;
        if (status == ThreadStatus.Completed && providerClock.ProviderCompleted &&
            reportedSessionId is not null && retainedSession == reportedSessionId &&
            reportedNativeTurn is { } nativeTurn && gitCheckpointTarget is { } target)
        {
            gitCheckpoint = await CaptureSettledCheckpointAsync(target, id, turn.TurnId, nativeTurn);
            if (!OwnsProviderRun(id, run)) return ThreadStatus.Interrupted;
        }
        var confirmedRestartNotice = providerClock.ProviderCompleted && reportedSessionId is not null &&
            reportedSessionId == requestedNativeSessionId ? restartNoticeTasks : [];
        providerStreamEndedEarly &= status == ThreadStatus.Failed;
        var execution = new TurnExecutionInfo(selection, previous, handoffStrategy, sessionScope,
            retainedSession, status, submission.IsAgentWake, started,
            status == ThreadStatus.Completed && (deliveredTasks is not null || confirmedRestartNotice.Length > 0)
                ? (deliveredTasks ?? []).Concat(confirmedRestartNotice).Select(task => task.TaskId).Distinct().ToArray() : null,
            inbound?.RunId, inbound?.SenderThreadId, inbound?.SenderTitle, submission.FreshContextRequested || inbound?.FreshContext == true,
            providerClock.ProviderCompletedAt, providerClock.LocalSettlementStartedAt, ComposerQueueId: submission.ComposerQueueId,
            ContinuationScope: continuationScope, ContextTransferAttached: contextTransferAttached,
            SharedContinuation: sharedContinuation,
            NativeSteerMessages: model.Record.Execution?.NativeSteerMessages,
            ApplicationRunId: turn.TurnId, UserMessageAt: workStartedAt,
            UsageLimit: status == ThreadStatus.Failed ? usageLimit : null,
            UsageLimitAnchor: status == ThreadStatus.Failed && !token.IsCancellationRequested ? usageLimitAnchor : null,
            UsageLimitRecoveryOf: submission.UsageLimitRecovery?.SourceTurnId,
            ProviderRetry: providerRequestTooLarge || providerStreamEndedEarly ? null : model.Record.Execution?.ProviderRetry,
            NativeSessionConfirmed: retainedSession is not null,
            CodexUsage: model.Record.Execution?.CodexUsage, ClaudeUsage: model.Record.Execution?.ClaudeUsage, GitCheckpoint: gitCheckpoint,
            MuseCredentialProof: retainedSession is not null && status == ThreadStatus.Completed ? museCredentialProof : null)
        {
            ResumeRefusal = resumeRefusal,
            ProviderRequestTooLarge = providerRequestTooLarge,
            ProviderStreamEndedEarly = providerStreamEndedEarly,
            ClaudeUnreadGuideAtStop = status == ThreadStatus.Interrupted && !providerClock.ProviderCompleted &&
                !_hostLifetime.IsCancellationRequested ? nativeFollowUpOwner?.UnreadClaudeGuideAtStop : null,
            ClaudeTitleSync = status == ThreadStatus.Completed && observedClaudeTitle?.SessionId == retainedSession
                ? observedClaudeTitle : null,
            ScheduledPrompt = submission.ScheduledPrompt,
            CodexUserStoppedNativeTurnId = status == ThreadStatus.Interrupted && sessionScope is not null &&
                reportedSessionId is not null && retainedSession == reportedSessionId ? explicitlyStoppedCodexTurn : null,
            CodexAsyncQuestions = status == ThreadStatus.Completed && providerClock.ProviderCompleted &&
                sessionScope is not null && reportedSessionId is not null && retainedSession == reportedSessionId &&
                pendingCodexChoices.Count > 0 ? pendingCodexChoices.ToArray() : null,
            ClaudeContext = status == ThreadStatus.Completed && providerClock.ProviderCompleted &&
                sessionScope is not null && reportedSessionId is not null && retainedSession == reportedSessionId &&
                measuredClaudeContext?.NativeSessionId == reportedSessionId ? measuredClaudeContext : null,
            ClaudeContextCompaction = status == ThreadStatus.Completed && providerClock.ProviderCompleted &&
                sessionScope is not null && reportedSessionId is not null && retainedSession == reportedSessionId &&
                recordedClaudeCompaction?.NativeSessionId == reportedSessionId ? recordedClaudeCompaction : null
        };
        if (status == ThreadStatus.Completed && providerClock.ProviderCompleted && checklistPreview?.Candidate is { } pendingReplacement)
            execution = execution with { ClaudeChecklistReplaces = pendingReplacement };
        var workLog = model.FinishWorkLog(providerClock.StartedAt ?? workStartedAt, providerClock.DurationMilliseconds);
        var finalReply = workLog.FinalMarkdown;
        var transcript = string.Join("\n\n", workLog.ProgressMessages.Select(note => note.Markdown)
            .Append(finalReply).Where(text => text.Length > 0));
        ChatTurnRecord finished;
        Task<ChatTurnRecord>? settlementWrite = null;
        var didPersistSettlement = false;
        var completedAt = DateTimeOffset.UtcNow;
        try
        {
            SetSettlementLabel(id, status == ThreadStatus.Completed
                ? "正在保存回复。停止只会取消后续工作。"
                : "正在保存本轮记录。停止只会取消后续工作。");
            var savedActivities = activities.ToArray();
            // Once the provider finishes, user cancellation cannot abandon the
            // reply or separate it from the queue/delivery receipt transaction.
            settlementWrite = TurnSettlementWrite.PersistAsync(() =>
                startupOwner is { } owned ? owned.Settle(prompt, transcript,
                    selection, savedActivities, attachments, execution, workLog, submission.ReplyTo, submission.ReviewSnapshot) :
                submission.ReviewSnapshot is { } reviews && PersistentEngine is { } local
                    ? local.AppendReviewedTurn(id, prompt, transcript, selection, savedActivities,
                        attachments, execution, workLog, submission.ReplyTo, reviews) :
                _engine.AppendTurn(id, prompt, transcript, selection, savedActivities,
                    attachments: attachments, execution: execution, workLog: workLog, replyTo: submission.ReplyTo),
                providerConfirmed: providerClock.ProviderCompleted && status == ThreadStatus.Completed);
            _turnWrites[id] = settlementWrite;
            finished = await settlementWrite;
            didPersistSettlement = true;
            if (acpCompactIntent is { } completedCompact && status == ThreadStatus.Completed &&
                finished.Execution is { Status: ThreadStatus.Completed, NativeSessionConfirmed: true } settled &&
                settled.SessionId == requestedNativeSessionId && settled.ApplicationRunId == turn.TurnId)
                completedCompact.Settled = true;
        }
        catch (Exception ex)
        {
            status = ThreadStatus.Failed;
            model.MarkLocalSaveFailed();
            if (startupOwner?.IsDeliveryUnknown == true)
            {
                onResumeRefused?.Invoke(); // Never auto-chain a queue after ambiguous delivery.
                if (ActiveThread?.ThreadId == id)
                    AttachmentFeedback = UiText.T("无法确认 Codex 是否收到提示。未自动重发。");
            }
            AppDiagnostics.Event("conversation.settlement.failed", ex);
            finished = turn with
            {
                AssistantMarkdown = transcript,
                WorkLog = workLog,
                Activities = activities.ToArray(),
                Attachments = attachments,
                Execution = execution with { Status = status, SessionId = null, NativeSessionConfirmed = false, DeliveredTaskIds = null, UsageLimitAnchor = null, CodexAsyncQuestions = null, CodexUserStoppedNativeTurnId = null }
            };
        }
        finally
        {
            if (settlementWrite is not null && ReferenceEquals(_turnWrites.GetValueOrDefault(id), settlementWrite))
                _turnWrites.Remove(id);
            if (OwnsProviderRun(id, run))
                SetSettlementLabel(id, null);
        }
        if (!OwnsProviderRun(id, run)) return ThreadStatus.Interrupted;
        RecordBackgroundAnnouncementSettlement(id, turn.TurnId,
            didPersistSettlement && PersistentEngine is not null ? finished.Execution : null, completedAt);
        ForegroundThreadActivityRequested?.Invoke(this, id, turn.TurnId,
            didPersistSettlement && PersistentEngine is not null && !token.IsCancellationRequested &&
            providerClock.ProviderCompleted && finished.Execution is
                { Started: true, Status: ThreadStatus.Completed } ownedCompletion &&
            ownedCompletion.ApplicationRunId == turn.TurnId && !HasRunningAgentChildren(id));
        model.StopLiveActivity();
        checklistPreview?.Accept(finished.Execution is { Status: ThreadStatus.Completed } persisted
            ? persisted.ClaudeChecklistReplaces : null);
        model.Complete(finished);
        LoadSentReviews(id, finished, model);
        model.HistoricalAgents = HistoricalTurnAgents(id, finished);
        _turnModels.Remove(turn.TurnId);
        _turnModels[finished.TurnId] = model;
        if (finished.Execution is { Status: ThreadStatus.Completed } && providerClock.ProviderCompleted)
            NoteBackgroundCompletion(id);
        if (peerUnreadOwner is { } peerUnread && didPersistSettlement && !token.IsCancellationRequested &&
            providerClock.ProviderCompleted && OwnsProviderRun(id, run))
            NotePeerCompletionUnread(peerUnread, finished);
        if (Threads.FirstOrDefault(item => item.ThreadId == id) is { } latest)
            ReplaceSidebarThread(latest with
            {
                LastActivityAt = completedAt,
                Turns = latest.Turns.Select(item => item.TurnId == turn.TurnId ? finished : item).ToArray()
            });
        RefreshSideConversationPresentation(id);
        if (inbound is not null) _threadMailbox.SetStatus(inbound.RunId, status);
        return status;

        void CaptureActivity(ProviderStreamEvent evt, DateTimeOffset? observedAt = null, string? ownedAssistantContinuationTurn = null)
        {
            var timestamp = (observedAt ?? DateTimeOffset.Now).ToString("O");
            if (evt.Kind == ProviderStreamEventKind.ReasoningDelta)
            {
                if (ReasoningActivityProjection.Apply(activities, evt.MessageId ?? evt.ActivityId, evt.Text,
                        evt.ReplacesMessage, model.StreamingText.Length == 0, timestamp))
                    model.SetLiveActivities(activities);
                return;
            }

            // Only the Codex adapter's own correlated contextCompaction projection.
            // An arbitrary tool called context_compaction is still a normal tool.
            var compaction = selection.Driver == ProviderDriverKind.Codex &&
                evt is { Activity: ActivityKind.Tool, ToolName: "context_compaction", ToolDisplayName: "压缩上下文" } &&
                evt.ActivityId?.StartsWith("codex-compaction:", StringComparison.Ordinal) == true;
            if (!compaction) model.ObserveLiveProviderOutput("正在执行工具…");
            var kind = evt.Activity ?? ToolActivityProjection.Classify(evt.ToolName);
            var changedFiles = TimelineToolOutput.RetainChangedFiles(evt.ChangedFiles);
            // Display only: a specifically admitted local Codex start with an explicit
            // empty command owns a transient generic caption. The original title and
            // authoritative activity record are never changed, even on incomplete settlement.
            var previousCommand = toolActivities.RunningIndex(evt.ActivityId);
            var previousCommandless = previousCommand is { } previousIndex &&
                (uint)previousIndex < (uint)activities.Count && model.HasLiveCommandlessStart(activities[previousIndex]);
            var commandlessStart = model.IsLive && ownedAssistantContinuationTurn is { Length: > 0 } &&
                evt.NativeTurnId == ownedAssistantContinuationTurn &&
                reportedNativeTurn == ownedAssistantContinuationTurn && !string.IsNullOrWhiteSpace(reportedSessionId) &&
                evt is { IsOwnedCodexExplicitEmptyCommandStart: true, Kind: ProviderStreamEventKind.ToolCallStarted,
                    Activity: ActivityKind.Command, ToolName: "shell", ToolDisplayName: null, Text: "", ChangedFiles: null,
                    ActivityId: { Length: > 0 and <= 512 } commandId } &&
                !string.IsNullOrWhiteSpace(commandId) && !commandId.Any(char.IsControl) &&
                selection.Driver == ProviderDriverKind.Codex && thread.LocalSideChatParentId is null &&
                thread.ImportedConversation is null && thread.ImportedOmittedMessageCount == 0 &&
                !thread.IsBorrowedWorktree && inbound is null && delegatedTask is null &&
                !submission.IsAgentWake && !submission.IsUnattendedSchedule && !submission.IsWebhookSchedule &&
                submission.ScheduledPrompt is null && submission.ComposerQueueId is null &&
                submission.ParkedQueueEdit is null && !IsScheduledWorker &&
                toolActivities.CompletedIndex(commandId) is null &&
                (previousCommand is null || previousCommandless);
            var title = changedFiles?.FirstOrDefault() ??
                (kind == ActivityKind.Command && evt.Text.Length > 0 ? evt.Text : evt.ToolDisplayName ?? evt.ToolName ?? evt.Text);
            var detail = changedFiles is null &&
                (evt.Text == title || evt.ToolDisplayName is not null && evt.Text == evt.ToolName)
                ? "" : TimelineToolOutput.RetainTail(evt.Text) ?? "";
            var completed = evt.Kind == ProviderStreamEventKind.ToolCallCompleted;
            var incoming = new TurnActivityItem("tool:" + Guid.NewGuid().ToString("N"), kind,
                TimelineToolOutput.RetainTail(title, maxCharacters: 4096, maxLines: 50) ?? "", detail, timestamp,
                CommandOutput: TimelineToolOutput.RetainTail(evt.Detail), ChangedFiles: changedFiles,
                Lifecycle: !completed ? TurnActivityLifecycle.Running :
                    evt.ToolFailed ? TurnActivityLifecycle.Failed : TurnActivityLifecycle.Completed)
            {
                CommandExitCode = completed && kind == ActivityKind.Command ? evt.CommandExitCode : null,
                SearchDisplay = completed && !evt.ToolFailed && kind == ActivityKind.Search
                    ? evt.SearchDisplay : null,
            };
            // A contradictory/missing or terminal receipt retires the transient
            // display admission before publication, even if the authoritative merge does not change.
            var retiredCommandless = previousCommandless && !commandlessStart &&
                previousCommand is { } retiredIndex && model.RetireLiveCommandlessStart(activities[retiredIndex].Id);
            var previousCount = activities.Count;
            var changed = toolActivities.Apply(activities, incoming, evt.ActivityId, evt.ToolName, completed);
            if (!changed && !retiredCommandless) return;
            // The first local row ID survives duplicate starts and completion.
            // Explicit compact admission is live only; don't persist it in history.
            var explicitCompact = compaction && evt.IsOwnedExplicitCodexCompaction &&
                reportedNativeTurn is not null && evt.NativeTurnId == reportedNativeTurn &&
                requestedNativeSessionId is not null && reportedSessionId == requestedNativeSessionId;
            if (compaction && activities.Count > previousCount) model.RegisterLiveCompaction(incoming.Id, explicitCompact);
            if (commandlessStart && activities.Count > previousCount) model.RegisterLiveCommandlessStart(incoming.Id);
            model.SetLiveActivitiesWithOwnedContinuation(activities, ownedAssistantContinuationTurn);
            if (compaction) model.ResumeAfterCompactionEvent();
            if (explicitCompact && ActiveThread?.ThreadId == id) NotifyQueueOnlyFollowUp();
        }
    }

    private static ThreadRecord BoundSubmittedPermissions(ThreadRecord thread, RuntimeMode? runtime, InteractionMode? interaction) => thread with
    {
        RuntimeMode = runtime is { } ceiling && ceiling < thread.RuntimeMode ? ceiling : thread.RuntimeMode,
        InteractionMode = interaction == InteractionMode.Plan ? InteractionMode.Plan : thread.InteractionMode
    };

    private static string ProviderSessionScope(ProviderInstanceInfo provider, ProviderLaunch launch, string directory, string credentials)
    {
        // Model and effort can change inside a provider session. The instance, checkout and account configuration identify it.
        var configuration = JsonSerializer.Serialize(provider.Configuration, LiberCodeJsonContext.Default.ProviderConfiguration);
        var scope = string.Join('\0', new[] { provider.InstanceId, provider.Driver.ToString(), launch.Executable,
            launch.Remote?.Host ?? "", launch.Remote?.Directory ?? Path.GetFullPath(directory), configuration, credentials,
            launch.Environment.GetValueOrDefault("LIBERCODE_CURSOR_KEY", "") }
            .Concat(launch.Arguments));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
    }

    private static string? SharedProviderContinuationScope(ProviderInstanceInfo provider, ProviderLaunch launch,
        string directory, string credentials)
    {
        if (launch.Remote is not null || provider.Driver is not (ProviderDriverKind.Codex or ProviderDriverKind.Claude) ||
            provider.Configuration is not { HomePath.Length: > 0 } config ||
            config.LoginMethod is "managed" or "api-key" || credentials.Length > 0 ||
            config.ServerUrl.Length > 0 || config.CloudProject.Length > 0 || config.CloudRegion.Length > 0 ||
            config.CredentialProfileId.Length > 0 || launch.Arguments.Count > 0 ||
            !Path.IsPathFullyQualified(launch.Executable) || !File.Exists(launch.Executable))
            return null;
        var homeVariable = provider.Driver == ProviderDriverKind.Codex ? "CODEX_HOME" : "CLAUDE_CONFIG_DIR";
        var home = launch.Environment.GetValueOrDefault(homeVariable);
        // Do not treat environment- or API-routed credentials as evidence of a
        // shared native account, and never place raw secrets in the group key.
        string[] authVariables = provider.Driver == ProviderDriverKind.Codex
            ? ["OPENAI_API_KEY", "OPENAI_BASE_URL", "CODEX_API_KEY"]
            : ["ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "CLAUDE_CODE_OAUTH_TOKEN",
                "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY", "AWS_ACCESS_KEY_ID",
                "AWS_PROFILE", "AWS_WEB_IDENTITY_TOKEN_FILE", "GOOGLE_APPLICATION_CREDENTIALS"];
        if (authVariables.Any(key => !string.IsNullOrEmpty(launch.Environment.GetValueOrDefault(key) ??
            Environment.GetEnvironmentVariable(key))))
            return null;

        var configuration = JsonSerializer.Serialize(config with { HomePath = "" }, LiberCodeJsonContext.Default.ProviderConfiguration);
        return ProviderContinuationScope.LocalHome(provider.Driver, remote: false, home,
            Environment.MachineName + "/" + Environment.UserName, directory, [launch.Executable, configuration]);
    }

    private void SetLiveThreadStatus(string id, ThreadStatus status)
    {
        if (Threads.FirstOrDefault(item => item.ThreadId == id) is { } thread)
            ReplaceSidebarThread(thread with { Status = status });
    }

    private bool ShouldHoldQueueForLocalWorktree(ThreadRecord thread)
    {
        if (IsStaticPreview) return false;
        var target = CaptureThreadWorkspaceTarget(thread);
        if (target is not { Host: null, IsWorktree: true }) return false;
        if (target.Path is not { } path || !Directory.Exists(path)) return true;
        return _timelineWorkspace.TryGetValue(thread.ThreadId, out var observed) && observed.Target == target &&
            observed.Phase is ThreadWorkspacePhase.Restoring or ThreadWorkspacePhase.Setup or ThreadWorkspacePhase.RecoveryFailed;
    }

    private bool MatchesRequiredLocalCheckout(ThreadRecord thread, ModelSelection selection, string checkout,
        ProviderInstanceInfo? provider)
    {
        if (provider is null || provider.InstanceId != selection.InstanceId || provider.Driver != ProviderDriverKind.Codex ||
            !string.IsNullOrEmpty(provider.Configuration?.RemoteHost) || thread.RuntimeMode != RuntimeMode.ApprovalRequired ||
            thread.InteractionMode != InteractionMode.Default || PersistentEngine is not { } store || !Directory.Exists(checkout))
            return false;
        try
        {
            var config = ProjectConfiguration.Read(store.ReadSetting(ProjectConfiguration.SettingKey(thread.ProjectId)));
            return !config.Archived && string.IsNullOrEmpty(config.RemoteHost) && !config.IsProviderDisabled(selection.InstanceId) &&
                string.Equals(checkout, store.ReadSetting("project.location:" + thread.ProjectId), StringComparison.Ordinal);
        }
        catch (System.Data.Common.DbException) { return false; }
    }

    private void TryRunNextQueuedPrompt(string threadId, bool manualStart = false)
    {
        if (IsOrchestrationClosing || !manualStart && UsageLimitBlocksAutomaticWork(threadId) ||
            _archivedThreads.Contains(threadId) || _liveRuns.ContainsKey(threadId) || _simulatedRuns.ContainsKey(threadId) ||
            _pendingActions.ContainsKey(threadId) || _settlementLabels.ContainsKey(threadId) || _queueEdit?.ThreadId == threadId ||
            !_queues.TryGetValue(threadId, out var queue) ||
            Threads.FirstOrDefault(thread => thread.ThreadId == threadId) is not { } nextThread)
            return;

        while (!IsOrchestrationClosing && queue.FirstOrDefault() is { } prompt)
        {
            // A receipt is claimed before removing it from the visible queue and
            // before any external work. Started or cancelled receipts are not replayed.
            if (prompt.NeedsReview || prompt.NeedsContentReview) return;
            if (prompt.Submission.RequiredLocalCheckout is { } checkout && !MatchesRequiredLocalCheckout(nextThread,
                prompt.Selection, checkout, Providers.FirstOrDefault(provider =>
                    provider.Driver == prompt.Selection.Driver && provider.InstanceId == prompt.Selection.InstanceId)))
            {
                if (manualStart && ActiveThread?.ThreadId == threadId)
                    AttachmentFeedback = UiText.T("原本机检出目录或提供方已变化，未发送消息。");
                return;
            }
            if (IsProjectProviderDisabled(nextThread.ProjectId, prompt.Selection.InstanceId))
            {
                if (!prompt.RequiresManualStart)
                {
                    queue[0] = prompt with { RequiresManualStart = true };
                    NotifyQueue();
                }
                if (manualStart && ActiveThread?.ThreadId == threadId)
                    AttachmentFeedback = ProjectProviderDisabledFeedback(prompt.Selection.InstanceId);
                return;
            }
            if (prompt.RequiresManualStart && !manualStart) return;
            if (ShouldHoldQueueForLocalWorktree(nextThread))
            {
                if (manualStart && ActiveThread?.ThreadId == threadId)
                    AttachmentFeedback = UiText.T("请先重试工作树设置。排队消息已保留，未发送。");
                return;
            }
            var canDispatch = TryClaimComposerQueueItem(threadId, prompt, out var deferred, out var claimedByAnotherWindow, out var modelChanged);
            if (deferred) return;
            if (canDispatch && prompt.Submission.ThreadDelivery is { } delivery)
                canDispatch = _threadMailbox.TryStart(delivery.RunId);
            var parkedEdit = canDispatch && !claimedByAnotherWindow && prompt.Submission.ThreadDelivery is null
                ? TakeParkedQueuedEditForDispatch(threadId, prompt) : null;
            queue.RemoveAt(0);
            NotifyQueue();
            NotifySideQueuedFollowUps(threadId);
            // The winning window may already be sending this turn. Do not
            // advance to the next queued turn on this competing window.
            if (claimedByAnotherWindow)
            {
                if (ActiveThread?.ThreadId == threadId)
                    AttachmentFeedback = UiText.T("另一窗口已领取该会话的排队消息，本窗口不会重复发送。");
                return;
            }
            if (!canDispatch)
            {
                manualStart = false;
                continue;
            }

            if (modelChanged is not null)
            {
                _pendingPickerSelections.Remove(threadId);
                nextThread = nextThread with { Selection = modelChanged.Selection };
                ReplaceSidebarThread(nextThread);
            }

            // A synchronous UI notification can start shutdown after an
            // earlier claim. Keep the durable receipt for review, never begin
            // a provider run once the owner has entered shutdown.
            if (IsOrchestrationClosing) return;
            if (IsStaticPreview)
                _ = PlayPreviewTurnAsync(nextThread, prompt.Submission, prompt.Selection);
            else
                _ = RunProviderTurnsAsync(nextThread, prompt.Submission with { ParkedQueueEdit = parkedEdit }, [prompt.Selection]);
            return;
        }
    }

    [RelayCommand]
    private void StopPreviewTurn(ComposerStopTarget? target)
    {
        if (target is null || !TryLatchComposerStop(target, out var run)) return;
        var threadId = target.ThreadId;
        CaptureQuestionStopDraft(threadId, run);
        if (_nativeFollowUps.GetValueOrDefault(threadId) is { } followUp && ReferenceEquals(followUp.Run, run))
            followUp.UnreadClaudeGuideAtStop = followUp.Registration?.TakeClaudeUnreadGuideOnExplicitStop?.Invoke();
        if (_directStartupOwners.TryGetValue(threadId, out var startup) && ReferenceEquals(startup.Run, run))
            startup.Startup.Stop();
        _restartAfterSteer.Remove(threadId);
        // If a provider already finished, cancelling only suppresses subsequent
        // work; the write path retains its authoritative terminal reply.
        var softStop = !IsStaticPreview && _queuedCodexStops.GetValueOrDefault(threadId) is { } queued &&
            ReferenceEquals(queued.Owner, run) && queued.Request();
        if (!softStop)
        {
            var failures = BackgroundCancellation.Request(run);
            if (failures != 0) AppDiagnostics.Event("conversation.stop.cancel-callback-faults", value: failures);
        }
        if (!IsStaticPreview && !_turnWrites.ContainsKey(threadId))
            _delegations.CancelChildren(threadId);
        NotifyComposerStopPresentation(threadId);
    }
}
