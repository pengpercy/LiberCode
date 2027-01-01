using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Mcp;
using LiberCode.Core.Lifecycle;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed record AgentRunRow(DelegatedTaskRecord Task, PendingPreviewAction? Approval)
{
    public string Status => UiText.T(Approval is not null ? "需要审批" : Task.State switch
    {
        DelegatedTaskState.Starting => "正在启动", DelegatedTaskState.Running => "运行中",
        DelegatedTaskState.Waiting => "等待处理", DelegatedTaskState.Completed => "已完成",
        DelegatedTaskState.Failed => "失败", DelegatedTaskState.Cancelled => "已取消", _ => "已中断"
    });
    public bool CanStop => Task.IsActive && !Task.IsNative;
    public bool IsActive => Task.IsActive;
}

public sealed class HistoricalAgentCard(AgentRunRow row) : ObservableObject
{
    public AgentRunRow Row { get; private set; } = row;
    public string Title => Row.Task.Title;
    public string Status => Row.Status;

    internal void Complete(DelegatedTaskRecord task)
    {
        var previous = Row.Task;
        if (!previous.IsActive || previous.IsNative || task.IsNative || task.State != DelegatedTaskState.Completed ||
            previous.TaskId != task.TaskId || previous.ParentThreadId != task.ParentThreadId ||
            previous.ParentRunId != task.ParentRunId || previous.ChildThreadId != task.ChildThreadId)
            return;

        Row = Row with { Task = task };
        if (previous.Title != task.Title) OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Status));
    }
}

public sealed partial class MainWindowViewModel
{
    private const int AgentInitialCount = 6;
    private const int AgentPageCount = 12;
    private int _activeAgentLimit = AgentInitialCount;
    private int _previousAgentLimit = AgentInitialCount;

    private readonly DelegationCoordinator _delegations;
    private readonly HashSet<string> _wakingParents = [];
    private readonly HashSet<string> _restartAfterSteer = [];
    private readonly CancellationTokenSource _hostLifetime = new();
    private int _closingOrchestration;
    private bool IsOrchestrationClosing => Volatile.Read(ref _closingOrchestration) != 0;
    private string? _viewedAgentId;

    public ObservableCollection<AgentRunRow> ActiveAgentRuns { get; } = [];
    public ObservableCollection<AgentRunRow> FinishedAgentRuns { get; } = [];
    public ObservableCollection<AgentRunRow> VisibleActiveAgentRuns { get; } = [];
    public ObservableCollection<AgentRunRow> VisibleFinishedAgentRuns { get; } = [];
    public int PreviousAgentCount => FinishedAgentRuns.Count;
    private int HiddenActiveAgentCount => ActiveAgentRuns.Count - VisibleActiveAgentRuns.Count;
    private int HiddenPreviousAgentCount => PreviousAgentCount - VisibleFinishedAgentRuns.Count;
    public bool CanShowMoreActiveAgents => HiddenActiveAgentCount > 0;
    public bool CanShowMorePreviousAgents => HiddenPreviousAgentCount > 0;
    public string ActiveAgentsMoreLabel => ShowMoreLabel(HiddenActiveAgentCount, AgentPageCount);
    public string PreviousAgentsMoreLabel => ShowMoreLabel(HiddenPreviousAgentCount, AgentPageCount);
    public bool HasPreviousAgents => PreviousAgentCount > 0;
    public bool HasParentAgent => ActiveThread is { } thread && _delegations.FindByChild(thread.ThreadId) is not null;
    public bool HasAgentLineage => HasPreviousAgents || HasParentAgent || ActiveAgentRuns.Count > 0;
    public bool IsViewingNativeAgent => _viewedAgentId is { } id && _delegations.GetTask(id)?.IsNative == true;
    public bool IsSideReplyAvailable => TryGetSideReplyScope(out _, out _);
    public bool HasSideApproval => SideApproval is not null;
    public PendingPreviewAction? SideApproval
    {
        get
        {
            if (IsStaticPreview || IsViewingNativeAgent || CurrentSideThread is not { } thread) return null;
            var owner = ComposerStopOwner(thread.ThreadId);
            if (owner is null || owner.IsCancellationRequested ||
                !_pendingActions.TryGetValue(thread.ThreadId, out var pending)) return null;
            return _delegations.FindByChild(thread.ThreadId) is { } task
                ? ProjectChildApproval(task) : pending;
        }
    }

