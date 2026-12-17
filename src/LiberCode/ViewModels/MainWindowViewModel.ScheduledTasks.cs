using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Automation;
using LiberCode.Core.Diagnostics;
using LiberCode.Core.Lifecycle;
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
    private IDisposable? _scheduleForegroundLease;
    private CancellationTokenSource? _scheduledWorkerPass;
    private bool _scheduleWorkerStarted;
    private readonly HashSet<string> _workerProviderProbes = new(StringComparer.Ordinal);
    internal bool IsScheduledWorker { get; private set; }
    private bool _pollingSchedules;
    private readonly HashSet<string> _activeScheduledTasks = new(StringComparer.Ordinal);

    private void InitializeScheduledTasks()
    {
        if (PersistentEngine is not { } engine || IsScheduledWorker) return;
        Settings.ScheduledTasks = new ScheduledTasksPageViewModel(GetScheduleStoreAsync,
            () => Projects.Where(p => !p.IsArchived && IsScheduledProjectPath(p) &&
                    IsRegisteredScheduledHost(p.Configuration.RemoteHost))
                .Select(p => new ScheduledProjectChoice(p.Id, p.Name, Host: p.Configuration.RemoteHost)).ToArray(),
            () => Providers.Where(p => IsRegisteredScheduledHost(p.Configuration?.RemoteHost))
                .SelectMany(p => p.Models.Select(m => new ScheduledModelChoice(p.InstanceId, p.Driver.ToString(),
                    m.Id, $"{p.DisplayName} · {m.Label}", Host: p.Configuration?.RemoteHost,
                    EffortOptions: ScheduledModelEffortOptions(m)))).ToArray(),
            project => Threads.Where(t => t.ProjectId == project && IsScheduledThreadAvailable(t))
                .Select(t => new ScheduledThreadChoice(t.ThreadId, t.Title, t.Selection.InstanceId, t.Selection.Driver.ToString(), t.Selection.ModelId)).ToArray(),
            task => RunLocalScheduledTaskAsync(task.TaskId, null, task),
            OpenScheduledThread, id => _activeScheduledTasks.Contains(id),
            workerRegistration: new ScheduledWorkerRegistration(engine.DatabasePath),
            isVisible: task => task.DestinationThreadId is not { Length: > 0 } id ||
                engine.HasScheduledDestination(id, task.ProjectId),
            resolveLocalWorktreeDefault: ResolveLocalScheduledWorktreeDefaultAsync);
        Settings.ScheduledTasks.WebhookPanel = new ScheduledWebhookPanelViewModel(
            StartWebhookListeningAsync, StopWebhookListeningAsync, () => IsWebhookListening,
            EnrollOrRotateScheduledWebhookAsync, RevokeScheduledWebhookAsync,
            ReadScheduledWebhookEndpointsAsync, ReadScheduledWebhookDeliveriesAsync);
    }

    private async Task<string?> ResolveLocalScheduledWorktreeDefaultAsync(ScheduledProjectChoice choice)
    {
        if (!string.IsNullOrEmpty(choice.Host) || IsOrchestrationClosing) return null;
        if (Projects.Where(p => p.Id == choice.Id && !p.IsRemote && !p.IsArchived && IsScheduledProjectPath(p))
                .Take(2).ToArray() is not [var owner]) return null;
        var directory = owner.Location;
        var configuration = owner.Configuration;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var branch = await new LiberCode.Core.Git.GitWorkspaceService(ProjectMachine.Local)
                .ReadScheduledWorktreeDefaultAsync(directory, limit.Token);
            return !limit.IsCancellationRequested && !IsOrchestrationClosing && Projects.Contains(owner) &&
                !owner.IsRemote && !owner.IsArchived && owner.Location == directory && owner.Configuration == configuration
                ? branch : null;
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested) { return null; }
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

    private static IReadOnlyList<ModelEffortOption> ScheduledModelEffortOptions(ModelDescriptor model) =>
        model.EffortOptions is { Count: > 0 } options ? options :
        model.EffortLevels.Where(id => id.Length > 0).Select(id => new ModelEffortOption(id, UiText.T(id))).ToArray();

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
        if (task.ReasoningEffort is { } effort && (task.DestinationThreadId is not null ||
            !ScheduledModelEffortOptions(model).Any(option => option.Id == effort))) return null;
        var selection = new ModelSelection(provider.InstanceId, provider.Driver, model.Id, task.ReasoningEffort ?? model.DefaultEffort);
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
        try
        {
            var store = await opening;
            await Task.Run(() => ReconcileDeletedThreadSchedules(engine, store), _hostLifetime.Token);
            return store;
        }
        catch
        {
            if (ReferenceEquals(_scheduleStore, opening)) _scheduleStore = null;
            throw;
        }
    }

    private Task? _scheduledStartupRecovery;

    private async Task<bool> EnsureScheduledRunRecoveryAsync(ScheduledTaskService store, string engineDatabase, bool background)
    {
        // A live peer owns its in-flight records. Never classify them as interrupted
        // merely because a desktop opened or a timer started another process.
        if (background ? !WorkerMayAdmit(engineDatabase) :
            _scheduleForegroundLease is null || ScheduledWorkerLease.IsHeld(engineDatabase, ScheduledWorkerRole.Worker)) return false;
        var recovery = _scheduledStartupRecovery ??= Task.Run(() =>
        {
            _hostLifetime.Token.ThrowIfCancellationRequested();
            var interrupted = store.RecoverInterruptedLocalRuns();
            if (interrupted > 0) AppDiagnostics.Event("scheduled.recovered_interrupted", value: interrupted);
        }, _hostLifetime.Token);
        try { await recovery; return true; }
        catch
        {
            if (ReferenceEquals(_scheduledStartupRecovery, recovery)) _scheduledStartupRecovery = null;
            throw;
        }
    }

    internal void StartLocalScheduledTasks(bool backgroundWorker = false, Action? workerCompleted = null,
        bool workerLeaseAlreadyHeld = false)
    {
        if (!backgroundWorker)
        {
            if (IsScheduledWorker || PersistentEngine is not { } foregroundStore || _schedulePoll is not null ||
                _hostLifetime.IsCancellationRequested) return;
            _scheduleForegroundLease = ScheduledWorkerLease.TryAcquire(foregroundStore.DatabasePath, ScheduledWorkerRole.Foreground);
            if (_scheduleForegroundLease is null) return;
            _schedulePoll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
            _schedulePoll.Tick += PollLocalSchedules;
            _schedulePoll.Start();
            return;
        }

        // A worker VM has startup side effects already suppressed by its caller.
        if (_scheduleWorkerStarted) return;
        _scheduleWorkerStarted = true;
        if (!IsScheduledWorker || PersistentEngine is not { } workerStore || !WorkerMayAdmit(workerStore.DatabasePath))
        {
            if (workerCompleted is not null) Dispatcher.UIThread.Post(workerCompleted, DispatcherPriority.Background);
            return;
        }

        IDisposable? ownedLease = null;
        if (!workerLeaseAlreadyHeld &&
            (ownedLease = ScheduledWorkerLease.TryAcquire(workerStore.DatabasePath, ScheduledWorkerRole.Worker)) is null)
        {
            if (workerCompleted is not null) Dispatcher.UIThread.Post(workerCompleted, DispatcherPriority.Background);
            return;
        }

        _scheduledWorkerPass = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _ = RunScheduledWorkerPassAsync(workerStore.DatabasePath, _scheduledWorkerPass, ownedLease, workerCompleted);
    }

    internal void CancelScheduledWorkerPass()
    {
        if (_scheduledWorkerPass is { IsCancellationRequested: false } pending &&
            BackgroundCancellation.Request(pending) is var failures && failures != 0)
            AppDiagnostics.Event("scheduled.worker_cancel_callback_failed", value: failures);
    }

    internal void StopLocalScheduledTasks()
    {
        CancelScheduledWorkerPass();
        StopScheduledWebhooksForShutdown();
        if (_schedulePoll is { } timer)
        {
            timer.Stop();
            timer.Tick -= PollLocalSchedules;
            _schedulePoll = null;
        }
        _scheduleForegroundLease?.Dispose();
        _scheduleForegroundLease = null;
    }

    private bool WorkerMayAdmit(string databasePath) =>
        !_hostLifetime.IsCancellationRequested && Volatile.Read(ref _closingOrchestration) == 0 &&
        ScheduledWorkerRegistration.IsOptedIn(databasePath) &&
        !ScheduledWorkerLease.IsHeld(databasePath, ScheduledWorkerRole.Foreground);

    internal static bool IsBackgroundScheduleEligible(ScheduledTaskRecord task) =>
        IsBackgroundScheduleEligibleOn(task, OperatingSystem.IsMacOS(), OperatingSystem.IsLinux());

    internal static bool IsBackgroundScheduleEligibleOn(ScheduledTaskRecord task, bool macOS, bool linux) =>
        task.Enabled && (macOS && task.AllowBackground || linux && task.AllowLinuxBackground) &&
        string.IsNullOrEmpty(task.EnvironmentHost) &&
        (task.WorkspaceMode is null or "project") && task.WorkspaceBaseBranch is null && task.WorkspaceCheckout is null &&
        task.DestinationThreadId is null && task.ProviderDriver == nameof(ProviderDriverKind.Codex) &&
        !string.IsNullOrWhiteSpace(task.ProjectId) && !string.IsNullOrWhiteSpace(task.ProviderId) &&
        !string.IsNullOrWhiteSpace(task.ModelId);

    private async Task RunScheduledWorkerPassAsync(string databasePath, CancellationTokenSource pass, IDisposable? ownedLease,
        Action? completed)
    {
        var token = pass.Token;
        try
        {
            if (!File.Exists(databasePath + ".schedules.db") || !WorkerMayAdmit(databasePath)) return;
            var store = await GetScheduleStoreAsync();
            if (!await EnsureScheduledRunRecoveryAsync(store, databasePath, background: true)) return;
            var due = await Task.Run(() =>
            {
                store.AdvanceMissedFixedTimeSlots(task => WorkerMayAdmit(databasePath) && IsBackgroundScheduleEligible(task));
                return store.PreviewDueForClaim();
            }, token);
            foreach (var occurrence in due)
            {
                if (token.IsCancellationRequested || !WorkerMayAdmit(databasePath)) break;
                var admitted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                await RunLocalScheduledTaskAsync(occurrence.TaskId, occurrence, admitted: admitted, backgroundToken: token);
                // A background process does not fill a queue, and waits for the
                // admitted turn and its durable outcome to settle before exiting.
                if (admitted.Task.IsCompletedSuccessfully && admitted.Task.Result) break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) AppDiagnostics.Event("scheduled.worker_failed", error);
        }
        finally
        {
            _scheduledWorkerPass = null;
            try { ownedLease?.Dispose(); }
            finally
            {
                pass.Dispose();
                if (completed is not null) Dispatcher.UIThread.Post(completed, DispatcherPriority.Background);
            }
        }
    }

    private async void PollLocalSchedules(object? sender, EventArgs args)
    {
        if (_pollingSchedules || _hostLifetime.IsCancellationRequested || PersistentEngine is not { } engine ||
            !File.Exists(engine.DatabasePath + ".schedules.db") ||
            ScheduledWorkerLease.IsHeld(engine.DatabasePath, ScheduledWorkerRole.Worker)) return;
        _pollingSchedules = true;
        try
        {
            var store = await GetScheduleStoreAsync();
            if (!await EnsureScheduledRunRecoveryAsync(store, engine.DatabasePath, background: false)) return;
            var (due, missed) = await Task.Run(() =>
            {
                var advanced = store.AdvanceMissedFixedTimeSlots();
                return (store.PreviewDueForClaim(), advanced);
            }, _hostLifetime.Token);
            if (missed > 0 && Settings.SelectedPage?.IsScheduledTasksSection == true)
                _ = Settings.ScheduledTasks?.RefreshAsync(quiet: true);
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
        ScheduledTaskRecord? reviewed = null, TaskCompletionSource<bool>? admitted = null, CancellationToken? backgroundToken = null,
        ScheduledWebhookRun? webhook = null)
    {
        var background = backgroundToken.HasValue;
        DateTimeOffset? manuallyRequestedAt = occurrence is null && webhook is null ? DateTimeOffset.UtcNow : null;
        var lifetime = backgroundToken ?? webhook?.Token ?? _hostLifetime.Token;
        if (lifetime.IsCancellationRequested || _hostLifetime.IsCancellationRequested ||
            Volatile.Read(ref _closingOrchestration) != 0) return "应用正在退出。";
        if (PersistentEngine is not { } engine || IsScheduledWorker != background ||
            (background ? !WorkerMayAdmit(engine.DatabasePath) :
                ScheduledWorkerLease.IsHeld(engine.DatabasePath, ScheduledWorkerRole.Worker)))
            return "任务执行器当前不可用。";
        if (webhook is not null && (background || occurrence is not null || !webhook.StillEnrolled()))
            return "Webhook enrollment is no longer authorized.";
        if (!_activeScheduledTasks.Add(taskId)) return "此任务正在运行。";
        ScheduledTaskService? store = null;
        ThreadRecord? target = null;
        DateTimeOffset started = default;
        var recorded = false;
        var runStatus = "failed";
        try
        {
            store = await GetScheduleStoreAsync();
            if (!await EnsureScheduledRunRecoveryAsync(store, engine.DatabasePath, background) || lifetime.IsCancellationRequested)
                return "任务执行器当前不可用。";
            var baseline = await Task.Run(() => store.CaptureLocalDefinitionEdit(taskId), lifetime);
            if (baseline is null || lifetime.IsCancellationRequested) return "任务已删除或不可用。";
            var task = baseline.Definition;
            if (task.DestinationThreadId is { Length: > 0 } deletedTarget &&
                !engine.HasScheduledDestination(deletedTarget, task.ProjectId))
                return "任务已删除或不可用。";
            if (webhook is not null && (baseline.DefinitionVersion != webhook.DefinitionVersion ||
                !IsScheduledWebhookEligible(task) || !webhook.StillEnrolled()))
                return "Webhook enrollment is no longer authorized.";
            if (reviewed is not null && !ScheduledTaskService.MatchesDefinition(task, reviewed))
                return "任务已更改，请刷新后重试。";
            var project = Projects.FirstOrDefault(p => p.Id == task.ProjectId && !p.IsArchived && IsScheduledProjectPath(p));
            if (project is null || !SameScheduledHost(project.Configuration.RemoteHost, task.EnvironmentHost))
                return "项目或执行设备已不可用，请编辑任务。";
            if (string.IsNullOrWhiteSpace(task.Prompt) || !ComposerSubmissionValidator.ValidateProviderTurn(task.Prompt, null).CanDispatch)
                return "任务提示词无效。";
            if (background)
            {
                if (occurrence is null || !IsBackgroundScheduleEligible(task) || !WorkerMayAdmit(engine.DatabasePath) ||
                    !store.IsCurrentPreviewedDue(occurrence))
                    return "此任务未获准在后台运行。";
                if (ResolveScheduledRoute(task, project) is null &&
                    !await RefreshScheduledWorkerProviderAsync(task, lifetime))
                    return "后台任务的提供方不可用，请打开应用检查登录状态和模型。";
            }
            if (ResolveScheduledRoute(task, project) is not { } initial)
                return "项目、执行设备、登录状态或模型已不可用，请编辑任务。";

            var configuration = project.Configuration;
            var approvedStore = store;
            bool RouteRemainsAuthorized() =>
                !lifetime.IsCancellationRequested && !_hostLifetime.IsCancellationRequested && Volatile.Read(ref _closingOrchestration) == 0 &&
                (background ? WorkerMayAdmit(engine.DatabasePath) :
                    !ScheduledWorkerLease.IsHeld(engine.DatabasePath, ScheduledWorkerRole.Worker)) &&
                (webhook is null || webhook.StillEnrolled()) &&
                (task.DestinationThreadId is not { Length: > 0 } currentTarget ||
                    engine.HasScheduledDestination(currentTarget, task.ProjectId)) &&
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
            using var preparation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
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
            if (!RouteRemainsAuthorized()) return "任务或执行设备已更改，请刷新后重试。";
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
            if (!store.TryStartLocalRun(baseline, target.ThreadId, started, manualRequestedAt: manuallyRequestedAt)) return "任务已更改，请刷新后重试。";
            recorded = true;
            admitted?.TrySetResult(true);
            _ = Settings.ScheduledTasks?.RefreshAsync(quiet: true);
            var result = await RunProviderTurnsAsync(target,
                new ComposerSubmission(task.Prompt, [], selection.InstanceId, [], RuntimeCeiling: RuntimeMode.ApprovalRequired)
                {
                    SuppressAutomaticContinuation = true, SuppressAutomaticWorkspaceRestore = true,
                    ScheduledPrompt = new(baseline.Definition.TaskId, task.Title, project.Id),
                    IsUnattendedSchedule = background,
                    IsWebhookSchedule = webhook is not null,
                    ConfirmUnattendedAdmission = background || webhook is not null ? RouteRemainsAuthorized : null
                },
                [selection], externalCancellation: backgroundToken ?? webhook?.Token ?? default);
            runStatus = result == ThreadStatus.Completed ? "completed" : result == ThreadStatus.Interrupted ? "interrupted" : "failed";
            return runStatus == "failed" ? "执行失败，可打开会话查看。" : null;
        }
        catch (Exception error)
        {
            if (lifetime.IsCancellationRequested || _hostLifetime.IsCancellationRequested) runStatus = "interrupted";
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
            if (recorded) webhook?.Finished(runStatus);
            if (!_hostLifetime.IsCancellationRequested && Settings.SelectedPage?.IsScheduledTasksSection == true)
                _ = Settings.ScheduledTasks?.RefreshAsync(quiet: true);
        }
    }

    private async Task<bool> RefreshScheduledWorkerProviderAsync(ScheduledTaskRecord task, CancellationToken token)
    {
        if (task.ProviderId is not { Length: > 0 } id || task.ProviderDriver is not { Length: > 0 } driver) return false;
        var before = Providers;
        var matches = before.Where(provider => provider.InstanceId == id && provider.Driver.ToString() == driver).Take(2).ToArray();
        if (matches is not [var configured] || !string.IsNullOrEmpty(configured.Configuration?.RemoteHost) ||
            !_workerProviderProbes.Add(id)) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var detected = await Settings.ProbeScheduledWorkerProviderAsync(configured, timeout.Token);
        if (detected is null || !ReferenceEquals(before, Providers) || timeout.IsCancellationRequested) return false;
        // No settings event, broad provider scan, model feed, or queued run may
        // be activated by a worker's readiness check.
        Providers = before.Select(provider => ReferenceEquals(provider, configured) ? detected : provider).ToArray();
        return true;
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
