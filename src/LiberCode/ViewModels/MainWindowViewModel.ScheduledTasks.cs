using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Automation;
using LiberCode.Core.Diagnostics;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Helpers;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private Task<ScheduledTaskService>? _scheduleStore;
    private DispatcherTimer? _schedulePoll;
    private bool _pollingSchedules;
    private readonly HashSet<string> _activeScheduledTasks = new(StringComparer.Ordinal);

    private void InitializeScheduledTasks()
    {
        if (PersistentEngine is null) return;
        Settings.ScheduledTasks = new ScheduledTasksPageViewModel(GetScheduleStoreAsync,
            () => Projects.Where(p => !p.IsArchived && IsScheduledProjectPath(p) &&
                    IsRegisteredScheduledHost(p.Configuration.RemoteHost))
                .Select(p => new ScheduledProjectChoice(p.Id, p.Name, Host: p.Configuration.RemoteHost)).ToArray(),
            () => Providers.Where(p => IsRegisteredScheduledHost(p.Configuration?.RemoteHost))
                .SelectMany(p => p.Models.Select(m => new ScheduledModelChoice(p.InstanceId, p.Driver.ToString(),
                    m.Id, $"{p.DisplayName} · {m.Label}", Host: p.Configuration?.RemoteHost))).ToArray(),
            project => Threads.Where(t => t.ProjectId == project && IsScheduledThreadAvailable(t))
                .Select(t => new ScheduledThreadChoice(t.ThreadId, t.Title, t.Selection.InstanceId, t.Selection.Driver.ToString(), t.Selection.ModelId)).ToArray(),
            task => RunLocalScheduledTaskAsync(task.TaskId, null, task),
            OpenScheduledThread, id => _activeScheduledTasks.Contains(id));
    }

    private bool IsRegisteredScheduledHost(string? host) => string.IsNullOrEmpty(host) ||
        ProviderSetup.IsValidSshHost(host) && Settings.ProviderDevices.Count(device => device.Host == host) == 1;

    private static bool IsScheduledProjectPath(ProjectOption project) =>
        !string.IsNullOrWhiteSpace(project.Location) &&
        ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost).IsAbsolute(project.Location);

    private bool IsScheduledThreadAvailable(ThreadRecord thread) =>
        thread.ImportedConversation is null && _delegations.FindByChild(thread.ThreadId) is null &&
        !_archivedThreads.Contains(thread.ThreadId) && !(_threadUiStates.TryGetValue(thread.ThreadId, out var state) && state.IsArchived);

    private static bool SameScheduledHost(string? first, string? second) =>
        string.Equals(first ?? "", second ?? "", StringComparison.Ordinal);

    private (ExecutionEnvironmentRoute Route, ModelSelection Selection)? ResolveScheduledRoute(
        ScheduledTaskRecord task, ProjectOption project)
    {
        if (!SameScheduledHost(project.Configuration.RemoteHost, task.EnvironmentHost) ||
            !IsRegisteredScheduledHost(task.EnvironmentHost)) return null;

        // General composer routing allows a remote provider on a local project.
        // A scheduled task admits exactly the saved environment, with no such fallback.
        var candidates = Providers.Where(candidate => candidate.InstanceId == task.ProviderId &&
            candidate.Driver.ToString() == task.ProviderDriver).Take(2).ToArray();
        if (candidates is not [{ IsAvailable: true, IsAuthenticated: true } provider] ||
            !SameScheduledHost(provider.Configuration?.RemoteHost, task.EnvironmentHost) ||
            _providerRouter.Resolve(provider.Driver) is null ||
            provider.Models.FirstOrDefault(model => model.Id == task.ModelId) is not { } model) return null;
        var selection = new ModelSelection(provider.InstanceId, provider.Driver, model.Id, model.DefaultEffort);
        var route = ExecutionEnvironmentRoute.Resolve(selection, task.EnvironmentHost, candidates, Settings.ProviderDevices);
        return route.Provider is null ? null : (route, selection);
    }

    private async Task<ScheduledTaskService> GetScheduleStoreAsync()
    {
        var engine = PersistentEngine ?? throw new InvalidOperationException();
        var opening = _scheduleStore ??= Task.Run(() =>
        {
            var zoneId = engine.ReadSetting("scheduledTasks.timeZone");
            var zone = string.IsNullOrWhiteSpace(zoneId) ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(zoneId);
            if (string.IsNullOrWhiteSpace(zoneId)) engine.WriteSetting("scheduledTasks.timeZone", zone.Id);
            return ScheduledTaskService.OpenLocal(engine.DatabasePath + ".schedules.db", zone);
        }, _hostLifetime.Token);
        try { return await opening; }
        catch
        {
            if (ReferenceEquals(_scheduleStore, opening)) _scheduleStore = null;
            throw;
        }
    }

    internal void StartLocalScheduledTasks()
    {
        if (PersistentEngine is null || _schedulePoll is not null) return;
        _schedulePoll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
        _schedulePoll.Tick += PollLocalSchedules;
        _schedulePoll.Start();
    }

    internal void StopLocalScheduledTasks()
    {
        if (_schedulePoll is not { } timer) return;
        timer.Stop();
        timer.Tick -= PollLocalSchedules;
        _schedulePoll = null;
    }

    private async void PollLocalSchedules(object? sender, EventArgs args)
    {
        if (_pollingSchedules || _hostLifetime.IsCancellationRequested || PersistentEngine is not { } engine ||
            !File.Exists(engine.DatabasePath + ".schedules.db")) return;
        _pollingSchedules = true;
        try
        {
            var store = await GetScheduleStoreAsync();
            var due = await Task.Run(store.PreviewDueForClaim, _hostLifetime.Token);
            foreach (var occurrence in due)
            {
                if (_hostLifetime.IsCancellationRequested || _activeScheduledTasks.Count >= 2) break;
                if (_activeScheduledTasks.Contains(occurrence.TaskId)) continue;
                var admitted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _ = ObserveScheduledRunAsync(occurrence, admitted);
                // Wait for admission, not model completion or user approval.
                if (await admitted.Task) break;
            }
        }
        catch (Exception error) when (ScheduledTasksPageViewModel.IsStorageError(error) || error is OperationCanceledException)
        {
            if (!_hostLifetime.IsCancellationRequested) AppDiagnostics.Event("scheduled.poll_failed", error);
        }
        finally { _pollingSchedules = false; }
    }

    private async Task ObserveScheduledRunAsync(ScheduledOccurrenceExpectation occurrence, TaskCompletionSource<bool> admitted)
    {
        try { await RunLocalScheduledTaskAsync(occurrence.TaskId, occurrence, admitted: admitted); }
        catch (Exception error) { if (!_hostLifetime.IsCancellationRequested) AppDiagnostics.Event("scheduled.run_failed", error); }
        finally { admitted.TrySetResult(false); }
    }

    private async Task<string?> RunLocalScheduledTaskAsync(string taskId, ScheduledOccurrenceExpectation? occurrence,
        ScheduledTaskRecord? reviewed = null, TaskCompletionSource<bool>? admitted = null)
    {
        if (_hostLifetime.IsCancellationRequested || Volatile.Read(ref _closingOrchestration) != 0) return "应用正在退出。";
        if (!_activeScheduledTasks.Add(taskId)) return "此任务正在运行。";
        ScheduledTaskService? store = null;
        ThreadRecord? target = null;
        DateTimeOffset started = default;
        var recorded = false;
        var runStatus = "failed";
        try
        {
            store = await GetScheduleStoreAsync();
            var baseline = await Task.Run(() => store.CaptureLocalDefinitionEdit(taskId), _hostLifetime.Token);
            if (baseline is null || _hostLifetime.IsCancellationRequested) return "任务已删除或不可用。";
            var task = baseline.Definition;
            if (reviewed is not null && !ScheduledTaskService.MatchesDefinition(task, reviewed))
                return "任务已更改，请刷新后重试。";
            var project = Projects.FirstOrDefault(p => p.Id == task.ProjectId && !p.IsArchived && IsScheduledProjectPath(p));
            if (project is null || ResolveScheduledRoute(task, project) is not { } initial)
                return "项目、执行设备、登录状态或模型已不可用，请编辑任务。";
            if (string.IsNullOrWhiteSpace(task.Prompt) || !ComposerSubmissionValidator.ValidateProviderTurn(task.Prompt, null).CanDispatch)
                return "任务提示词无效。";

            var configuration = project.Configuration;
            var approvedStore = store;
            bool RouteRemainsAuthorized() =>
                !_hostLifetime.IsCancellationRequested && Volatile.Read(ref _closingOrchestration) == 0 &&
                Projects.Contains(project) && !project.IsArchived && project.Configuration == configuration &&
                ResolveScheduledRoute(task, project) is { } currentRoute &&
                initial.Route.IsSameRegistration(currentRoute.Route) && approvedStore.IsCurrentLocalDefinition(baseline);
            var machine = ProviderSetup.ProjectMachineFor(task.EnvironmentHost);
            var selection = initial.Selection;
            var workspaceMode = task.WorkspaceMode ?? "project";
            if (workspaceMode is not ("project" or "worktree" or "checkout"))
                return "任务工作区配置已不可用，请编辑任务。";
            ThreadWorkspaceTarget? originalDestination = null;
            if (task.DestinationThreadId is { Length: > 0 } threadId)
            {
                if (workspaceMode != "project") return "指定工作树或检出目录需要新会话，请编辑任务。";
                target = Threads.FirstOrDefault(t => t.ThreadId == threadId && t.ProjectId == project.Id && IsScheduledThreadAvailable(t));
                if (target is null) return "目标会话已不可用，请编辑任务。";
                if (IsScheduledDestinationBusy(target))
                    return "目标会话正在运行或已有排队消息，请稍后再试。";
                if (!MatchesScheduledSelection(target, selection))
                    return "目标会话的模型已更改，请重新确认任务。";
                originalDestination = CaptureThreadWorkspaceTarget(target);
            }

            // A managed checkout mutates Git. Claim the exact scheduled occurrence
            // before creating it; pure path verification must succeed before a claim.
            if (!RouteRemainsAuthorized()) return "任务或执行设备已更改，请刷新后重试。";
            if (workspaceMode == "worktree" && occurrence is not null &&
                store.TryClaimPreviewedDue(occurrence) is null) return "任务已更改或本次已处理。";
            using var preparation = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
            preparation.CancelAfter(TimeSpan.FromMinutes(2));
            var workspace = await PrepareScheduledWorkspaceAsync(task, project, preparation.Token,
                remainsAuthorized: RouteRemainsAuthorized);
            if (originalDestination is { } destination)
            {
                if (!SameScheduledHost(destination.Host, task.EnvironmentHost) || destination.Path is not { } destinationPath)
                    return "目标会话的工作区已更改或不可用，请编辑任务。";
                // Legacy tasks without an explicit workspace selection follow their existing
                // conversation's checkout; a named project-root target never redirects.
                var matchesWorkspace = destination.IsWorktree
                    ? task.WorkspaceMode is null : machine.SamePath(project.Location, destinationPath);
                if (!matchesWorkspace || destination.IsWorktree &&
                    !await IsScheduledExistingWorktreePresentAsync(destination, machine, preparation.Token))
                    return "目标会话的工作区已更改或不可用，请编辑任务。";
            }

            // Settings, provider device registration, and the selected target may
            // change while workspace checks yield. Never dispatch against a substitute.
            if (!RouteRemainsAuthorized() || ResolveScheduledRoute(task, project) is not { } current)
                return "项目、执行设备、登录状态或模型已变更，请编辑任务。";
            if (originalDestination is not null)
            {
                target = Threads.FirstOrDefault(t => t.ThreadId == originalDestination.ThreadId &&
                    t.ProjectId == project.Id && IsScheduledThreadAvailable(t));
                if (target is null || !originalDestination.CanContinueAt(CaptureThreadWorkspaceTarget(target)) ||
                    !MatchesScheduledSelection(target, current.Selection))
                    return "目标会话已变更，请编辑任务。";
                if (IsScheduledDestinationBusy(target))
                    return "目标会话正在运行或已有排队消息，请稍后再试。";
            }

            if (workspaceMode != "worktree" && occurrence is not null &&
                store.TryClaimPreviewedDue(occurrence) is null) return "任务已更改或本次已处理。";
            if (_hostLifetime.IsCancellationRequested || Volatile.Read(ref _closingOrchestration) != 0) return "应用正在退出。";
            selection = target?.Selection ?? current.Selection;
            if (target is null)
            {
                target = _engine.CreateThread(project.Id, project.Name, task.Title, selection, RuntimeMode.ApprovalRequired);
                if (workspace is not null)
                    _threadUiStates[target.ThreadId] = new ThreadUiState(false, false, false, null, true, null, workspace.Branch, workspace.Path);
                Threads.Insert(0, target);
                PersistThreadOrder();
            }
            started = DateTimeOffset.UtcNow;
            if (!store.TryStartLocalRun(baseline, target.ThreadId, started)) return "任务已更改，请刷新后重试。";
            recorded = true;
            admitted?.TrySetResult(true);
            _ = Settings.ScheduledTasks?.RefreshAsync(quiet: true);
            var result = await RunProviderTurnsAsync(target,
                new ComposerSubmission(task.Prompt, [], selection.InstanceId, [], RuntimeCeiling: RuntimeMode.ApprovalRequired)
                { SuppressAutomaticContinuation = true, SuppressAutomaticWorkspaceRestore = true },
                [selection]);
            runStatus = result == ThreadStatus.Completed ? "completed" : result == ThreadStatus.Interrupted ? "interrupted" : "failed";
            return runStatus == "failed" ? "执行失败，可打开会话查看。" : null;
        }
        catch (Exception error)
        {
            if (_hostLifetime.IsCancellationRequested) runStatus = "interrupted";
            else AppDiagnostics.Event("scheduled.run_failed", error);
            return recorded ? "任务未能完成，可打开会话查看。" : "无法准备任务，未向提供方发送消息。";
        }
        finally
        {
            _activeScheduledTasks.Remove(taskId);
            if (recorded && target is not null && store is not null)
            {
                try { store.FinishLocalRun(taskId, target.ThreadId, started, runStatus); }
                catch (Exception error) when (ScheduledTasksPageViewModel.IsStorageError(error))
                { AppDiagnostics.Event("scheduled.record_failed", error); }
            }
            if (!_hostLifetime.IsCancellationRequested && Settings.SelectedPage?.IsScheduledTasksSection == true)
                _ = Settings.ScheduledTasks?.RefreshAsync(quiet: true);
        }
    }

    private bool IsScheduledDestinationBusy(ThreadRecord target) => IsRunning(target) ||
        _liveRuns.ContainsKey(target.ThreadId) ||
        _queues.TryGetValue(target.ThreadId, out var queue) && queue.Count > 0;

    private static bool MatchesScheduledSelection(ThreadRecord target, ModelSelection selection) =>
        target.Selection.InstanceId == selection.InstanceId && target.Selection.Driver == selection.Driver &&
        target.Selection.ModelId == selection.ModelId;

    private async Task<bool> IsScheduledExistingWorktreePresentAsync(ThreadWorkspaceTarget destination, ProjectMachine machine,
        CancellationToken token)
    {
        if (destination.Path is not { } path || !await machine.DirectoryExistsAsync(path, token)) return false;
        if (PersistentEngine?.ReadManagedWorktree(path) is not { } managed) return true;
        return destination.AllowsManagedWorktree(managed) &&
            await (await WorktreeManagerForAsync(machine, token)).IsPresentAsync(managed, token);
    }

    private void OpenScheduledThread(string id)
    {
        if (Threads.FirstOrDefault(t => t.ThreadId == id) is not { } thread) return;
        ActiveThread = thread;
        IsSettingsOpen = false;
    }
}
