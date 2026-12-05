using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Automation;
using LiberCode.Core.Diagnostics;
using LiberCode.Core.Orchestration;
using LiberCode.Helpers;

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
            () => Projects.Where(p => !p.IsArchived && string.IsNullOrEmpty(p.Configuration.RemoteHost) &&
                    Path.IsPathFullyQualified(p.Location))
                .Select(p => new ScheduledProjectChoice(p.Id, p.Name)).ToArray(),
            () => Providers.Where(IsLocalScheduledProvider)
                .SelectMany(p => p.Models.Select(m => new ScheduledModelChoice(p.InstanceId, p.Driver.ToString(),
                    m.Id, $"{p.DisplayName} · {m.Label}"))).ToArray(),
            project => Threads.Where(t => t.ProjectId == project &&
                    t.ImportedConversation is null && !(_threadUiStates.TryGetValue(t.ThreadId, out var state) && state.IsArchived))
                .Select(t => new ScheduledThreadChoice(t.ThreadId, t.Title, t.Selection.InstanceId, t.Selection.Driver.ToString(), t.Selection.ModelId)).ToArray(),
            task => RunLocalScheduledTaskAsync(task.TaskId, null, task),
            OpenScheduledThread, id => _activeScheduledTasks.Contains(id));
    }

    private static bool IsLocalScheduledProvider(ProviderInstanceInfo provider) =>
        string.IsNullOrWhiteSpace(provider.Configuration?.RemoteHost);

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
            var project = Projects.FirstOrDefault(p => p.Id == task.ProjectId && !p.IsArchived &&
                string.IsNullOrEmpty(p.Configuration.RemoteHost) && Path.IsPathFullyQualified(p.Location));
            var provider = Providers.FirstOrDefault(p => p.InstanceId == task.ProviderId && p.Driver.ToString() == task.ProviderDriver &&
                IsLocalScheduledProvider(p) && p.IsAvailable && p.IsAuthenticated);
            var model = provider?.Models.FirstOrDefault(m => m.Id == task.ModelId);
            if (project is null || provider is null || model is null || !Directory.Exists(project.Location))
                return "项目、登录状态或模型已不可用，请编辑任务。";
            if (string.IsNullOrWhiteSpace(task.Prompt) || !ComposerSubmissionValidator.ValidateProviderTurn(task.Prompt, null).CanDispatch)
                return "任务提示词无效。";
            var selection = new ModelSelection(provider.InstanceId, provider.Driver, model.Id, model.DefaultEffort);
            if (task.DestinationThreadId is { Length: > 0 } threadId)
            {
                target = Threads.FirstOrDefault(t => t.ThreadId == threadId && t.ProjectId == project.Id && t.ImportedConversation is null &&
                    !(_threadUiStates.TryGetValue(t.ThreadId, out var state) && state.IsArchived));
                if (target is null) return "目标会话已不可用，请编辑任务。";
                if (IsRunning(target) || _liveRuns.ContainsKey(target.ThreadId) ||
                    _queues.TryGetValue(target.ThreadId, out var queue) && queue.Count > 0)
                    return "目标会话正在运行或已有排队消息，请稍后再试。";
                if (target.Selection.InstanceId != selection.InstanceId || target.Selection.Driver != selection.Driver ||
                    target.Selection.ModelId != selection.ModelId)
                    return "目标会话的模型已更改，请重新确认任务。";
                selection = target.Selection;
            }
            if (occurrence is not null && store.TryClaimPreviewedDue(occurrence) is null) return "任务已更改或本次已处理。";
            if (_hostLifetime.IsCancellationRequested || Volatile.Read(ref _closingOrchestration) != 0) return "应用正在退出。";
            if (target is null)
            {
                target = _engine.CreateThread(project.Id, project.Name, task.Title, selection, RuntimeMode.ApprovalRequired);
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
                { SuppressAutomaticContinuation = true },
                [selection]);
            runStatus = result == ThreadStatus.Completed ? "completed" : result == ThreadStatus.Interrupted ? "interrupted" : "failed";
            return runStatus == "failed" ? "执行失败，可打开会话查看。" : null;
        }
        catch (Exception error)
        {
            if (_hostLifetime.IsCancellationRequested) runStatus = "interrupted";
            else AppDiagnostics.Event("scheduled.run_failed", error);
            return "任务未能完成，可打开会话查看。";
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

    private void OpenScheduledThread(string id)
    {
        if (Threads.FirstOrDefault(t => t.ThreadId == id) is not { } thread) return;
        ActiveThread = thread;
        IsSettingsOpen = false;
    }
}