    private PendingPreviewAction? ProjectChildApproval(DelegatedTaskRecord task)
    {
        if (task.ChildThreadId is not { } childId ||
            !_pendingActions.TryGetValue(childId, out var pending)) return null;
        return ChildConversationState.CanProjectApproval(task, childId, pending.Approval?.Id,
            _liveRuns.GetValueOrDefault(childId) is { IsCancellationRequested: false }) ? pending : null;
    }

    private ThreadRecord? SideAgentParent => _viewedAgentId is { } id && _delegations.GetTask(id) is { } task &&
        SideThread?.ThreadId == (task.IsNative ? task.TaskId : task.ChildThreadId) && task.ParentThreadId != ActiveThread?.ThreadId
            ? Threads.FirstOrDefault(thread => thread.ThreadId == task.ParentThreadId) : null;
    public bool HasSideAgentParent => SideAgentParent is not null;

    internal void CloseOrchestration()
    {
        // Close admission before either lifetime invokes synchronous
        // callbacks, which can reenter this owner or try to resume work.
        if (Interlocked.Exchange(ref _closingOrchestration, 1) != 0) return;
        OnPropertyChanged(nameof(IsAssistantProgressHostOpen));
        _canceledQuestionDraftRecoveries.Clear();
        CancelFileTreeReload();
        CancelFileTreeDecoration();
        ClearVoiceRetry();
        Settings.ProvidersChanged -= OnComposerProvidersChanged;
        Settings.StopProviderBackgroundRefresh();
        StopLocalAutoSettle();
        _threadSnoozeTimer?.Stop();
        DismissBulkSnooze();
        SetSidebarUnpinClaim(null);
        SetSidebarBulkUnpin(null);
        _usageLimitTimer?.Stop();
        FlushDeferredPickerSelections();
        FlushComposerTextDraft();
        FlushNewThreadDraft();
        _delegations.TaskChanged -= AgentTaskChanged;
        CancelSidebarSearch();
        CloseThreadFind();
        StopInspectorWriteAccessWatch();
        StopInspectorExternalTextWatch();
        StopInspectorDocxWatch();
        InspectorDocxMedia = null;
        ResetInspectorSqlite();
        ResetInspectorArchiveRasterScope();
        ResetInspectorSvg();
        ResetInspectorNotebook();
        ResetInspectorOdt();
        ResetInspectorEpub();
        ResetInspectorDelimitedGrid();
        DetailsLinkedPullRequestLabel = "";
        ResetSideQueuedFollowUps();
        ResetObservedInspectorSource();
        var hostFailures = BackgroundCancellation.Request(_hostLifetime);
        _providerSetup.CloseCodexSkillsAppServer();
        _providerRouter.Dispose();
        WaitForStartedTurnWrites();
        var providerFailures = Settings.ProviderRefreshCancellationFailureCount;
        if (providerFailures > 0)
            AppDiagnostics.Event("desktop.provider-refresh.cancel-callback-faults", value: providerFailures);
        if (hostFailures > 0)
            AppDiagnostics.Event("desktop.host.cancel-callback-faults", value: hostFailures);
        _delegations.Dispose();
    }

    private ProviderOrchestrator? CreateOrchestrator(ThreadRecord thread, string runId, ModelSelection selection,
        string directory, ProviderLaunch launch, CancellationToken ct, out OrchestratorPipe? pipe)
    {
        pipe = null;
        if (IsStaticPreview || launch.Remote is not null || Environment.ProcessPath is not { } executable)
            return null;
        var supportsMcp = selection.Driver is ProviderDriverKind.Codex or ProviderDriverKind.Claude or
            ProviderDriverKind.Antigravity or ProviderDriverKind.AcpRegistry ||
            selection.Driver == ProviderDriverKind.Cursor && Providers.FirstOrDefault(provider =>
                provider.InstanceId == selection.InstanceId)?.Configuration?.LoginMethod == "sdk";
        if (!supportsMcp) return null;
        var scope = new OrchestratorScope(thread with { Selection = selection }, runId, directory);
        var server = new OrchestratorMcpServer(_engine, _delegations, () => Providers, scope,
            CreateThreadCommunication(scope), modelFavorites: _favorites.ToArray());
        pipe = new OrchestratorPipe(server, ct);
        var arguments = new List<string>();
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            arguments.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
        arguments.AddRange(["--mcp-bridge", pipe.Name]);
        return new(executable, arguments.ToArray());
    }

