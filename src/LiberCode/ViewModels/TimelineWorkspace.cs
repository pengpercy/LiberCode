using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed record TimelineWorkspacePresentation(string Label, string Icon, bool CanRecheck, bool IsWarning);

public sealed partial class MainWindowViewModel
{
    private static readonly string DesignatedLocalWorkspace = Path.GetFullPath(Environment.CurrentDirectory);
    private readonly Dictionary<string, (ThreadWorkspaceTarget Target, ThreadWorkspacePhase Phase, bool HideCheckout)> _timelineWorkspace = [];

    public TimelineWorkspacePresentation? TimelineWorkspaceFooter
    {
        get
        {
            if (IsStaticPreview || ActiveThread is not { } thread) return null;

            var target = CaptureThreadWorkspaceTarget(thread);
            // Not observed (notably an idle remote target) does not mean healthy or missing.
            var phase = _timelineWorkspace.TryGetValue(thread.ThreadId, out var check) && check.Target == target
                ? check.Phase : ThreadWorkspaceReadiness.Observe(target, target.Host is null && target.Path is { } path
                    ? Directory.Exists(path) : null, managed: false);
            return phase switch
            {
                ThreadWorkspacePhase.Checking => new(UiText.T("正在检查工作区…"), "WorkSearchIcon", false, false),
                ThreadWorkspacePhase.Restoring => new(UiText.T("正在恢复会话工作树…"), "BranchIcon", false, false),
                ThreadWorkspacePhase.Setup => new(UiText.T("正在运行工作树初始化…"), "WorkTerminalIcon", false, false),
                ThreadWorkspacePhase.Unavailable => Warning("当前会话的工作区不可用。"),
                ThreadWorkspacePhase.WorktreeMissing => Warning("会话的工作树已不存在。"),
                ThreadWorkspacePhase.WorktreeRecoverable => Warning("会话工作树不在磁盘上，下次发送前会尝试恢复。"),
                ThreadWorkspacePhase.RecoveryFailed => Warning("无法准备当前会话的工作区。"),
                _ => null
            };

            static TimelineWorkspacePresentation Warning(string label) => new(UiText.T(label), "CircleAlertIcon", true, true);
        }
    }

    private ThreadWorkspaceTarget CaptureThreadWorkspaceTarget(ThreadRecord thread)
    {
        var project = Projects.FirstOrDefault(item => item.Id == thread.ProjectId && !item.IsArchived);
        return ThreadWorkspaceTarget.Resolve(thread.ThreadId, thread.ProjectId, project is not null,
            project?.Configuration.RemoteHost, project?.Location, _threadUiStates.GetValueOrDefault(thread.ThreadId)?.WorktreePath,
            _delegations.FindByChild(thread.ThreadId)?.WorkingDirectory, DesignatedLocalWorkspace);
    }

    private void SetTimelineWorkspace(ThreadWorkspaceTarget target, ThreadWorkspacePhase phase)
    {
        if (Threads.FirstOrDefault(thread => thread.ThreadId == target.ThreadId) is not { } thread ||
            CaptureThreadWorkspaceTarget(thread) != target)
            return;
        // A sidebar checkout is only a projection. Never drop a saved branch or
        // redirect the underlying target. Keep a confirmed absence during a retry.
        var previous = _timelineWorkspace.GetValueOrDefault(target.ThreadId);
        var hide = target is { Host: null, IsWorktree: true, Path: not null } &&
            (phase == ThreadWorkspacePhase.WorktreeMissing ||
             previous.HideCheckout && previous.Target == target &&
             phase is ThreadWorkspacePhase.Checking or ThreadWorkspacePhase.RecoveryFailed);
        var refreshRows = previous.HideCheckout != hide;
        if (phase == ThreadWorkspacePhase.Unknown) _timelineWorkspace.Remove(target.ThreadId);
        else
        {
            _timelineWorkspace[target.ThreadId] = (target, phase, hide);
            if (_timelineWorkspace.Count > 128 && _timelineWorkspace.Remove(_timelineWorkspace.Keys.First(), out var evicted))
                refreshRows |= evicted.HideCheckout;
        }
        if (refreshRows) UpdateThreadRows();
        if (ActiveThread?.ThreadId == target.ThreadId)
            RefreshTimelineWorkspaceForThread();
    }

    private void RefreshTimelineWorkspaceForThread() => OnPropertyChanged(nameof(TimelineWorkspaceFooter));

    private string RequireTurnWorkspacePath(ThreadRecord thread, ThreadWorkspaceTarget expected)
    {
        var current = CaptureThreadWorkspaceTarget(thread);
        if (!expected.CanContinueAt(current))
        {
            SetTimelineWorkspace(current, ThreadWorkspacePhase.Unavailable);
            throw new IOException(UiText.T("当前会话的工作区不可用。"));
        }

        var path = expected.Path!;
        if (current.Host is null && !Directory.Exists(path))
        {
            SetTimelineWorkspace(current, ThreadWorkspaceReadiness.Observe(current, false, managed: false));
            throw new IOException(UiText.T("当前会话的工作区不可用。"));
        }
        return path;
    }

    [RelayCommand]
    private async Task RecheckTimelineWorkspaceAsync()
    {
        if (IsStaticPreview || ActiveThread is not { } thread || IsActiveThreadRunning ||
            TimelineWorkspaceFooter?.CanRecheck != true) return;
        var target = CaptureThreadWorkspaceTarget(thread);
        if (target.Path is not { } path)
        {
            SetTimelineWorkspace(target, ThreadWorkspacePhase.Unavailable);
            return;
        }
        SetTimelineWorkspace(target, ThreadWorkspacePhase.Checking);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var machine = ProviderSetup.ProjectMachineFor(target.Host);
            var record = target.IsWorktree ? PersistentEngine?.ReadManagedWorktree(path) : null;
            if (record is not null && !target.AllowsManagedWorktree(record))
                throw new IOException("Workspace registration no longer matches the selected target.");
            // This action only checks the exact stored directory and registration; no
            // implicit restore/create, new git command with side effects, or resend.
            var present = record is not null
                ? await (await WorktreeManagerForAsync(machine, timeout.Token)).IsPresentAsync(record, timeout.Token)
                : await machine.DirectoryExistsAsync(path, timeout.Token);
            if (!_liveRuns.ContainsKey(thread.ThreadId))
                SetTimelineWorkspace(target, ThreadWorkspaceReadiness.Observe(target, present, record is not null));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or System.ComponentModel.Win32Exception or System.Data.Common.DbException or OperationCanceledException)
        {
            if (!_hostLifetime.IsCancellationRequested && !_liveRuns.ContainsKey(thread.ThreadId))
                SetTimelineWorkspace(target, ThreadWorkspacePhase.RecoveryFailed);
        }
    }
}
