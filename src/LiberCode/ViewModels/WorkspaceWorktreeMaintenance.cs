using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static readonly string ManagedWorktreeDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".libercode", "worktrees");

    private readonly ManagedProjectWorktrees _managedWorktrees = new(ManagedWorktreeDirectory);
    private readonly SemaphoreSlim _worktreeMaintenance = new(1, 1);

    private async Task<ManagedProjectWorktrees> WorktreeManagerForAsync(ProjectMachine machine, CancellationToken token)
    {
        if (!machine.IsRemote) return _managedWorktrees;
        var storage = machine.Resolve(".libercode/worktrees", await machine.HomeAsync(token));
        return new ManagedProjectWorktrees(storage, machine);
    }

    private async Task<IReadOnlyList<ManagedProjectWorktree>> VisibleProjectWorktreesAsync(ProjectOption project, CancellationToken token)
    {
        var known = ListProjectWorktrees(project);
        if (known.Count == 0) return [];
        var machine = ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost);
        if (!machine.IsRemote) return known.Where(workspace => Directory.Exists(workspace.Root)).ToArray();
        var manager = await WorktreeManagerForAsync(machine, token);
        var visible = new List<ManagedProjectWorktree>();
        foreach (var workspace in known)
            if (await manager.IsOnDiskAsync(workspace, token)) visible.Add(workspace);
        return visible;
    }

    private IReadOnlyList<ManagedProjectWorktree> ListProjectWorktrees(ProjectOption project) =>
        PersistentEngine?.ListManagedWorktrees(project.Id) ?? [];

    private IEnumerable<ThreadRecord> WorktreeThreads(string path) =>
        Threads.Where(thread => _threadUiStates.GetValueOrDefault(thread.ThreadId)?.WorktreePath == path ||
            _delegations.FindByChild(thread.ThreadId)?.WorktreePath == path);

    private async Task<ThreadWorkspaceTarget> RestoreWorktreeBeforeTurnAsync(ThreadRecord thread, CancellationToken token,
        bool suppressAutomaticRestore = false, Func<ThreadWorkspaceTarget, CancellationToken, Task>? whenReady = null)
    {
        var target = CaptureThreadWorkspaceTarget(thread);
        if (target.Path is not { } path || !target.IsWorktree)
        {
            RequireTurnWorkspacePath(thread, target);
            SetTimelineWorkspace(target, ThreadWorkspacePhase.Unknown);
            return target;
        }

        await _worktreeMaintenance.WaitAsync(token);
        try
        {
            if (!target.CanContinueAt(CaptureThreadWorkspaceTarget(thread)))
                throw new IOException(UiText.T("当前会话的工作区不可用。"));
            var project = Projects.FirstOrDefault(item => item.Id == target.ProjectId && !item.IsArchived)
                ?? throw new IOException(UiText.T("项目已移除。"));
            var machine = ProviderSetup.ProjectMachineFor(target.Host);
            var workspace = PersistentEngine?.ReadManagedWorktree(path);
            if (workspace is null)
            {
                if (!await machine.DirectoryExistsAsync(path, token))
                {
                    SetTimelineWorkspace(target, ThreadWorkspacePhase.WorktreeMissing);
                    throw new IOException(UiText.T("会话的工作树已不存在。"));
                }
            }
            else
            {
                if (!target.AllowsManagedWorktree(workspace))
                    throw new IOException(UiText.T("当前会话的工作区不可用。"));
                var manager = await WorktreeManagerForAsync(machine, token);
                if (!await manager.IsPresentAsync(workspace, token))
                {
                    if (suppressAutomaticRestore)
                    {
                        SetTimelineWorkspace(target, ThreadWorkspacePhase.WorktreeMissing);
                        throw new IOException(UiText.T("会话的工作树已不存在。"));
                    }
                    if (!target.CanContinueAt(CaptureThreadWorkspaceTarget(thread)))
                        throw new IOException(UiText.T("当前会话的工作区不可用。"));
                    SetTimelineWorkspace(target, ThreadWorkspacePhase.Restoring);
                    await manager.RestoreAsync(workspace, project.Configuration, token);
                    RequireTurnWorkspacePath(thread, target);
                    SetTimelineWorkspace(target, ThreadWorkspacePhase.Setup);
                    await RunProjectSetupActionsAsync(project, thread.ThreadId, workspace.ProjectPath);
                    _composerFiles = null;
                    Settings.RefreshManagedWorktrees();
                    if (ActiveThread?.ThreadId == thread.ThreadId) RefreshLiveInspector();
                }
            }

            RequireTurnWorkspacePath(thread, target);
            SetTimelineWorkspace(target, ThreadWorkspacePhase.Unknown);
            if (whenReady is not null) await whenReady(target, token);
            return target;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            SetTimelineWorkspace(target, ThreadWorkspacePhase.Unknown);
            throw;
        }
        catch
        {
            if (!_timelineWorkspace.TryGetValue(target.ThreadId, out var status) ||
                status.Target != target || status.Phase != ThreadWorkspacePhase.WorktreeMissing)
                SetTimelineWorkspace(target, ThreadWorkspacePhase.RecoveryFailed);
            throw;
        }
        finally { _worktreeMaintenance.Release(); }
    }

    private Task CleanProjectWorktreeAsync(ProjectOption project, ManagedProjectWorktree workspace) =>
        CleanProjectWorktreeAsync(project, workspace, automatic: false, _hostLifetime.Token);

    private sealed record WorktreeCleanupThread(string ThreadId, ThreadStatus Status, DateTimeOffset? Activity,
        bool Settled, bool Archived, DateTimeOffset? SettledAt, int Turns);

    private sealed record WorktreeCleanupObservation(ProjectConfiguration Configuration, WorktreeCleanupThread[] Threads);

    private WorktreeCleanupThread[] ObserveCleanupThreads(IEnumerable<ThreadRecord> threads) =>
        threads.Select(thread => new WorktreeCleanupThread(thread.ThreadId, thread.Status, thread.LastActivityAt,
                thread.IsSettled, _archivedThreads.Contains(thread.ThreadId),
                _threadUiStates.GetValueOrDefault(thread.ThreadId)?.SettledAt, thread.Turns.Count))
            .OrderBy(thread => thread.ThreadId, StringComparer.Ordinal).ToArray();

    private Task CleanProjectWorktreeAsync(ProjectOption project, ManagedProjectWorktree workspace, bool automatic, CancellationToken token) =>
        CleanProjectWorktreeAsync(project, workspace, automatic, token, automatic
            ? new WorktreeCleanupObservation(project.Configuration, ObserveCleanupThreads(WorktreeThreads(workspace.ProjectPath)))
            : null);

    private async Task CleanProjectWorktreeAsync(ProjectOption project, ManagedProjectWorktree workspace, bool automatic,
        CancellationToken token, WorktreeCleanupObservation? observed)
    {
        await _worktreeMaintenance.WaitAsync(token);
        try
        {
            var machine = ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost);
            var threads = CheckRemovalStillAllowed();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var manager = await WorktreeManagerForAsync(machine, timeout.Token);
            await manager.RemoveAsync(workspace, project.Configuration, allowCustomCommand: true, timeout.Token, automatic,
                async ct =>
                {
                    // Manual cleanup also waits for Git inspection. Recheck
                    // newly opened terminals and active conversations before the mutation.
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        _ = CheckRemovalStillAllowed();
                    }, DispatcherPriority.Normal, ct);
                });
            if (threads.Length == 0) PersistentEngine?.ForgetManagedWorktree(workspace.ProjectPath);
            _composerFiles = null;
            if (ActiveThread is { } active && threads.Any(thread => thread.ThreadId == active.ThreadId)) RefreshLiveInspector();

            ThreadRecord[] CheckRemovalStillAllowed()
            {
                var current = WorktreeThreads(workspace.ProjectPath).ToArray();
                if (observed is not null && (project.Configuration != observed.Configuration ||
                    !ObserveCleanupThreads(current).SequenceEqual(observed.Threads)))
                    throw new InvalidOperationException(UiText.T("检查期间会话活动或共享工作树已改变，已保留工作树。"));
                if (!Projects.Contains(project) || _creatingThread || _delegations.HasActiveWorktree(workspace.ProjectPath) ||
                    current.Any(thread => IsRunning(thread) || _liveRuns.ContainsKey(thread.ThreadId) ||
                        HasRunningAgentChildren(thread.ThreadId) || _queues.GetValueOrDefault(thread.ThreadId)?.Count > 0 ||
                        automatic && (thread.ThreadId == ActiveThread?.ThreadId || thread.ThreadId == SideThread?.ThreadId)))
                    throw new InvalidOperationException(UiText.T("工作树正在被会话使用。"));
                if (Terminals.Any(terminal => terminal.RemoteHost == machine.Host && terminal.WorkingDirectory is { } directory &&
                    machine.Contains(workspace.Root, directory)))
                    throw new InvalidOperationException(UiText.T("请先关闭工作树中的终端，再清理工作树。"));
                return current;
            }
        }
        finally { _worktreeMaintenance.Release(); }
    }

    private async Task AdoptExistingProjectWorktreesAsync()
    {
        if (PersistentEngine is not { } store) return;
        foreach (var thread in Threads.ToArray())
        {
            if (_hostLifetime.IsCancellationRequested) return;
            if (thread.IsBorrowedWorktree ||
                _threadUiStates.GetValueOrDefault(thread.ThreadId) is not { WorktreePath: { } path, Branch: { } branch } ||
                Projects.FirstOrDefault(project => project.Id == thread.ProjectId && !project.IsRemote) is not { } project ||
                store.ReadManagedWorktree(path) is not null) continue;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                var workspace = await _managedWorktrees.AdoptSingleWorktreeAsync(project.Location, path, branch, timeout.Token);
                if (workspace is not null && Projects.Contains(project)) store.WriteManagedWorktree(project.Id, workspace);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or System.ComponentModel.Win32Exception
                or System.Data.Common.DbException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceInformation("Existing worktree kept: {0}", ex.Message);
            }
        }
        Settings.RefreshManagedWorktrees();
    }

    private async Task RunWorktreeMaintenanceAsync()
    {
        var token = _hostLifetime.Token;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                var now = DateTimeOffset.UtcNow;
                var projects = Projects.Where(project => project.Configuration is
                    { WorktreeIdleDays: > 0 } or { WorktreeSettledDays: > 0 } or { CleanupDeletedWorktrees: true } or
                    { CleanupIntegratedWorktrees: true } or { CleanupUnchangedWorktrees: true }).ToArray();
                foreach (var project in projects)
                {
                    var rule = project.Configuration;
                    foreach (var workspace in ListProjectWorktrees(project))
                    {
                        var threads = WorktreeThreads(workspace.ProjectPath).ToArray();
                        bool IsSettled(ThreadRecord thread) => thread.IsSettled || _archivedThreads.Contains(thread.ThreadId);
                        bool PastRetention(ThreadRecord thread)
                        {
                            if (thread.LastActivityAt is not { } updated) return false;
                            if (rule.WorktreeIdleDays > 0 && now - updated >= TimeSpan.FromDays(rule.WorktreeIdleDays)) return true;
                            var settledAt = _threadUiStates.GetValueOrDefault(thread.ThreadId)?.SettledAt ?? updated;
                            var settledActivity = settledAt > updated ? settledAt : updated;
                            return IsSettled(thread) && rule.WorktreeSettledDays > 0 &&
                                now - settledActivity >= TimeSpan.FromDays(rule.WorktreeSettledDays);
                        }

                        var observed = new WorktreeCleanupObservation(rule, ObserveCleanupThreads(threads));
                        var eligible = threads.Length == 0 ? rule.CleanupDeletedWorktrees : threads.All(PastRetention);
                        try
                        {
                            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                            timeout.CancelAfter(TimeSpan.FromMinutes(2));
                            var machine = ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost);
                            if (machine.IsRemote && workspace.Host is null) continue;
                            if (!machine.IsRemote && !Directory.Exists(workspace.Root)) continue;
                            if (!eligible && threads.Length > 0 && threads.All(thread => thread.Turns.Count > 0 && !IsRunning(thread)))
                            {
                                var unchanged = rule.CleanupUnchangedWorktrees && threads.All(IsSettled);
                                if (unchanged || rule.CleanupIntegratedWorktrees)
                                {
                                    var manager = await WorktreeManagerForAsync(machine, timeout.Token);
                                    eligible = await manager.IsOnDiskAsync(workspace, timeout.Token) &&
                                        await manager.MeetsGitCleanupRuleAsync(workspace, unchanged, rule.CleanupIntegratedWorktrees, timeout.Token);
                                }
                            }
                            if (eligible)
                                await CleanProjectWorktreeAsync(project, workspace, automatic: true, token, observed);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                            or System.ComponentModel.Win32Exception or System.Data.Common.DbException or OperationCanceledException)
                        {
                            System.Diagnostics.Trace.TraceInformation("Worktree retained: {0}", ex.Message);
                        }
                    }
                }
                Settings.RefreshManagedWorktrees();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