    private async Task<DelegationResult> ExecuteDelegatedAsync(DelegationExecution execution, CancellationToken ct) =>
        await Dispatcher.UIThread.InvokeAsync(() => RunDelegatedOnUiAsync(execution, ct));

    private async Task<DelegationResult> RunDelegatedOnUiAsync(DelegationExecution execution, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_hostLifetime.IsCancellationRequested) return new(DelegatedTaskState.Interrupted, null);
        var thread = execution.Thread;
        if (!Threads.Any(item => item.ThreadId == thread.ThreadId)) Threads.Insert(0, thread);
        using var run = CancellationTokenSource.CreateLinkedTokenSource(ct, _hostLifetime.Token);
        var id = thread.ThreadId;
        _liveRuns.Add(id, run);
        NotifyComposerStopPresentation(id);
        ThreadStatus result = ThreadStatus.Failed;
        try
        {
            var submission = new ComposerSubmission(execution.Prompt, [], thread.Selection.InstanceId, []);
            result = await RunProviderTurnAsync(thread, submission, thread.Selection, run);
            while (OwnsProviderRun(id, run) && result == ThreadStatus.Completed && !run.IsCancellationRequested)
            {
                var pending = PendingAgentResults(id);
                if (pending.Length > 0)
                {
                    var current = BoundSubmittedPermissions(Threads.FirstOrDefault(item => item.ThreadId == id) ?? thread,
                        thread.RuntimeMode, thread.InteractionMode);
                    var wake = BuildAgentWake(current.Selection, pending);
                    result = await RunProviderTurnAsync(current, wake, current.Selection, run, pending);
                    if (OwnsProviderRun(id, run) && result == ThreadStatus.Completed)
                        foreach (var task in pending) _delegations.MarkWakeDelivered(task.TaskId);
                    continue;
                }
                if (!HasRunningAgentChildren(id)) break;
                SetLiveThreadStatus(id, ThreadStatus.Waiting);
                _delegations.ReportRunState(id, DelegatedTaskState.Waiting);
                await _delegations.AwaitChildUpdateAsync(id, run.Token);
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { result = ThreadStatus.Interrupted; }
        finally
        {
            if (OwnsProviderRun(id, run))
            {
                _liveRuns.Remove(id);
                CompleteComposerStop(id, run);
                if (result != ThreadStatus.Completed || run.IsCancellationRequested) _delegations.CancelChildren(id);
                SetLiveThreadStatus(id, result);
            }
            else result = ThreadStatus.Interrupted;
        }
        var summary = _liveRuns.ContainsKey(id) ? null :
            Threads.FirstOrDefault(item => item.ThreadId == id)?.Turns.LastOrDefault()?.AssistantMarkdown;
        return new(ToDelegationState(result), summary);
    }

    private static DelegatedTaskState ToDelegationState(ThreadStatus state) => state switch
    {
        ThreadStatus.Completed => DelegatedTaskState.Completed, ThreadStatus.Failed => DelegatedTaskState.Failed,
        ThreadStatus.Cancelled => DelegatedTaskState.Cancelled, ThreadStatus.Interrupted => DelegatedTaskState.Interrupted,
        ThreadStatus.Preparing or ThreadStatus.Starting or ThreadStatus.Queued => DelegatedTaskState.Starting,
        ThreadStatus.Waiting => DelegatedTaskState.Waiting, _ => DelegatedTaskState.Running
    };

    private bool HasRunningAgentChildren(string id) => _delegations.ListByParent(id).Any(task => !task.IsNative && task.IsActive);

    private void AgentTaskChanged(DelegatedTaskRecord changed)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_hostLifetime.IsCancellationRequested) return;
            var current = _delegations.GetTask(changed.TaskId);
            var task = current ?? changed;
            if (task.ChildThreadId is { } childId && _engine.GetThread(childId) is { } child)
            {
                if (current is not null && current.ParentThreadId == changed.ParentThreadId &&
                    current.ParentRunId == changed.ParentRunId && current.ChildThreadId == changed.ChildThreadId)
                    CompleteHistoricalAgentCard(current, child);
                var projected = Threads.FirstOrDefault(item => item.ThreadId == childId);
                if (projected is null) Threads.Insert(0, child);
                if (ChildConversationState.CanProjectTerminal(task, childId, projected?.LastActivityAt ?? child.LastActivityAt,
                        _liveRuns.ContainsKey(childId)))
                {
                    if (projected is not null)
                        SetLiveThreadStatus(childId, task.State switch
                        {
                            DelegatedTaskState.Completed => ThreadStatus.Completed, DelegatedTaskState.Cancelled => ThreadStatus.Cancelled,
                            DelegatedTaskState.Failed => ThreadStatus.Failed, _ => ThreadStatus.Interrupted
                        });
                    if (task.State == DelegatedTaskState.Completed || _restartAfterSteer.Remove(childId))
                        TryRunNextQueuedPrompt(childId);
                }
            }
            RefreshAgentRuns();
            UpdateThreadRows(); // The child's exact pending request can change the parent's display phase.
            if (_viewedAgentId == task.TaskId && task.IsNative) SideThread = NativeAgentThread(task);
            if (!task.IsActive && !task.IsNative && !_liveRuns.ContainsKey(task.ParentThreadId))
                ContinueAfterAgentUpdate(task.ParentThreadId);
        });
    }

    private void CompleteHistoricalAgentCard(DelegatedTaskRecord task, ThreadRecord child)
    {
        if (IsImportedPreview || task is not { IsNative: false, State: DelegatedTaskState.Completed,
                ParentRunId: { Length: > 0 } run, ChildThreadId: { Length: > 0 } childId } ||
            child.ThreadId != childId || childId == task.ParentThreadId || child.ImportedConversation is not null ||
            Threads.FirstOrDefault(thread => thread.ThreadId == task.ParentThreadId) is not { } parent ||
            parent.ProjectId != child.ProjectId || parent.ImportedConversation is not null ||
            !Projects.Any(project => project.Id == parent.ProjectId && !project.IsRemote) ||
            parent.Turns.LastOrDefault(record => !record.IsInherited &&
                record.Execution is { Status: ThreadStatus.Completed } execution &&
                execution.ApplicationRunId == run) is not { } settled ||
            !_turnModels.TryGetValue(settled.TurnId, out var model) || model.IsLive || model.Record.IsInherited ||
            model.Record.Execution is not { Status: ThreadStatus.Completed } mountedExecution ||
            mountedExecution.ApplicationRunId != run)
            return;

        // An already-rendered card (including one cached while its parent is out of sight)
        // keeps its container, focus and order. Other parents/runs are not reprojected.
        model.HistoricalAgents.FirstOrDefault(card => card.Row.Task.TaskId == task.TaskId)?.Complete(task);
    }

    private DelegatedTaskRecord[] PendingAgentResults(string parent)
    {
        var pending = _delegations.ListByParent(parent)
            .Where(task => !task.IsActive && !task.InterruptedByHostExit && task.WakeParent && !task.WakeDelivered).ToArray();
        if (pending.Length == 0) return [];
        // The delivery receipt is committed with the reply so a crash between the two writes cannot replay it.
        var delivered = _engine.GetThread(parent)?.Turns
            .SelectMany(turn => turn.Execution?.DeliveredTaskIds ?? []).ToHashSet() ?? [];
        foreach (var task in pending.Where(task => delivered.Contains(task.TaskId)))
            _delegations.MarkWakeDelivered(task.TaskId);
        return pending.Where(task => !delivered.Contains(task.TaskId)).ToArray();
    }

    private static ComposerSubmission BuildAgentWake(ModelSelection selection, IReadOnlyList<DelegatedTaskRecord> tasks)
    {
        var text = string.Join("\n\n", tasks.Select(task =>
        {
            var summary = task.Summary ?? "No summary was returned.";
            return $"Task {task.TaskId} ({task.Title}) — {task.State}:\n{(summary.Length <= 6000 ? summary : summary[..6000] + "…")}";
        }));
        return new("The delegated agents reported these outcomes. Continue the user's task using their results.\n\n" + text,
            [], selection.InstanceId, [], IsAgentWake: true);
    }

    private void ContinueAfterAgentUpdate(string parentId)
    {
        if (_hostLifetime.IsCancellationRequested || UsageLimitBlocksAutomaticWork(parentId) ||
            _liveRuns.ContainsKey(parentId) || _wakingParents.Contains(parentId) ||
            Threads.FirstOrDefault(item => item.ThreadId == parentId) is not { } parent || _archivedThreads.Contains(parentId)) return;
        var pending = PendingAgentResults(parentId);
        if (pending.Length > 0)
        {
            var selection = parent.Turns.LastOrDefault(turn => turn.Execution?.Started == true)?.Execution?.Selection
                ?? parent.Selection;
            if (Providers.Any(item => item.InstanceId == selection.InstanceId))
                _ = WakeParentAsync(parent, pending, selection);
            else
            {
                SetLiveThreadStatus(parentId, ThreadStatus.Completed);
                TryRunNextQueuedPrompt(parentId);
            }
            return;
        }
        if (HasRunningAgentChildren(parentId))
        {
            SetLiveThreadStatus(parentId, ThreadStatus.Waiting);
            return;
        }
        if (parent.Status == ThreadStatus.Waiting) SetLiveThreadStatus(parentId, ThreadStatus.Completed);
        TryRunNextQueuedPrompt(parentId);
    }

    private async Task WakeParentAsync(ThreadRecord parent, DelegatedTaskRecord[] tasks, ModelSelection selection)
    {
        _wakingParents.Add(parent.ThreadId);
        ThreadStatus status;
        try
        {
            status = await RunProviderTurnsAsync(parent, BuildAgentWake(selection, tasks), [selection], tasks);
        }
        finally { _wakingParents.Remove(parent.ThreadId); }
        // A failed wake stays available in the task history and may retry on the next user turn.
        if (status == ThreadStatus.Completed) ContinueAfterAgentUpdate(parent.ThreadId);
        else if (status == ThreadStatus.Failed && !HasRunningAgentChildren(parent.ThreadId))
            TryRunNextQueuedPrompt(parent.ThreadId);
    }

    private void RefreshAgentRuns(bool refreshLabels = false)
    {
        var threadId = ActiveThread?.ThreadId;
        // The coordinator retains native attempts as history. They are not
        // background work unless the exact live turn still owns the readout.
        var liveTurnId = threadId is not null && _liveRuns.GetValueOrDefault(threadId) is { IsCancellationRequested: false }
            ? Threads.FirstOrDefault(thread => thread.ThreadId == threadId)?.Turns.LastOrDefault()?.TurnId : null;
        var liveSelection = liveTurnId is not null && _turnModels.GetValueOrDefault(liveTurnId) is
            { IsLive: true, Record.Execution: { Started: true } liveExecution } ? liveExecution.Selection : null;
        var projected = threadId is null ? [] : _delegations.ListByParent(threadId)
            .Select(task => new AgentRunRow(task, ProjectChildApproval(task))).ToArray();
        SyncVisibleRows(ActiveAgentRuns, projected.Where(row => row.IsActive && (!row.Task.IsNative ||
            ChildConversationState.CanProjectNativeActivity(row.Task, threadId!, liveTurnId, liveSelection))));
        SyncVisibleRows(FinishedAgentRuns, projected.Where(row => !row.IsActive));
        RefreshVisibleAgentRuns(refreshLabels);
        OnPropertyChanged(nameof(HasParentAgent));
        OnPropertyChanged(nameof(HasSideAgentParent));
        OnPropertyChanged(nameof(HasSideApproval));
        OnPropertyChanged(nameof(SideApproval));
    }

    private void ResetAgentPages()
    {
        _activeAgentLimit = _previousAgentLimit = AgentInitialCount;
        IsPreviousAgentsOpen = false;
    }

    internal void ShowMoreAgents(bool previous)
    {
        if (previous)
        {
            if (!CanShowMorePreviousAgents) return;
            _previousAgentLimit += AgentPageCount;
        }
        else
        {
            if (!CanShowMoreActiveAgents) return;
            _activeAgentLimit += AgentPageCount;
        }
        RefreshVisibleAgentRuns();
    }

    internal void RefreshVisibleAgentRuns(bool refreshLabels = false)
    {
        SyncVisibleRows(VisibleActiveAgentRuns, ActiveAgentRuns.Take(_activeAgentLimit), refreshLabels);
        SyncVisibleRows(VisibleFinishedAgentRuns, FinishedAgentRuns.Take(_previousAgentLimit), refreshLabels);
        OnPropertyChanged(nameof(PreviousAgentCount));
        OnPropertyChanged(nameof(HasPreviousAgents));
        OnPropertyChanged(nameof(HasAgentLineage));
        OnPropertyChanged(nameof(CanShowMoreActiveAgents));
        OnPropertyChanged(nameof(CanShowMorePreviousAgents));
        OnPropertyChanged(nameof(ActiveAgentsMoreLabel));
        OnPropertyChanged(nameof(PreviousAgentsMoreLabel));
    }

    [RelayCommand]
    private void StopAgentRun(AgentRunRow row)
    {
        if (FindCurrentAgentRow(row) is { IsActive: true, IsNative: false } task)
            _delegations.Cancel(task.TaskId);
    }

    private DelegatedTaskRecord? FindCurrentAgentRow(AgentRunRow row) =>
        _delegations.GetTask(row.Task.TaskId) is { } task &&
        task.ParentThreadId == row.Task.ParentThreadId && task.ParentThreadId == ActiveThread?.ThreadId &&
        task.ParentRunId == row.Task.ParentRunId && task.ChildThreadId == row.Task.ChildThreadId &&
        task.IsNative == row.Task.IsNative ? task : null;

    [RelayCommand]
    private void OpenSideAgentParent()
    {
        if (SideAgentParent is { } parent) SelectThread(parent);
    }

    [RelayCommand]
    private void OpenParentAgent()
    {
        if (ActiveThread is { } thread && _delegations.FindByChild(thread.ThreadId) is { } task &&
            Threads.FirstOrDefault(item => item.ThreadId == task.ParentThreadId) is { } parent)
            SelectThread(parent);
    }

    [RelayCommand]
    private void OpenPreviewSideThreadInMain()
    {
        if (IsImportedPreview && SideThread is { } thread && _engine.GetThread(thread.ThreadId) is not null)
            SelectThread(thread);
    }

    public bool CanOpenPreviewSideThread => IsImportedPreview && SideThread is { } thread &&
        thread.ThreadId != ActiveThread?.ThreadId && _delegations.FindByChild(thread.ThreadId) is not null;

    internal Task<bool> OpenHistoricalChildInMainAsync(AgentRunRow row)
    {
        var child = CurrentChild();
        return child is null ? Task.FromResult(false) : SelectThreadAfterDraftAsync(child, fromSidebar: false,
            stillAvailable: () => CurrentChild()?.ThreadId == child.ThreadId);

        ThreadRecord? CurrentChild()
        {
            if (FindCurrentAgentRow(row) is not { IsNative: false, IsActive: false, ChildThreadId: { } childId } task ||
                ActiveThread is not { } parent || _archivedThreads.Contains(childId) ||
                !Projects.Any(project => project.Id == parent.ProjectId && !project.IsRemote && !project.IsArchived))
                return null;

            return Threads.FirstOrDefault(child => child.ThreadId == childId && child.ProjectId == parent.ProjectId &&
                child.ImportedConversation is null && child.ThreadId != task.ParentThreadId);
        }
    }

    internal void OpenAgentRun(AgentRunRow row, bool inMainPane)
    {
        if (FindCurrentAgentRow(row) is not { } task) return;
        var thread = task.IsNative ? NativeAgentThread(task) : Threads.FirstOrDefault(item => item.ThreadId == task.ChildThreadId);
        if (thread is null) return;
        if (inMainPane && !task.IsNative)
        {
            SelectThread(thread);
            return;
        }
        OpenRelatedThread(thread);
        _viewedAgentId = task.TaskId;
        OnPropertyChanged(nameof(IsViewingNativeAgent));
        RefreshSideConversationPresentation();
        OnPropertyChanged(nameof(HasSideAgentParent));
    }

    private void ClearViewedAgent()
    {
        _viewedAgentId = null;
        OnPropertyChanged(nameof(IsViewingNativeAgent));
        RefreshSideConversationPresentation();
        OnPropertyChanged(nameof(HasSideAgentParent));
    }

    private ThreadRecord? NativeAgentThread(DelegatedTaskRecord task)
    {
        var parent = Threads.FirstOrDefault(thread => thread.ThreadId == task.ParentThreadId);
        if (parent is null) return null;
        var turn = new ChatTurnRecord(task.TaskId, "", task.Summary ?? "", task.Selection.Driver.ToString(),
            task.Selection.ModelId, "", task.CreatedAt.ToLocalTime().ToString("HH:mm"), [], []);
        var status = task.State switch
        {
            DelegatedTaskState.Starting => ThreadStatus.Starting, DelegatedTaskState.Running => ThreadStatus.Running,
            DelegatedTaskState.Waiting => ThreadStatus.Waiting, DelegatedTaskState.Completed => ThreadStatus.Completed,
            DelegatedTaskState.Failed => ThreadStatus.Failed, DelegatedTaskState.Cancelled => ThreadStatus.Cancelled,
            _ => ThreadStatus.Interrupted
        };
        return parent with { ThreadId = task.TaskId, Title = task.Title, Selection = task.Selection, Status = status, Turns = [turn] };
    }
}
