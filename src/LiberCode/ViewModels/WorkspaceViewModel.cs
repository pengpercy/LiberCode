using System.Data.Common;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Helpers;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed record ThreadRow(ThreadRecord Thread, bool IsSelected, string Status, bool IsRunning)
{
    public required ProjectOption Project { get; init; }
    public bool CanOfferSnooze { get; init; }
    public string Title => UiText.T(Thread.Title);
    public string Model => Thread.Selection.ModelId;
    public string ModelLabel => Thread.Selection.ModelId switch
    {
        "gpt-6.2-sol" => "GPT-6.2 Sol",
        "gpt-6.1-sol" => "GPT-6.1 Sol",
        "claude-sonnet-4-6" => "Claude Sonnet 4.6",
        "claude-sonnet-5-5" => "Claude Sonnet 5.5",
        "gemini-4-neon" => "Gemini 4 Neon",
        "gemini-3.8-flash" => "Gemini 3.8 Flash",
        "grok-build" => "Grok Build",
        _ => Thread.Selection.ModelId
    };
    internal bool CheckoutMissing { get; init; }
    public string? Branch => CheckoutMissing ? null : WorkspaceBranch ?? (ShowDemoMetadata ? Thread.Title switch
    {
        "差异视图的键盘导航" => "feature/diff-keyboard",
        "优化提供方切换" => "feature/provider-switcher",
        "检查 Native AOT 启动" => "main",
        "验证 macOS 打包" => "release/macos",
        "检查启动性能" => "perf/startup",
        _ => null
    } : null);
    public string? Worktree => CheckoutMissing ? null : WorkspaceWorktree ?? (ShowDemoMetadata ? Thread.Title switch
    {
        "差异视图的键盘导航" => Path.Combine(DemoConversation.Root, ".worktrees", "diff-keyboard"),
        "优化提供方切换" => Path.Combine(DemoConversation.Root, ".worktrees", "provider-switcher"),
        "检查启动性能" => Path.Combine(DemoConversation.Root, ".worktrees", "startup"),
        _ => null
    } : null);
    internal string? WorkspaceBranch { get; init; }
    internal string? WorkspaceWorktree { get; init; }
    public bool HasBranchMismatch => ShowDemoMetadata && Thread.Title == "检查 Native AOT 启动";
    public string? TerminalStatus => ShowDemoMetadata && Thread.Title == "检查启动性能" ? UiText.T("1 个终端进程正在运行") : null;
    public string? PreviousProviderLabel => ShowDemoMetadata && Thread.Title == "优化提供方切换" ? "Claude Code" : null;
    // These specimen labels belong only to the explicit non-imported demo,
    // never to an ordinary or imported conversation with a matching title.
    internal bool ShowDemoMetadata { get; init; }
    public string? PullRequestLabel => ShowDemoMetadata && Thread.Title == "差异视图的键盘导航"
        ? "#42  " + UiText.T("改进差异视图中的键盘焦点")
        : null;
    public bool HasWideHoverCard => Worktree is not null || HasBranchMismatch;
    public DateTimeOffset? SnoozedUntil { get; init; }
    internal SidebarSnoozeWakeClaim? SnoozeWakeClaim { get; init; }
    public string RestoreAction => UiText.T(SnoozedUntil is null ? "撤销收尾" : "唤醒会话");
    public bool IsUnread { get; init; }
    public bool HasPlanReady { get; init; }
    public int RunningSubagentCount { get; init; }
    public bool HasRunningSubagents => RunningSubagentCount > 0;
    public string RunningSubagentLabel => string.Format(System.Globalization.CultureInfo.CurrentCulture,
        UiText.IsEnglish ? (RunningSubagentCount == 1 ? "{0} subagent running" : "{0} subagents running") : "{0} 个子代理正在运行",
        RunningSubagentCount);

    public bool HasStatusCaption => HasPlanReady || IsRunning || IsUnread && Thread.Status is (ThreadStatus.Completed or ThreadStatus.Failed);
    public bool IsBatchSelected { get; init; }
    public bool HasPendingTitleInput { get; init; }
    // T3 card rows keep active/selected/actionable titles at full foreground.
    public bool IsTitleReceded => !IsSelected && !IsBatchSelected && !HasPendingTitleInput && !HasPlanReady &&
        (Thread.Status == ThreadStatus.Waiting ? !IsUnread :
            IsRunning || !IsUnread && (Thread.Status != ThreadStatus.Failed ||
                Thread.Turns.LastOrDefault()?.Execution?.UsageLimit is null));
    public string? GroupName { get; init; }
    public string ProjectLabel => GroupName ?? Project.Name;
}

// A projected row owns an observation, not just a timestamp. Keep reference
// identity even when a peer returns to the exact same displayed deadline.
internal sealed class SidebarSnoozeWakeClaim(ThreadRecord thread, ThreadUiState? state,
    DateTimeOffset deadline, AutoSettleSnoozeObservation? observation)
{
    public ThreadRecord Thread { get; } = thread;
    public ThreadUiState? State { get; } = state;
    public DateTimeOffset Deadline { get; } = deadline;
    public AutoSettleSnoozeObservation? Observation { get; } = observation;
}

public enum WorkspaceOverlay
{
    None, AddProject, NewThread, Tool
}

public sealed partial class MainWindowViewModel
{
    private const int ShelfInitialCount = 10;
    private const int ShelfPageCount = 25;

    private readonly string? _previewThreadId;

    public ObservableCollection<ThreadRecord> Threads { get; } = [];
    public ObservableCollection<ProjectOption> Projects { get; } = [];
    // Keep the original relative order available to pending park/advance requests.
    public ObservableCollection<ThreadRow> RecentThreads { get; } = [];
    public ObservableCollection<ThreadRow> VisibleRecentThreads { get; } = [];
    public ObservableCollection<ThreadRow> SnoozedThreads { get; } = [];
    public bool HasSnoozedThreads => SnoozedThreads.Count > 0;
    public ObservableCollection<ThreadRow> RunningThreads { get; } = [];
    public ObservableCollection<ThreadRow> SettledThreads { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverlayOpen), nameof(IsAddProjectOpen),
        nameof(IsNewThreadOpen), nameof(IsToolOpen), nameof(OverlayTitle))]
    private WorkspaceOverlay _overlay;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverlayTitle))]
    private string _toolName = "";

    [ObservableProperty]
    private string _toolDescription = "";

    [ObservableProperty]
    private bool _isRunningSectionOpen = true;

    [ObservableProperty]
    private bool _isSnoozedSectionOpen;

    [ObservableProperty]
    private bool _isSettledSectionOpen = true;

    private readonly Dictionary<string, ThreadUiState> _threadUiStates = [];
    private bool _creatingThread;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProjectDraftOpen))]
    private ProjectOption? _draftProject;

    public bool IsProjectDraftOpen => ActiveThread is null && DraftProject is not null;
    internal string? ComposerContextId => ActiveThread?.ThreadId ?? ProjectDraftId;
    private static string ProjectDraftKey(string projectId) => $"draft:{projectId}";
    private string? ProjectDraftId => DraftProject is { } project ? ProjectDraftKey(project.Id) : null;
    private ProjectOption? CurrentProject => ActiveThread is { } thread
        ? Projects.FirstOrDefault(item => item.Id == thread.ProjectId) : DraftProject;

    private readonly HashSet<string> _unreadThreads = [];
    private readonly HashSet<string> _archivedThreads = [];
    private readonly HashSet<string> _batchSelection = [];
    private bool _selectingSidebarRow;
    private readonly HashSet<string> _autoSettleDisabled = [];
    private readonly Dictionary<string, DateTimeOffset> _snoozes = [];
    private string[] _preferredProjectFilter = [];
    private string[] _projectFilter = [];
    private int _runningLimit = ShelfInitialCount;
    private int _settledLimit = ShelfInitialCount;

    public ObservableCollection<ThreadRow> VisibleRunningThreads { get; } = [];
    public ObservableCollection<ThreadRow> VisibleSettledThreads { get; } = [];

    public bool CanShowMoreRunning => RunningThreads.Count > VisibleRunningThreads.Count;
    public bool CanShowMoreSettled => SettledThreads.Count > VisibleSettledThreads.Count;
    public string RunningMoreLabel => ShowMoreLabel(RunningThreads.Count - VisibleRunningThreads.Count, ShelfPageCount);
    public string SettledMoreLabel => ShowMoreLabel(SettledThreads.Count - VisibleSettledThreads.Count, ShelfPageCount);
    public bool HasProjectFilter => _projectFilter.Length > 0;
    public bool IsBatchSelection => _batchSelection.Count > 0;
    public IEnumerable<ThreadRecord> SelectedThreads => Threads.Where(thread => _batchSelection.Contains(thread.ThreadId));

    [RelayCommand]
    private void ShowMoreRunning()
    {
        if (!CanShowMoreRunning) return;
        _runningLimit += ShelfPageCount;
        RefreshShelves();
    }

    [RelayCommand]
    private void ShowMoreSettled()
    {
        if (!CanShowMoreSettled) return;
        _settledLimit += ShelfPageCount;
        RefreshShelves();
    }

    [RelayCommand]
    private void ClearProjectFilter() => SetProjectFilter([]);

    public void ToggleProjectFilter(ThreadRecord thread)
    {
        if (IsProjectFilterAvailable(thread.ProjectId))
            SetProjectFilter(_projectFilter is [var only] && only == thread.ProjectId ? [] : [thread.ProjectId]);
    }

    internal bool IsInPreferredSidebarFilter(string id) => _preferredProjectFilter.Contains(id, StringComparer.Ordinal);

    internal bool IsOnlySidebarProject(string id) => _projectFilter is [var only] && only == id;

    internal void ApplySidebarProjectChecklist(IReadOnlySet<string> shownIds, IReadOnlySet<string> selectedIds) =>
        SetProjectFilter(SidebarProjectScope.ApplyChecklist(
            _preferredProjectFilter, shownIds, selectedIds, IsProjectFilterAvailable));

    private bool IsProjectInSidebarScope(string projectId) =>
        !HasProjectFilter || Array.BinarySearch(_projectFilter, projectId, StringComparer.Ordinal) >= 0;

    private bool IsProjectFilterAvailable(string projectId) =>
        Projects.Any(project => project.Id == projectId && !project.IsArchived);

    private void SetProjectFilter(string[] projectIds)
    {
        if (_preferredProjectFilter.SequenceEqual(projectIds, StringComparer.Ordinal)) return;
        try { PersistentEngine?.WriteSetting(SidebarProjectScope.SettingKey, SidebarProjectScope.WriteSelection(projectIds)); }
        catch (System.Data.Common.DbException exception)
        {
            // Keep the session responsive when SQLite cannot save a view preference.
            System.Diagnostics.Trace.TraceWarning("Could not save sidebar project scope: {0}", exception.ErrorCode);
        }
        _preferredProjectFilter = projectIds;
        UpdateThreadRows();
    }

    internal bool TryClearSidebarBatchSelection()
    {
        if (_batchSelection.Count == 0) return false;
        _batchSelection.Clear();
        RefreshSidebarAfterSelection();
        return true;
    }

    public void ToggleThreadSelection(ThreadRecord thread)
    {
        if (!IsInSidebarTagScope(thread.ThreadId)) return;
        if (!_batchSelection.Add(thread.ThreadId))
            _batchSelection.Remove(thread.ThreadId);
        UpdateThreadRows();
    }

    public bool AutoSettleEnabled(ThreadRecord thread) => !_autoSettleDisabled.Contains(thread.ThreadId);
    public bool IsSnoozed(ThreadRecord thread) => _snoozes.TryGetValue(thread.ThreadId, out var until) && until > DateTimeOffset.UtcNow;

    public void SetAutoSettle(ThreadRecord thread, bool enabled)
    {
        // Existing callers may hold an older record for the same loaded local
        // conversation. Resolve the current owner, but never reconstruct its
        // persisted UI state or write unrelated lifecycle metadata.
        var current = Threads.FirstOrDefault(item => item.ThreadId == thread.ThreadId);
        if (current is null || current.ProjectId != thread.ProjectId) return;
        TrySetSidebarAutoSettle(current, _threadUiStates.GetValueOrDefault(current.ThreadId), enabled);
    }

    private bool OwnsSidebarAutoSettleOwner(ThreadRecord thread, ThreadUiState? expectedState) =>
        !IsOrchestrationClosing && !IsScheduledWorker && !IsImportedPreview &&
        Threads.Any(item => ReferenceEquals(item, thread)) &&
        ReferenceEquals(_threadUiStates.GetValueOrDefault(thread.ThreadId), expectedState) &&
        thread.ImportedConversation is null && thread.LocalSideChatParentId is null &&
        IsAvailableLocalThread(thread) &&
        (PersistentEngine is null || !IsStaticPreview && thread.DeviceLabel == Environment.MachineName);

    private bool OwnsSidebarAutoSettleRow(ThreadRow row, ThreadUiState? expectedState) =>
        OwnsSidebarAutoSettleOwner(row.Thread, expectedState) &&
        Projects.Any(project => ReferenceEquals(project, row.Project) && !project.IsRemote && !project.IsArchived) &&
        (RecentThreads.Any(item => ReferenceEquals(item, row)) ||
         SnoozedThreads.Any(item => ReferenceEquals(item, row)) ||
         RunningThreads.Any(item => ReferenceEquals(item, row)) ||
         SettledThreads.Any(item => ReferenceEquals(item, row)) ||
         SearchResults.Any(item => ReferenceEquals(item.Row, row)));

    // A physical menu belongs to the exact mounted row, prior UI-state
    // instance, and alternative preference selected at that moment.
    internal Action? CaptureSidebarAutoSettle(ThreadRow row, bool enabled)
    {
        var expectedState = _threadUiStates.GetValueOrDefault(row.Thread.ThreadId);
        if (!OwnsSidebarAutoSettleRow(row, expectedState) || AutoSettleEnabled(row.Thread) == enabled) return null;
        return () =>
        {
            if (OwnsSidebarAutoSettleRow(row, expectedState))
                TrySetSidebarAutoSettle(row.Thread, expectedState, enabled);
        };
    }

    private void TrySetSidebarAutoSettle(ThreadRecord thread, ThreadUiState? expectedState, bool enabled)
    {
        if (!OwnsSidebarAutoSettleOwner(thread, expectedState) || AutoSettleEnabled(thread) == enabled) return;
        if (PersistentEngine is not { } store)
        {
            // In-memory demo preference has no durable or scheduler authority.
            ApplySidebarAutoSettlePreference(thread.ThreadId, enabled);
            UpdateThreadRows();
            return;
        }

        try
        {
            if (store.TrySetSidebarAutoSettle(thread, expectedState, enabled, out var applied))
            {
                var prior = expectedState ?? new ThreadUiState(false, false, false, null, true, null, null, null);
                if (applied is not null && applied == (prior with { AutoSettleEnabled = enabled }) &&
                    SameSidebarAutoSettleDeadline(applied.SnoozedUntil, prior.SnoozedUntil) &&
                    SameSidebarAutoSettleDeadline(applied.SettledAt, prior.SettledAt) &&
                    OwnsSidebarAutoSettleOwner(thread, expectedState))
                {
                    _threadUiStates[thread.ThreadId] = applied;
                    ApplySidebarAutoSettlePreference(thread.ThreadId, enabled);
                    UpdateThreadRows();
                }
                return;
            }

            // A failed stale choice never uses a fresh read to retry its write.
            // Only refresh fields that this same verified ordinary owner can
            // safely project without taking over a peer's lifecycle/checkout.
            if (!OwnsSidebarAutoSettleOwner(thread, expectedState) ||
                !store.TryReadSidebarAutoSettleState(thread, out var fresh) || fresh is null ||
                !OwnsSidebarAutoSettleOwner(thread, expectedState)) return;
            var baseline = expectedState ?? new ThreadUiState(false, false, false, null, true, null, null, null);
            if (fresh.IsPinned != baseline.IsPinned || fresh.IsSettled != baseline.IsSettled ||
                fresh.IsArchived != baseline.IsArchived || fresh.WorktreePath != baseline.WorktreePath ||
                !SameSidebarAutoSettleDeadline(fresh.SettledAt, baseline.SettledAt) ||
                fresh.SnoozedUntil is { } elapsed && elapsed <= DateTimeOffset.UtcNow)
                return;
            // A known current deadline can be projected as already stored; do
            // not synthesize a wake, clear, or new auto-settlement receipt.
            _threadUiStates[thread.ThreadId] = fresh;
            ApplySidebarAutoSettlePreference(thread.ThreadId, fresh.AutoSettleEnabled);
            DateTimeOffset? visibleDeadline = _snoozes.TryGetValue(thread.ThreadId, out var priorDeadline) ? priorDeadline : null;
            if (!SameSidebarAutoSettleDeadline(visibleDeadline, fresh.SnoozedUntil))
                ApplySidebarSnooze(thread.ThreadId, fresh.SnoozedUntil);
            UpdateThreadRows();
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            AppDiagnostics.Event("sidebar.auto_settle_preference_failed", error);
        }
    }

    private static bool SameSidebarAutoSettleDeadline(DateTimeOffset? left, DateTimeOffset? right) =>
        left is { } value ? right is { } expected && value.EqualsExact(expected) : right is null;

    private void ApplySidebarAutoSettlePreference(string id, bool enabled)
    {
        // A previously observed snooze generation cannot survive a changed
        // opt-out preference, even if the displayed deadline stayed identical.
        _sidebarSnoozeWakeClaims.Remove(id);
        if (enabled) _autoSettleDisabled.Remove(id);
        else _autoSettleDisabled.Add(id);
    }

    // Observe each newly projected owner once, without an SQLite read per
    // rerender. Excess or unreadable observations are held until a fresh
    // user click can refresh that one owner, never granted a broad fallback.
    private const int SidebarSnoozeObservationLimit = 64;
    private readonly Dictionary<string, SidebarSnoozeWakeClaim> _sidebarSnoozeWakeClaims = new(StringComparer.Ordinal);

    private void RefreshSidebarSnoozeWakeClaims(DateTimeOffset now)
    {
        foreach (var id in _sidebarSnoozeWakeClaims.Keys.Where(id =>
                     !_snoozes.TryGetValue(id, out var deadline) || deadline <= now).ToArray())
            _sidebarSnoozeWakeClaims.Remove(id);
        if (_snoozes.Count == 0) return;

        var remaining = SidebarSnoozeObservationLimit;
        var began = Stopwatch.GetTimestamp();
        foreach (var thread in Threads)
        {
            if (!_snoozes.TryGetValue(thread.ThreadId, out var deadline) || deadline <= now) continue;
            var state = _threadUiStates.GetValueOrDefault(thread.ThreadId);
            if (_sidebarSnoozeWakeClaims.TryGetValue(thread.ThreadId, out var current) &&
                ReferenceEquals(current.Thread, thread) && ReferenceEquals(current.State, state) &&
                current.Deadline.EqualsExact(deadline)) continue;

            var allowRead = remaining > 0 && Stopwatch.GetElapsedTime(began) < TimeSpan.FromMilliseconds(150);
            if (allowRead) remaining--;
            var observed = ObserveSidebarSnoozeWake(thread, state, deadline, allowRead);
            _sidebarSnoozeWakeClaims[thread.ThreadId] = observed;
            // A single SQLite read may hit its lock timeout. Never queue the
            // remaining observations behind that unavailable/stale store.
            if (allowRead && state?.SnoozedUntil is { } stateDeadline && stateDeadline.EqualsExact(deadline) && PersistentEngine is not null &&
                (observed.Observation is null || observed.Observation.Kind == AutoSettleSnoozeObservationKind.Denied))
                remaining = 0;
        }
    }

    private SidebarSnoozeWakeClaim ObserveSidebarSnoozeWake(ThreadRecord thread, ThreadUiState? state,
        DateTimeOffset deadline, bool allowRead)
    {
        AutoSettleSnoozeObservation? observation = null;
        if (allowRead && !IsOrchestrationClosing && !IsScheduledWorker && !IsImportedPreview &&
            PersistentEngine is { } store && state is { SnoozedUntil: { } stateDeadline } && stateDeadline.EqualsExact(deadline))
        {
            try { observation = store.ReadAutoSettleSnoozeObservation(thread, state); }
            catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { AppDiagnostics.Event("sidebar.snooze_observation_failed", error); }
        }
        return new(thread, state, deadline, observation);
    }

    private bool OwnsSidebarWakeRow(ThreadRow row, SidebarSnoozeWakeClaim claim) =>
        !IsOrchestrationClosing && !IsScheduledWorker && !IsImportedPreview &&
        claim.Deadline > DateTimeOffset.UtcNow && ReferenceEquals(row.SnoozeWakeClaim, claim) &&
        ReferenceEquals(row.Thread, claim.Thread) && Threads.Any(thread => ReferenceEquals(thread, claim.Thread)) &&
        ReferenceEquals(_sidebarSnoozeWakeClaims.GetValueOrDefault(claim.Thread.ThreadId), claim) &&
        ReferenceEquals(_threadUiStates.GetValueOrDefault(claim.Thread.ThreadId), claim.State) &&
        _snoozes.TryGetValue(claim.Thread.ThreadId, out var currentDeadline) && currentDeadline.EqualsExact(claim.Deadline) &&
        (RecentThreads.Any(item => ReferenceEquals(item, row)) ||
         SnoozedThreads.Any(item => ReferenceEquals(item, row)) ||
         RunningThreads.Any(item => ReferenceEquals(item, row)) ||
         SettledThreads.Any(item => ReferenceEquals(item, row)) ||
         SearchResults.Any(item => ReferenceEquals(item.Row, row)));

    internal void WakeSidebarRow(ThreadRow row)
    {
        if (row.SnoozedUntil is { } deadline && row.SnoozeWakeClaim is { } claim &&
            deadline.EqualsExact(claim.Deadline) && SnoozedThreads.Any(candidate => ReferenceEquals(candidate, row)) &&
            (IsSnoozedSectionOpen || row.IsSelected))
            TryWakeSidebarClaim(row, claim);
    }

    internal Action? CaptureSidebarWake(ThreadRow row)
    {
        if (row.SnoozeWakeClaim is not { } claim || !OwnsSidebarWakeRow(row, claim)) return null;
        return () => TryWakeSidebarClaim(row, claim);
    }

    private void TryWakeSidebarClaim(ThreadRow row, SidebarSnoozeWakeClaim claim)
    {
        if (!OwnsSidebarWakeRow(row, claim)) return;
        var thread = claim.Thread;
        var id = thread.ThreadId;
        var now = DateTimeOffset.UtcNow;
        if (PersistentEngine is not { } store)
        {
            // In-memory demo follows its existing explicit wake path, with no
            // durable automatic-settlement authority.
            TrySnooze(thread, null);
            return;
        }

        if (claim.State is { } state && claim.Observation is { } observation)
        {
            try
            {
                ThreadUiState? applied = null;
                if (observation.Kind == AutoSettleSnoozeObservationKind.Tracked &&
                    observation.Witness is { } witness)
                    applied = store.TryWakeAutoSettleSidebarThread(thread, state, witness, now);
                else if (observation.Kind == AutoSettleSnoozeObservationKind.Unsupported)
                    // The existing explicit legacy wake is a snooze-only CAS,
                    // never a broad write or an automatic-settlement receipt.
                    applied = store.TryWakeUnobservedSidebarThread(thread, state, now);

                if (applied is not null)
                {
                    _threadUiStates[id] = applied;
                    ApplySidebarSnooze(id, applied.SnoozedUntil);
                    UpdateThreadRows();
                    return;
                }
            }
            catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { AppDiagnostics.Event("sidebar.snooze_wake_failed", error); }
        }

        // A stale/unobserved/denied action cannot acquire the newer receipt
        // and use it in this click. Publish a new row observation for a
        // subsequent explicit action only.
        if (!OwnsSidebarWakeRow(row, claim)) return;
        var refreshed = ObserveSidebarSnoozeWake(thread, claim.State, claim.Deadline, allowRead: true);
        if (claim.State is { } prior && refreshed.Observation is
            { Kind: AutoSettleSnoozeObservationKind.Denied, State: { } fresh } &&
            (fresh with { SnoozedUntil = prior.SnoozedUntil }) == prior &&
            (fresh.SnoozedUntil is not { } freshDeadline || !freshDeadline.EqualsExact(claim.Deadline)))
        {
            // The store proved this same owner and all other UI fields, but
            // another actor changed the deadline. Only refresh the projected
            // state; no stale click may wake the newly displayed snooze.
            _threadUiStates[id] = fresh;
            ApplySidebarSnooze(id, fresh.SnoozedUntil);
        }
        else
            _sidebarSnoozeWakeClaims[id] = refreshed;
        UpdateThreadRows();
    }

    public void Snooze(ThreadRecord thread, DateTimeOffset? until) => TrySnooze(thread, until);

    private bool TrySnooze(ThreadRecord thread, DateTimeOffset? until)
    {
        var current = Threads.FirstOrDefault(item => item.ThreadId == thread.ThreadId);
        var now = DateTimeOffset.UtcNow;
        if (current is null || (until is { } deadline && deadline <= now)) return false;
        if (until is not null && (HasSidebarSnoozeApproval(current.ThreadId) ||
            _providerQuestions.GetValueOrDefault(current.ThreadId) is { Request.IsPending: true })) return false;
        var hadSnooze = _snoozes.TryGetValue(current.ThreadId, out var saved);
        if (hadSnooze ? saved == until : until is null) return false;

        // The ordinary direct/custom snooze route can establish a new exact
        // generation. The store returns the actual written state and witness
        // atomically; never promote a generic/Undo/usage-limit clear.
        if (until is { } observedDeadline && !IsStaticPreview && !IsImportedPreview &&
            !IsScheduledWorker && !IsOrchestrationClosing && PersistentEngine is { } store)
        {
            if (!ReferenceEquals(current, thread)) return false;
            try
            {
                var observation = store.TryWriteObservedAutoSettleSnooze(current,
                    _threadUiStates.GetValueOrDefault(current.ThreadId), observedDeadline, now);
                if (observation.Kind == AutoSettleSnoozeObservationKind.Denied) return false;
                if (observation.Kind == AutoSettleSnoozeObservationKind.Tracked)
                {
                    if (observation.State is not { } applied || observation.Witness is null ||
                        applied.SnoozedUntil is not { } appliedDeadline || !appliedDeadline.EqualsExact(observedDeadline)) return false;
                    _threadUiStates[current.ThreadId] = applied;
                    ApplySidebarSnooze(current.ThreadId, observedDeadline);
                    _sidebarSnoozeWakeClaims[current.ThreadId] = new(current, applied, observedDeadline, observation);
                    UpdateThreadRows();
                    return true;
                }
            }
            catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                AppDiagnostics.Event("sidebar.snooze_observed_write_failed", error);
                return false;
            }
        }

        if (!TryCommitThreadLifecycle(current, CaptureThreadUiState(current) with { SnoozedUntil = until })) return false;
        ApplySidebarSnooze(current.ThreadId, until);
        UpdateThreadRows();
        return true;
    }

    // A background completion and an explicit "mark unread" have different
    // owners. Only the former may be consumed by returning to the main window.
    private bool? _conversationWindowActive;
    internal bool IsConversationWindowForeground => _conversationWindowActive == true;
    private string? _pendingBackgroundVisit;

    internal void SetConversationWindowActive(bool? active)
    {
        if (_conversationWindowActive != active)
        {
            ++_sidebarParkForegroundVisit;
            _conversationWindowActive = active;
            OnPropertyChanged(nameof(IsConversationWindowForeground));
        }
        if (active != true || _pendingBackgroundVisit is not { } id || ActiveThread?.ThreadId != id ||
            IsRightPanelMaximized || IsOverlayOpen || IsSettingsOpen || _archivedThreads.Contains(id)) return;
        _pendingBackgroundVisit = null;
        if (_unreadThreads.Remove(id)) UpdateThreadRows();
    }

    private void NoteBackgroundCompletion(string id)
    {
        if (_conversationWindowActive == false && ActiveThread?.ThreadId == id &&
            !_archivedThreads.Contains(id) && _unreadThreads.Add(id))
            _pendingBackgroundVisit = id;
    }

    public void MarkUnread(ThreadRecord thread)
    {
        if (_pendingSidebarPark?.TargetId == thread.ThreadId) _pendingSidebarPark = null;
        if (_pendingBackgroundVisit == thread.ThreadId) _pendingBackgroundVisit = null;
        _unreadThreads.Add(thread.ThreadId);
        UpdateThreadRows();
    }

    public void RenameThread(ThreadRecord thread, string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return;
        // A menu may hold a snapshot from before the latest turn arrived.
        var index = Threads.ToList().FindIndex(item => item.ThreadId == thread.ThreadId);
        if (index < 0) return;
        var current = Threads[index];
        var nextTitle = title.Trim();
        PersistentEngine?.RenameThread(current.ThreadId, nextTitle);
        // Title metadata has already been committed. Publishing it must not
        // rewrite stale sidebar lifecycle preferences from this window.
        PublishSidebarThread(index, current with { Title = nextTitle });
    }

    public void SetPinned(ThreadRecord thread, bool pinned)
    {
        // A stale menu row never overwrites the current transcript or rank.
        var index = Threads.ToList().FindIndex(item => item.ThreadId == thread.ThreadId);
        if (index < 0) return;
        var current = Threads[index];
        if (current.IsPinned == pinned && (!pinned || !_snoozes.ContainsKey(current.ThreadId))) return;
        if (!pinned && TryHandleSidebarUnpin(index, current)) return;
        var next = current with { IsPinned = pinned, IsSettled = pinned ? false : current.IsSettled };
        var state = CaptureThreadUiState(next);
        if (!TryCommitThreadLifecycle(next, pinned ? state with { SnoozedUntil = null } : state)) return;
        if (pinned) ApplySidebarSnooze(current.ThreadId, null);
        PublishSidebarThread(index, next);
    }

    public void SetSettled(ThreadRecord thread, bool settled) => TrySetSettled(thread, settled);

    internal void ReopenSidebarThread(ThreadRow row)
    {
        if (IsOrchestrationClosing) return;
        var thread = row.Thread;
        var index = Threads.ToList().FindIndex(item => ReferenceEquals(item, thread));
        if (index < 0 || !thread.IsSettled) return;
        if (PersistentEngine is not { } sqlite || IsStaticPreview ||
            row.Project is not { IsRemote: false, IsArchived: false } ||
            !IsAvailableLocalThread(thread) || thread.IsPinned || row.IsRunning || row.HasPendingTitleInput ||
            row.SnoozedUntil is not null || thread.LocalSideChatParentId is not null ||
            thread.ImportedConversation is not null || thread.ForkedFrom is not null || thread.IsBorrowedWorktree ||
            thread.Status is not (ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or
                ThreadStatus.Failed or ThreadStatus.Cancelled) ||
            _threadUiStates.GetValueOrDefault(thread.ThreadId) is not
                { IsSettled: true, IsPinned: false, IsArchived: false, SnoozedUntil: null, SettledAt: { } stamp })
        {
            // Legacy or unsupported rows retain ordinary restore behavior.
            TrySetSettled(thread, false);
            return;
        }

        ThreadUiState? reopened;
        try
        {
            if (!sqlite.TryReopenSidebarThread(thread, stamp, DateTimeOffset.UtcNow, out reopened) ||
                reopened is null) return;
        }
        catch (DbException error)
        {
            AppDiagnostics.Event("sidebar.explicit_reopen_failed", error);
            return;
        }

        // Rejected optimistic writes must never fall through to the broad
        // legacy writer, which cannot check what a peer window changed.
        _threadUiStates[thread.ThreadId] = reopened;
        PublishSidebarThread(index, thread with { IsSettled = false });
    }

    private bool TrySetSettled(ThreadRecord thread, bool settled)
    {
        var index = Threads.ToList().FindIndex(item => item.ThreadId == thread.ThreadId);
        if (index < 0) return false;
        var current = Threads[index];
        if (current.IsSettled == settled && (!settled || !_snoozes.ContainsKey(current.ThreadId))) return false;
        var next = current with { IsSettled = settled, IsPinned = settled ? false : current.IsPinned };
        var state = CaptureThreadUiState(next);
        if (!TryCommitThreadLifecycle(next, settled ? state with { SnoozedUntil = null } : state)) return false;
        if (settled) ApplySidebarSnooze(current.ThreadId, null);
        PublishSidebarThread(index, next);
        if (settled && !current.IsSettled) RunProjectSettleActions(current);
        return true;
    }

    private bool TryCommitThreadLifecycle(ThreadRecord thread, ThreadUiState state)
    {
        if (PersistentEngine is not { } sqlite) return true;
        try { sqlite.WriteThreadUiStates([KeyValuePair.Create(thread.ThreadId, state)]); }
        catch (System.Data.Common.DbException error)
        {
            AppDiagnostics.Event("sidebar.thread_lifecycle_write_failed", error);
            return false;
        }
        _threadUiStates[thread.ThreadId] = state;
        return true;
    }

    private void ApplySidebarSnooze(string threadId, DateTimeOffset? until)
    {
        _sidebarSnoozeWakeClaims.Remove(threadId);
        if (until is { } deadline) _snoozes[threadId] = deadline;
        else if (!_snoozes.Remove(threadId)) return;
        ScheduleThreadSnoozeExpiry();
    }

    private void ReplaceSidebarThread(ThreadRecord thread)
    {
        var index = Threads.ToList().FindIndex(item => item.ThreadId == thread.ThreadId);
        if (index < 0)
            return;
        Threads[index] = thread;
        PersistThreadUiState(thread);
        PublishSidebarThread(index, thread);
    }

    private void PublishSidebarThread(int index, ThreadRecord thread)
    {
        if (_sidebarUnpinClaim is { } unpin && unpin.Thread.ThreadId == thread.ThreadId &&
            !ReferenceEquals(unpin.Thread, thread)) SetSidebarUnpinClaim(null);
        if (Threads[index] != thread) Threads[index] = thread;
        if (ActiveThread?.ThreadId == thread.ThreadId)
            ActiveThread = thread;
        if (SideThread?.ThreadId == thread.ThreadId)
            SideThread = thread;
        UpdateThreadRows();
    }

    private bool HasArchiveBlockingRun(ThreadRecord thread) =>
        HasRunningAgentChildren(thread.ThreadId) || (thread.Status switch
        {
            ThreadStatus.Preparing or ThreadStatus.Starting or ThreadStatus.Running => true,
            // Queued by itself does not mean a provider run has been assigned.
            ThreadStatus.Queued => _liveRuns.ContainsKey(thread.ThreadId) || _simulatedRuns.ContainsKey(thread.ThreadId),
            _ => false,
        });

    public void RemoveThreads(IEnumerable<ThreadRecord> threads, bool archive) =>
        RemoveThreads(threads, archive, onSidebarArchive: null);

    private void RemoveThreads(IEnumerable<ThreadRecord> threads, bool archive, Action<string>? onSidebarArchive)
    {
        // The confirmation can outlive a renamed row or an arriving turn.
        // Resolve the latest record by ID, never remove a stale record instance.
        var changed = false;
        string? deletedActiveProject = null;
        foreach (var id in threads.Select(thread => thread.ThreadId).Distinct(StringComparer.Ordinal).ToArray())
        {
            if (Threads.FirstOrDefault(thread => thread.ThreadId == id) is not { } current ||
                (archive && (_archivedThreads.Contains(id) || HasArchiveBlockingRun(current))))
                continue;

            string? archiveToken = null;
            if (archive && onSidebarArchive is not null && PersistentEngine is { } sqlite)
            {
                var state = CaptureThreadUiState(current) with
                {
                    IsArchived = true,
                    SettledAt = _threadUiStates.GetValueOrDefault(id)?.SettledAt ?? DateTimeOffset.UtcNow
                };
                try { archiveToken = sqlite.TryArchiveSidebarThreadUiState(id, current.ProjectId, state); }
                catch (DbException) { continue; }
                if (archiveToken is null) continue;
                _threadUiStates[id] = state;
            }

            _batchSelection.Remove(id);
            CancelThreadDeliveries(id);
            CancelOwnedProjectActionTerminals(current.ProjectId, id);
            if (archive)
            {
                _archivedThreads.Add(id);
                if (archiveToken is null) PersistThreadUiState(current);
                else onSidebarArchive?.Invoke(archiveToken);
            }
            else
            {
                PersistentEngine?.DeleteThread(id);
                _threadUiStates.Remove(id);
                _archivedThreads.Remove(id);
                if (_snoozes.Remove(id)) ScheduleThreadSnoozeExpiry();
                Threads.Remove(current);
            }
            if (ActiveThread?.ThreadId == id)
            {
                if (!archive) deletedActiveProject = current.ProjectId;
                ActiveThread = null;
            }
            if (SideThread?.ThreadId == id)
                SideThread = null;
            if (!archive)
            {
                _drafts.Remove(id);
                _pendingPickerSelections.Remove(id);
                _draftAttachments.Remove(id);
                _replyDrafts.Remove(id);
                _queues.Remove(id);
            }
            changed = true;
        }
        if (!changed) return;
        if (!IsProjectDraftOpen && ActiveThread is null)
        {
            // Removing a parent can change a still-loaded child's visibility.
            if (_sidebarHiddenTags.Length > 0) RefreshSidebarTagMembership();
            ActiveThread = deletedActiveProject is { } project
                ? Threads.Where(thread => thread.ProjectId == project && IsSidebarRootThread(thread) &&
                        !thread.IsSettled && !IsSnoozed(thread))
                    .OrderByDescending(thread => thread.IsPinned).FirstOrDefault()
                // Archive/Undo retains its previous selection semantics.
                : Threads.FirstOrDefault(thread => !_archivedThreads.Contains(thread.ThreadId) &&
                    !IsHiddenBySidebarTags(thread.ThreadId));
        }
        UpdateThreadRows();
        if (!archive && Settings.ScheduledTasks is { } scheduled && PersistentEngine is { } engine &&
            File.Exists(engine.DatabasePath + ".schedules.db"))
            _ = scheduled.RefreshAsync(quiet: true);
    }

    public bool CanMoveThread(ThreadRecord source, ThreadRecord target) =>
        source.ThreadId != target.ThreadId && !source.IsSettled && !target.IsSettled &&
        !IsRunning(source) && !IsRunning(target) && (!source.IsPinned || target.IsPinned) &&
        (!HasProjectFilter || source.ProjectId == target.ProjectId &&
            IsOrderableInCurrentShelf(source) && IsOrderableInCurrentShelf(target)) &&
        (!HasSidebarTagFilter || OrderingGroup(source) == OrderingGroup(target) &&
            IsOrderableInCurrentShelf(source) && IsOrderableInCurrentShelf(target));

    public bool MoveThread(ThreadRecord source, ThreadRecord target, bool insertAfter)
    {
        if (!CanMoveThread(source, target))
            return false;

        // Moving an active item into the pinned shelf also pins it. Use IDs because
        // the row snapshot may have been replaced while a drag is in progress.
        var current = Threads.FirstOrDefault(thread => thread.ThreadId == source.ThreadId);
        var destination = Threads.FirstOrDefault(thread => thread.ThreadId == target.ThreadId);
        if (current is null || destination is null || !CanMoveThread(current, destination))
            return false;

        var before = Threads.ToArray();
        var moved = current with { IsPinned = destination.IsPinned };
        var group = OrderingGroup(current);
        var sameGroup = group == OrderingGroup(destination);
        if ((sameGroup || HasProjectFilter) && IsOrderableInCurrentShelf(current) && IsOrderableInCurrentShelf(destination))
        {
            // Preserve the occupied slots of other groups. They keep their
            // ranks and visual interleaving; only this group's occupants move.
            var slots = Enumerable.Range(0, before.Length)
                .Where(index => (!HasProjectFilter || before[index].ProjectId == current.ProjectId) &&
                    (!sameGroup || OrderingGroup(before[index]) == group) && IsOrderableInCurrentShelf(before[index])).ToArray();
            var occupants = slots.Select(index => before[index]).ToList();
            occupants.Remove(current);
            occupants.Insert(occupants.IndexOf(destination) + (insertAfter ? 1 : 0), moved);
            for (var i = 0; i < slots.Length; i++)
                if (Threads[slots[i]] != occupants[i])
                    Threads[slots[i]] = occupants[i];
        }
        else
        {
            // Deliberate cross-group drops retain the previous placement and
            // ordinary-to-pinned promotion behavior.
            Threads.Remove(current);
            Threads.Insert(Threads.IndexOf(destination) + (insertAfter ? 1 : 0), moved);
        }
        PersistThreadOrder(before, promotedThreadId: !current.IsPinned && moved.IsPinned ? moved.ThreadId : null,
            rankProjectId: HasProjectFilter ? current.ProjectId : null);
        if (ActiveThread?.ThreadId == moved.ThreadId)
            ActiveThread = moved;
        UpdateThreadRows();
        return true;
    }

    private int OrderingGroup(ThreadRecord thread) => thread.IsPinned ? 0 : IsSnoozed(thread) ? 1 : 2;

    private bool IsSidebarRootThread(ThreadRecord thread) =>
        _delegations.FindByChild(thread.ThreadId) is null &&
        IsInSidebarProjectAndArchiveScope(thread) && IsInSidebarTagScope(thread.ThreadId);

    private bool IsOrderableInCurrentShelf(ThreadRecord thread) => !thread.IsSettled && !IsRunning(thread) &&
        IsSidebarRootThread(thread);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCreateThread))]
    private ProjectOption? _newThreadProject;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCreateThread))]
    private ProviderInstanceInfo? _newThreadProvider;

    [ObservableProperty]
    private string _newThreadPrompt = "";

    [ObservableProperty]
    private string? _newThreadBranch;

    partial void OnNewThreadProjectChanged(ProjectOption? value)
    {
        if (!ReferenceEquals(value, _newThreadExecutionRoute?.Project)) _newThreadExecutionRoute = null;
        var previous = _restoringNewThreadDraft;
        _restoringNewThreadDraft = true;
        try
        {
            OnPropertyChanged(nameof(NewThreadProviders));
            if (IsNewThreadOpen) RestoreNewThreadDraft(value);
        }
        finally { _restoringNewThreadDraft = previous; }
    }

    private IEnumerable<ProviderInstanceInfo> ProvidersForProject(ProjectOption? project) => Providers.Where(provider =>
        project?.Configuration.IsProviderDisabled(provider.InstanceId) != true &&
        (project is not { IsRemote: true } || provider.Configuration?.RemoteHost == project.Configuration.RemoteHost));

    public IEnumerable<ProviderInstanceInfo> NewThreadProviders => ProvidersForProject(NewThreadProject)
        .Where(provider => HasUsablePickerModels(provider) &&
            (_newThreadExecutionRoute is not { } route || ProviderMatchesExecutionRoute(provider, route)));

    private void SelectNewThreadProvider()
    {
        var candidates = NewThreadProviders.ToArray();
        var preferred = NewThreadProject?.Configuration.DefaultModel;
        var preferences = NewThreadProject is { } project ? CurrentNewThreadPreferences(project) : null;
        var previous = _restoringNewThreadDraft;
        _restoringNewThreadDraft = true;
        try
        {
            NewThreadProvider = (preferences is null ? null : candidates.FirstOrDefault(preferences.MatchesProviderIdentity))
                ?? candidates.FirstOrDefault(provider => provider.InstanceId == preferred?.InstanceId && provider.Driver == preferred.Driver &&
                    provider.Models.Any(model => model.Id == preferred.ModelId))
                ?? (SelectedProvider is { } selected && candidates.Contains(selected) ? selected : candidates.FirstOrDefault());
        }
        finally { _restoringNewThreadDraft = previous; }
    }

    public bool CanCreateThread => !_creatingThread && NewThreadWorktreeOptions?.WorktreeBlocked != true &&
        NewThreadProject is { } project && NewThreadProvider is { } provider &&
        !project.Configuration.IsProviderDisabled(provider.InstanceId) && HasUsablePickerModels(provider) &&
        (_newThreadExecutionRoute is not { } route || (ExecutionRouteIsAvailable(route) && ProviderMatchesExecutionRoute(provider, route)));
    public IEnumerable<ProviderInstanceInfo> SessionProviders => ProvidersForProject(CurrentProject).Where(provider => provider.Models.Count > 0);
    public bool IsOverlayOpen => Overlay != WorkspaceOverlay.None;
    public bool IsAddProjectOpen => Overlay == WorkspaceOverlay.AddProject;
    public bool IsNewThreadOpen => Overlay == WorkspaceOverlay.NewThread;
    public bool IsToolOpen => Overlay == WorkspaceOverlay.Tool;
    public string OverlayTitle => Overlay switch
    {
        WorkspaceOverlay.AddProject => UiText.T("添加项目"),
        WorkspaceOverlay.NewThread => UiText.T("新建会话"),
        WorkspaceOverlay.Tool => ToolName,
        _ => ""
    };

    [RelayCommand]
    private void OpenAddProject() => Overlay = WorkspaceOverlay.AddProject;

    [RelayCommand]
    private void OpenNewThread() => ShowNewThreadDraft(PreferredNewThreadProject());

    private ProjectOption? PreferredNewThreadProject()
    {
        // Older desktop versions seeded the launch directory as a default
        // workspace. Preserve its history without naming it as a new target.
        var current = CurrentProject is { IsArchived: false, Id: not "default-workspace" } viewed ? viewed : null;
        var available = AvailableProjects.Where(project => project.Id != "default-workspace");
        if (IsScratchDraft) return current;
        // On a cold start the sidebar may not have built its rows yet.
        var scope = SidebarProjectScope.ResolveSelection(_preferredProjectFilter, IsProjectFilterAvailable);
        if (scope is [var projectId] && available.FirstOrDefault(project => project.Id == projectId) is { } scoped)
            return current is not null && current.GroupKey == scoped.GroupKey ? current : scoped;
        if (current is not null) return current;
        var visible = scope.Length == 0 ? available : available.Where(project => scope.Contains(project.Id, StringComparer.Ordinal));
        if (LastLocalStartProject(visible, includeScratch: scope.Length == 0) is { } remembered) return remembered;
        // Retain the normal first choice when eligible. Narrowing a multi-project
        // scope must not silently promote a different remote target.
        var fallback = available.FirstOrDefault();
        return scope.Length == 0 || fallback is not null && scope.Contains(fallback.Id, StringComparer.Ordinal)
            ? fallback : visible.FirstOrDefault(project => !project.IsRemote);
    }

    internal bool CanOpenPaletteDraft(ProjectOption project) => !IsOverlayOpen && !_creatingThread &&
        project is { IsRemote: false, IsArchived: false } && Projects.Contains(project) && NewThreadProjectOptions.Contains(project);

    internal void OpenPaletteDraft(ProjectOption project)
    {
        // The modal result can arrive after removal or replacement. Never substitute another checkout.
        if (!CanOpenPaletteDraft(project)) return;
        // A previously saved advanced form has separate provider/worktree
        // preferences. Restore it rather than overwrite it with a fresh draft.
        try
        {
            if (PersistentEngine?.ReadNewThreadDraft(project.Id) is not null) ShowNewThreadDraft(project);
            else _ = OpenConversationStartForAsync(project);
        }
        catch (DbException) { ShowNewThreadDraft(project); }
    }

    private void ShowNewThreadDraft(ProjectOption? project)
    {
        NewThreadProject = project;
        if (!IsNewThreadOpen) RestoreNewThreadDraft(NewThreadProject);
        Overlay = WorkspaceOverlay.NewThread;
    }

    [RelayCommand]
    private void CloseOverlay()
    {
        if (IsNewThreadOpen) FlushNewThreadDraft();
        Overlay = WorkspaceOverlay.None;
    }

    [RelayCommand]
    private void ShowTool(string tool)
    {
        if (tool == "Pull requests")
        {
            SelectInspectorTab("PR");
            return;
        }
        var settingsPage = tool switch
        {
            "Issues" => "Issues",
            "定时任务" => "Scheduled Tasks", "用量" => "Usage", _ => null
        };
        if (settingsPage is not null)
        {
            Settings.OpenPage(settingsPage);
            IsSettingsOpen = true;
            return;
        }
        ToolName = tool;
        ToolDescription = tool switch
        {
            "Pull requests" => "当前项目尚未关联 Pull Request。",
            "Issues" => "当前项目尚未关联 Issue。",
            "定时任务" => "当前项目没有定时任务。",
            "用量" => "Codex · 当前会话尚无用量记录。",
            _ => ""
        };
        Overlay = WorkspaceOverlay.Tool;
    }

    internal static string ProjectBrowserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    internal string? ResolveProjectDirectory(string path) => NormalizeProjectDirectory(path, CurrentProject?.Location);

    private static string? NormalizeProjectDirectory(string path, string? basePath = null)
    {
        if (string.IsNullOrWhiteSpace(path) || WorkspaceFolderPaste.IsNetwork(path))
            return null;

        if (path[0] == '~' && (path.Length == 1 || Path.EndsInDirectorySeparator(path[..2])))
        {
            var home = ProjectBrowserHome;
            if (home.Length == 0)
                return null;
            path = home + path[1..];
        }

        if (!OperatingSystem.IsWindows() && (path.StartsWith("\\\\", StringComparison.Ordinal) ||
                path.Length > 1 && char.IsAsciiLetter(path[0]) && path[1] == ':'))
            return null;

        try
        {
            if (Path.IsPathFullyQualified(path))
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!Path.IsPathRooted(path) && !path.Contains("://", StringComparison.Ordinal) &&
                basePath is not null && Path.IsPathFullyQualified(basePath))
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, basePath));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }

        return null;
    }

    internal Func<string, CancellationToken, Task<bool>>? LocalProjectContainerProbe { get; set; }

    internal async Task<string?> AddLocalProjectAsync(string path, Func<bool> isCurrent)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "请输入文件夹路径。";
        if (ResolveProjectDirectory(path) is not { } location || !Directory.Exists(location))
            return "请选择一个现有的本地文件夹。";

        var isWorktreeContainer = await (LocalProjectContainerProbe ?? LiberCode.Core.Git.LocalWorktreeContainer.IsContainerAsync)
            (location, _hostLifetime.Token);
        if (!isCurrent()) return null;
        if (isWorktreeContainer)
            return "此文件夹不是工作树。请添加其中一个工作树作为项目。";

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var project = Projects.FirstOrDefault(item =>
            !item.IsRemote && string.Equals(NormalizeProjectDirectory(item.Location), location, comparison));
        if (project is null)
        {
            var id = Guid.NewGuid().ToString("N");
            try
            {
                if (PersistentEngine is { } store && !store.TryRegisterLocalProject(id, location, out var conflict))
                    return conflict is not null ? "此文件夹已由其他窗口添加。请重新打开工作区。" : "无法保存项目。请重试。";
            }
            catch (System.Data.Common.DbException)
            {
                return "无法保存项目。请重试。";
            }
            project = AddProjectOption(id, ProjectNameFromLocation(location), "local", location);
        }
        if (project.IsArchived)
        {
            try { SaveProjectConfiguration(project, project.Configuration with { Archived = false }); }
            catch (UnreadableProjectSettingsException error) { return error.Message; }
        }
        if (_preferredProjectFilter.Length == 1 && _projectFilter is [var only] && only != project.Id)
            ClearProjectFilter();

        if (IsProjectDraftOpen)
        {
            // The folder chooser is also the start page's Add project action.
            // A failed guarded move keeps both drafts and the originating page.
            if (!await OpenConversationStartForAsync(project, stillAllowed: isCurrent) && isCurrent())
                return AttachmentFeedback.Length > 0 ? AttachmentFeedback : UiText.T("无法打开本地工作区，原草稿已保留。");
            return null;
        }

        if (!HasProjectComposerDraft(project) &&
            Threads.Where(thread => thread.ProjectId == project.Id && !thread.IsSettled &&
                !_archivedThreads.Contains(thread.ThreadId) && !IsHiddenBySidebarTags(thread.ThreadId) &&
                _delegations.FindByChild(thread.ThreadId) is null)
            .OrderByDescending(thread => thread.LastActivityAt).FirstOrDefault() is { } recent)
            SelectThread(recent);
        else
            OpenProjectDraft(project);
        return null;
    }

    private void OpenProjectDraft(ProjectOption project)
    {
        DisplayProjectDraft(project);
        RememberLocalStartProject(project);
    }

    private void DisplayProjectDraft(ProjectOption project)
    {
        var previous = ComposerContextId;
        // Visiting a thread retains DraftProject, so returning to that same draft
        // does not fire OnDraftProjectChanged. Recheck cached eligibility here too.
        if (ReferenceEquals(DraftProject, project)) ShowComposerWorktreeOptions(project);
        else DraftProject = project;
        if (ActiveThread is not null)
            ActiveThread = null;
        else if (previous != ComposerContextId)
        {
            DismissComposerSuggestions();
            _suggestionText = null;
            _activeComposerCapabilities = ProviderComposerCapabilities.Empty;
            if (previous is not null || ComposerText.Length == 0 && Attachments.Count == 0 && ReplyDraft is null)
                RestoreComposerDraft(previous, ComposerContextId);
            RefreshInspector(switchedThread: true);
        }
        if (previous != ComposerContextId)
        {
            ApplyProjectDefaultModel(project.Configuration.DefaultModel, ReadMovedProjectDraftModel(project.Id));
            if (IsModelPickerOpen) RefreshPicker();
        }
        CloseOverlay();
    }

    private static string ProjectNameFromLocation(string location)
    {
        var name = location.TrimEnd('/', '\\').Split('/', '\\', ':')[^1];
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) && name.Length > 4)
            return name[..^4];
        return name.Length == 0 ? location : name;
    }

    private int _threadSelectionRequest;
    private (int Request, InlineFileReference File, Task<bool> Completion)? _threadSelectionFlush;

    // Selection already acquires this request before awaiting the inspector
    // save. A newer input intent retires only its optional open-drawer focus,
    // not the save, navigation itself, or an explicitly remembered terminal.
    private int _dismissedDrawerEntry;
    internal void DismissDrawerEntry() => _dismissedDrawerEntry = _threadSelectionRequest;
    internal int? DrawerEntryRequest => _dismissedDrawerEntry == _threadSelectionRequest ? null : _threadSelectionRequest;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectThreadAsync(ThreadRecord? thread) => SelectThreadAfterDraftAsync(thread, fromSidebar: false);

    internal Task<bool> SelectSidebarThread(ThreadRow row) => SelectThreadAfterDraftAsync(row.Thread, fromSidebar: true);

    private Task<bool> SelectThreadAfterDraftAsync(ThreadRecord? thread, bool fromSidebar, Func<bool>? stillAvailable = null)
    {
        if (thread is null) return Task.FromResult(false);
        return SelectWorkspaceDestinationAfterDraftAsync(() => ActiveThread?.ThreadId == thread.ThreadId, () =>
        {
            if (stillAvailable is not null && !stillAvailable()) return false;
            SelectThread(thread, fromSidebar, explicitEntry: true);
            RememberLocalStartProject(CurrentProject);
            return true;
        });
    }

    private async Task<bool> SelectWorkspaceDestinationAfterDraftAsync(Func<bool> isCurrent, Func<bool> commit)
    {
        var selection = ++_threadSelectionRequest;
        // Choosing the current conversation cancels the pending destination
        // without rebuilding the editor while its save is still in progress.
        if (isCurrent() && _threadSelectionFlush is not null)
            return true;
        if (!isCurrent() && IsInspectorTextEditing &&
            ActiveInspectorFile is { } active)
        {
            var owner = CaptureInspectorEditKey();
            // Multiple navigation requests share one save. Only the latest
            // destination can win; a conflict blocks every pending request.
            if (_threadSelectionFlush is not { } flush || flush.Request != _inspectorOpenFileRequest ||
                flush.File != active)
            {
                flush = (++_inspectorOpenFileRequest, active, FlushInspectorTextBeforeCloseAsync(active));
                _threadSelectionFlush = flush;
            }
            try
            {
                if (!await flush.Completion || selection != _threadSelectionRequest ||
                    flush.Request != _inspectorOpenFileRequest ||
                    owner != CaptureInspectorEditKey() || active != ActiveInspectorFile) return false;
            }
            finally
            {
                if (_threadSelectionFlush?.Completion == flush.Completion)
                    _threadSelectionFlush = null;
            }
        }
        return commit();
    }

    internal event Action<string>? SidebarRouteRevealRequested;
    internal event Action? DrawerVisitLeaving;

    // Only a committed user selection may request drawer focus. Hydration,
    // passive snapshots, automatic navigation and repeated selections may not.
    internal (string ThreadId, int Request)? ExplicitDrawerEntry { get; private set; }

    internal bool CanEnterLocalDrawer(TerminalTab tab) =>
        IsTerminalOpen && !IsRightPanelMaximized && !(IsRightPanelOpen && IsInspectorTerminal) &&
        !IsOrchestrationClosing && !IsSettingsOpen && !IsOverlayOpen && !IsModelPickerOpen &&
        !HasProviderQuestion && !HasPendingPreviewAction && !IsThreadFindOpen &&
        ActiveThread is { IsSettled: false, LocalSideChatParentId: null, ImportedConversation: null } thread &&
        IsAvailableLocalThread(thread) && ReferenceEquals(ActiveTerminal, tab) && Terminals.Contains(tab) &&
        tab is { RemoteHost: null, LifecycleRoute: null, InteractiveRoute: { Host: null } route } &&
        route.ThreadId == thread.ThreadId && CanFocusInspectorTerminal(tab);

    private void SelectThread(ThreadRecord thread, bool fromSidebar = false, bool explicitEntry = false)
    {
        if (_pendingBackgroundVisit == thread.ThreadId) _pendingBackgroundVisit = null;
        _unreadThreads.Remove(thread.ThreadId);
        _batchSelection.Clear();
        var current = Threads.FirstOrDefault(item => item.ThreadId == thread.ThreadId);
        var sameThread = ActiveThread?.ThreadId == thread.ThreadId;
        if (current is null)
            Threads.Add(thread);
        var wasSelectingSidebarRow = _selectingSidebarRow;
        var previousEntry = ExplicitDrawerEntry;
        ExplicitDrawerEntry = explicitEntry && !sameThread && current is not null && DrawerEntryRequest is { } request
            ? (thread.ThreadId, request) : null;
        _selectingSidebarRow = fromSidebar && current is not null;
        try
        {
            ActiveThread = current ?? thread;
            if (sameThread) RefreshSidebarAfterSelection();
        }
        finally
        {
            _selectingSidebarRow = wasSelectingSidebarRow;
            ExplicitDrawerEntry = previousEntry;
        }
        CloseOverlay();
        if (!fromSidebar && !sameThread && ActiveThread?.ThreadId == thread.ThreadId)
        {
            // Only a committed route can widen the project scope. A mount, a
            // repeated selection or a filtered search must not erase a preference.
            // Rebuild before requesting the scroll: the row does not exist yet.
            if (current is not null && !IsSearchingThreads && !HasSidebarTagScope &&
                !IsProjectInSidebarScope(current.ProjectId) && IsAvailableLocalThread(current))
                ClearProjectFilter();
            SidebarRouteRevealRequested?.Invoke(thread.ThreadId);
        }
    }

    [RelayCommand]
    private void NewThread() => _ = CreateWorkspaceThreadAsync();

    private async Task CreateWorkspaceThreadAsync()
    {
        if (_creatingThread)
            return;
        var project = NewThreadProject;
        var chosen = NewThreadProvider;
        var executionRoute = _newThreadExecutionRoute;
        if (executionRoute is not null && !ExecutionRouteIsAvailable(executionRoute)) return;
        var provider = chosen is null ? null : NewThreadProviders.FirstOrDefault(candidate =>
            candidate.InstanceId == chosen.InstanceId && candidate.Driver == chosen.Driver &&
            string.Equals(candidate.Configuration?.RemoteHost ?? "", chosen.Configuration?.RemoteHost ?? "", StringComparison.Ordinal));
        if (project is not { IsArchived: false } || provider is null || ChooseNewThreadModel(project, provider) is not { } selection)
            return;
        var projectConfiguration = project.Configuration;
        var projectSnapshot = new ProjectOption(project.Id, project.Name, project.Device, project.Location,
            project.CustomIcon, projectConfiguration);
        if (executionRoute is null) FlushNewThreadDraft();
        if (NewThreadWorktreeOptions?.WorktreeBlocked == true) return;
        var draftText = NewThreadPrompt;
        var draftRevision = _shownNewThreadDraftRevision;
        var title = TitleFromPrompt(draftText.Trim());
        var context = _newThreadDraftContext;
        var editVersion = _newThreadDraftEditVersion;
        bool IsOriginalContext() => IsNewThreadOpen && context == _newThreadDraftContext && ReferenceEquals(NewThreadProject, project);
        var options = NewThreadWorktreeOptions;
        var capturedBranch = NewThreadBranch;
        var capturedWorkspace = options?.WorkspaceOverride;
        var capturedBase = options?.BaseBranchOverride;
        bool IsExactExecutionRoute() => executionRoute is not null && IsOriginalContext() &&
            editVersion == _newThreadDraftEditVersion && ReferenceEquals(executionRoute, _newThreadExecutionRoute) &&
            ReferenceEquals(project.Configuration, projectConfiguration) && ExecutionRouteIsAvailable(executionRoute) &&
            ReferenceEquals(NewThreadWorktreeOptions, options) && NewThreadBranch == capturedBranch &&
            options?.WorkspaceOverride == capturedWorkspace && options?.BaseBranchOverride == capturedBase &&
            ReferenceEquals(NewThreadProvider, provider) && NewThreadProviders.Contains(provider) &&
            ProviderMatchesExecutionRoute(provider, executionRoute) && ChooseNewThreadModel(project, provider) == selection;

        _creatingThread = true;
        OnPropertyChanged(nameof(CanCreateThread));
        OnPropertyChanged(nameof(CanChooseNewThreadExecutionEnvironment));
        try
        {
            if (executionRoute is not null)
            {
                if (!IsExactExecutionRoute()) return;
                if (executionRoute.Host.Length > 0 && options is not null)
                    await options.LoadAsync(_hostLifetime.Token);
                if (!IsExactExecutionRoute() || options?.WorktreeBlocked == true) return;
                FlushNewThreadDraft();
                draftRevision = _shownNewThreadDraftRevision;
            }
            var requestedBranch = NewThreadBranch ?? options?.BaseBranchOverride;
            var workspaceOverride = NewThreadBranch is null ? options?.WorkspaceOverride : true;
            var repositories = options?.SelectedRepositories;
            if (workspaceOverride != false && (workspaceOverride == true || options?.UsesWorktree == true) &&
                options?.RestoringRepositorySelection == true)
                throw new InvalidOperationException(UiText.IsEnglish
                    ? "The saved repositories could not be verified yet. Reopen the dialog to load them before creating a worktree."
                    : "暂未能验证已保存的仓库，请重新打开窗口并等仓库加载完成再创建工作树。");
            if (CurrentNewThreadPreferences(project) is { } saved && saved.MatchesProviderIdentity(provider) &&
                !saved.MatchesProvider(provider))
            {
                _shownNewThreadPreferences = saved with { Selection = null, ProviderHost = null };
                QueueNewThreadDraft();
                FlushNewThreadDraft();
                throw new InvalidOperationException(UiText.IsEnglish
                    ? "The saved model is no longer available. The draft was kept; reopen to review the available provider."
                    : "已保存的模型不再可用。草稿已保留，请重新打开窗口确认可用的提供方。");
            }
            if (!NewThreadScopeIsCurrent(project))
                throw new InvalidOperationException(UiText.IsEnglish
                    ? "The project's execution environment changed. Reopen the new conversation dialog to continue."
                    : "项目执行环境已变更，请重新打开新建会话窗口。");
            if (requestedBranch is not null)
            {
                if (!NewThreadDraftPreferences.IsSafeBaseBranch(requestedBranch))
                    throw new InvalidOperationException(UiText.IsEnglish ? "The selected worktree base branch is not valid." : "选定的工作树基准分支无效。");
                var worktreeCandidates = options?.Repositories.Where(repository => repository.Included)
                    .Select(repository => repository.Path).ToArray() ?? [];
                await VerifyNewThreadBaseBranchAsync(projectSnapshot, requestedBranch, worktreeCandidates);
            }
            if (executionRoute is not null && !IsExactExecutionRoute()) return;
            var worktree = await PrepareProjectWorktreeAsync(projectSnapshot, requestedBranch, repositories, workspaceOverride,
                executionRoute is null ? null : IsExactExecutionRoute);
            if (executionRoute is not null && !IsExactExecutionRoute())
            {
                // Prepare owns and records any already-admitted managed worktree.
                // Leave it visible in managed worktrees rather than deleting it
                // on behalf of a different editor or probing a stale destination.
                if (worktree is not null)
                    System.Diagnostics.Trace.TraceWarning("A managed worktree was created; the new conversation was not opened because its execution route changed.");
                return;
            }
            string? branch = null;
            if (worktree is not null)
                branch = worktree.Branch;
            else if (PersistentEngine is not null && projectSnapshot.Location.Length > 0)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                branch = await new GitWorkspaceService(ProviderSetup.ProjectMachineFor(projectConfiguration.RemoteHost))
                    .GetCurrentBranchAsync(projectSnapshot.Location, timeout.Token);
            }

            if (!Projects.Contains(project) || project.IsArchived ||
                !string.Equals(project.Configuration.RemoteHost, projectConfiguration.RemoteHost, StringComparison.Ordinal) ||
                (executionRoute is not null && !IsExactExecutionRoute())) return;
            var created = _engine.CreateThread(project.Id, project.Name, title, selection, DefaultRuntimeMode);
            if (PersistentEngine is not null)
                _threadUiStates[created.ThreadId] = new ThreadUiState(false, false, false, null, true, null, branch, worktree?.ProjectPath);
            Threads.Insert(0, created);
            PersistThreadOrder();
            FlushNewThreadDraft();
            var transferError = MoveNewThreadDraft(project.Id, created.ThreadId, draftText, draftRevision);
            if (IsOriginalContext() && editVersion == _newThreadDraftEditVersion)
            {
                ActiveThread = created;
                // Keep the original draft if the new thread draft could not be saved.
                if (PersistentEngine is null || transferError && ComposerText.Length == 0 && ReplyDraft is null && Attachments.Count == 0)
                    ComposerText = draftText;
                if (transferError) AttachmentFeedback = UiText.T("新会话草稿未能落盘，原草稿已保留。");
                CloseOverlay();
            }
            if (worktree is not null)
            {
                try { await RunProjectSetupActionsAsync(projectSnapshot, created.ThreadId, worktree.ProjectPath); }
                catch (ProjectSetupActionException error)
                {
                    ReportProjectSetupFailure(projectSnapshot, projectConfiguration.RemoteHost, error,
                        threadId: created.ThreadId, worktreePath: worktree.ProjectPath);
                }
            }
        }
        catch (Exception ex)
        {
            if (IsOriginalContext())
            {
                ToolName = UiText.T("新建会话");
                ToolDescription = ex.Message;
                Overlay = WorkspaceOverlay.Tool;
            }
        }
        finally
        {
            _creatingThread = false;
            OnPropertyChanged(nameof(CanCreateThread));
            OnPropertyChanged(nameof(CanChooseNewThreadExecutionEnvironment));
        }
    }

    private static string TitleFromPrompt(string prompt) =>
        ThreadTitlePresentation.FromPrompt(prompt, "新会话");

    private ThreadUiState CaptureThreadUiState(ThreadRecord thread)
    {
        var existing = _threadUiStates.GetValueOrDefault(thread.ThreadId);
        return new ThreadUiState(thread.IsPinned, thread.IsSettled,
            _archivedThreads.Contains(thread.ThreadId),
            // The dispatcher may not have pruned an elapsed deadline yet.
            // Capture the same effective awake state that the UI presents.
            _snoozes.TryGetValue(thread.ThreadId, out var until) && until > DateTimeOffset.UtcNow ? until : null,
            AutoSettleEnabled(thread), existing?.SortIndex, existing?.Branch, existing?.WorktreePath)
        {
            SettledAt = thread.IsSettled || _archivedThreads.Contains(thread.ThreadId)
                ? existing?.SettledAt ?? DateTimeOffset.UtcNow : null
        };
    }

    private void PersistThreadUiState(ThreadRecord thread)
    {
        if (PersistentEngine is not { } sqlite)
            return;

        var current = Threads.FirstOrDefault(item => item.ThreadId == thread.ThreadId) ?? thread;
        var state = CaptureThreadUiState(current);
        sqlite.WriteThreadUiStates([KeyValuePair.Create(current.ThreadId, state)]);
        _threadUiStates[current.ThreadId] = state;
    }

    private void PersistThreadOrder(IReadOnlyList<ThreadRecord>? previous = null, string? promotedThreadId = null,
        string? rankProjectId = null)
    {
        if (PersistentEngine is not { } sqlite)
            return;
        var ranks = previous is null ? Enumerable.Range(0, Threads.Count).ToArray() : GetThreadOrderSlots(previous);
        var states = Threads.Select((thread, index) => KeyValuePair.Create(thread.ThreadId,
                CaptureThreadUiState(thread) with { SortIndex = ranks[index] }))
            .Where((_, index) => rankProjectId is null || Threads[index].ProjectId == rankProjectId)
            .Where(item => item.Key == promotedThreadId ||
                _threadUiStates.GetValueOrDefault(item.Key)?.SortIndex != item.Value.SortIndex).ToArray();
        sqlite.WriteThreadOrder(states, promotedThreadId);
        foreach (var (id, state) in states)
            _threadUiStates[id] = _threadUiStates.TryGetValue(id, out var previousState)
                ? previousState with { SortIndex = state.SortIndex, IsPinned = id == promotedThreadId || previousState.IsPinned }
                : state;
    }

    private int[] GetThreadOrderSlots(IReadOnlyList<ThreadRecord> previous)
    {
        var ranks = new int[previous.Count];
        var last = (long)int.MinValue - 1;
        var unrankedStart = 0;
        for (var index = 0; index <= previous.Count; index++)
        {
            long? rank = index == previous.Count ? (long)int.MaxValue + 1 :
                _threadUiStates.GetValueOrDefault(previous[index].ThreadId)?.SortIndex;
            if (rank is not { } next) continue;
            if (next - last <= index - unrankedStart)
                // Duplicate/stale or exhausted rank slots need a one-time
                // baseline rebuild; still never rewrite other preferences.
                return Enumerable.Range(0, previous.Count).ToArray();
            var first = index == previous.Count ? (last < int.MinValue ? 0 : last + 1) : next - (index - unrankedStart);
            for (var slot = unrankedStart; slot < index; slot++)
                ranks[slot] = (int)(first + slot - unrankedStart);
            if (index < previous.Count) ranks[index] = (int)next;
            last = next;
            unrankedStart = index + 1;
        }
        return ranks;
    }

    private ThreadRow ToThreadRow(ThreadRecord thread, List<BackgroundThreadAnnouncement.Snapshot>? announcements = null)
    {
        var owned = ComposerStopOwner(thread.ThreadId) is { IsCancellationRequested: false };
        var pending = owned ? _pendingActions.GetValueOrDefault(thread.ThreadId) : null;
        var question = owned && _providerQuestions.GetValueOrDefault(thread.ThreadId)?.Request.IsPending == true ||
            pending is { IsQuestion: true, HasAnswer: false };
        var approval = pending is { IsApproval: true, DecisionSubmitted: false };
        // Use one owner snapshot for both the phase and the badge: a child can
        // finish between reads, and an inactive row does not need a second pass.
        var agentChildren = _pendingActions.Count > 0 ||
            thread.Status is ThreadStatus.Running or ThreadStatus.Waiting or ThreadStatus.Completed
            ? _delegations.ListByParent(thread.ThreadId) : [];
        string? childApprovalId = null;
        string? firstChildId = null;
        if (_pendingActions.Count > 0)
        {
            var announced = _backgroundAnnouncementMemory.GetValueOrDefault(thread.ThreadId)?.RequestId;
            foreach (var task in agentChildren)
            {
                if (task.ChildThreadId is not { } childId ||
                    ProjectChildApproval(task) is not { DecisionSubmitted: false, Approval: { } request }) continue;
                // Keep the same selected request while it is still pending. Otherwise
                // choose by ordinal child ID, independent of the task list order.
                var key = $"child:{childId}:{request.Id}";
                if (string.Equals(key, announced, StringComparison.Ordinal))
                {
                    childApprovalId = key;
                    break;
                }
                if (firstChildId is null || StringComparer.Ordinal.Compare(childId, firstChildId) < 0)
                {
                    firstChildId = childId;
                    childApprovalId = key;
                }
            }
        }
        var phase = LocalThreadActivity.Resolve(thread.Status, question, approval,
            thread.Status == ThreadStatus.Completed && agentChildren.Any(task => !task.IsNative && task.IsActive), childApprovalId is not null);
        var unread = _unreadThreads.Contains(thread.ThreadId);
        var planReady = phase == LocalThreadActivityPhase.Inactive && thread.Status == ThreadStatus.Completed &&
            thread.InteractionMode == InteractionMode.Plan && thread.ImportedConversation is null &&
            thread.Turns.LastOrDefault(turn => turn.Execution is { Started: true }) is
                { IsInherited: false, Execution.Status: ThreadStatus.Completed } latest &&
            latest.Activities.Any(activity => activity.Kind == ActivityKind.Plan && activity.Plan?.HasProposal == true);
        var label = phase switch
        {
            LocalThreadActivityPhase.WaitingForInput => "等待你的回答",
            LocalThreadActivityPhase.WaitingForApproval => "等待审批",
            LocalThreadActivityPhase.Starting => "正在启动",
            LocalThreadActivityPhase.Running => "运行中",
            LocalThreadActivityPhase.Queued => "排队中",
            _ when unread && thread.Status == ThreadStatus.Failed => UiText.IsEnglish ? "Failed" : "失败",
            _ when planReady => "计划已就绪",
            _ when unread && thread.Status == ThreadStatus.Completed => "已完成",
            _ => thread.UpdatedRelative
        };
        var project = GetOrAddProject(thread);
        if (announcements is not null && !project.IsRemote && !project.IsArchived && thread.ImportedConversation is null)
            announcements.Add(BackgroundAnnouncementSnapshot(thread, phase, owned, pending, childApprovalId));
        var groupName = project.CheckoutIdentity is null ? null : Projects.Where(item => !item.IsArchived && item.GroupKey == project.GroupKey)
            .OrderByDescending(item => item.Configuration.Pinned).FirstOrDefault()?.Name;
        return new ThreadRow(thread, thread.ThreadId == ActiveThread?.ThreadId, UiText.T(label), phase != LocalThreadActivityPhase.Inactive)
        {
            Project = project,
            SnoozeWakeClaim = _sidebarSnoozeWakeClaims.GetValueOrDefault(thread.ThreadId),
            CanOfferSnooze = phase switch
            {
                LocalThreadActivityPhase.Inactive => !HasSidebarSnoozeApproval(thread.ThreadId),
                LocalThreadActivityPhase.WaitingForInput => CanSnoozeOwnedQuestion(thread),
                _ => false
            },
            GroupName = groupName,
            CheckoutMissing = _timelineWorkspace.TryGetValue(thread.ThreadId, out var workspace) &&
                workspace.HideCheckout && workspace.Target == CaptureThreadWorkspaceTarget(thread),
            WorkspaceBranch = _threadUiStates.GetValueOrDefault(thread.ThreadId)?.Branch,
            ShowDemoMetadata = IsStaticPreview && !IsImportedPreview && thread.ImportedConversation is null,
            WorkspaceWorktree = _threadUiStates.GetValueOrDefault(thread.ThreadId)?.WorktreePath,
            IsUnread = unread,
            HasPlanReady = planReady,
            RunningSubagentCount = phase == LocalThreadActivityPhase.Running
                ? agentChildren.Where(task => task.IsActive)
                    // Local attempts may reference the same child conversation.
                    // Native children already carry a scoped-attempt identity.
                    .Select(task => task.IsNative || task.ChildThreadId is null
                        ? (IsConversation: false, Identity: task.TaskId)
                        : (IsConversation: true, Identity: task.ChildThreadId))
                    .Distinct().Count()
                : 0,
            IsBatchSelected = _batchSelection.Contains(thread.ThreadId),
            HasPendingTitleInput = phase is LocalThreadActivityPhase.WaitingForInput or LocalThreadActivityPhase.WaitingForApproval
        };
    }

    private ProjectOption GetOrAddProject(ThreadRecord thread)
    {
        if (Projects.FirstOrDefault(project => project.Id == thread.ProjectId) is { } existing)
            return existing;
        var location = PersistentEngine?.ReadSetting($"project.location:{thread.ProjectId}") ?? "";
        return AddProjectOption(thread.ProjectId, thread.ProjectName, thread.DeviceLabel, location);
    }

    private ProjectOption AddProjectOption(string id, string name, string device, string location)
    {
        var preferences = ProjectConfiguration.Read(PersistentEngine?.ReadSetting(ProjectConfiguration.SettingKey(id)));
        var icon = ProjectIconAppearance.Read(PersistentEngine?.ReadSetting(ProjectIconAppearance.SettingKey(id)),
            preferences.RemoteHost is { Length: > 0 } ? "" : location);
        var project = new ProjectOption(id, id == ScratchProjectId ? UiText.T("无项目") : name, device, location, icon, preferences);
        Projects.Add(project);
        OnPropertyChanged(nameof(AvailableProjects));
        _ = ReadProjectIdentityAsync(project);
        return project;
    }

    internal void OpenProjectSettings(ProjectOption project)
    {
        Settings.SelectedProject = project;
        Settings.OpenPage("Projects");
        IsSettingsOpen = true;
    }

    private void SaveProjectIcon(ProjectOption project, ProjectIconAppearance? icon)
    {
        var members = Projects.Where(item => item.GroupKey == project.GroupKey).ToArray();
        var value = icon?.Serialize() ?? "";
        PersistentEngine?.WriteSettings(members.Select(item => (ProjectIconAppearance.SettingKey(item.Id), value)));
        foreach (var member in members)
            member.SetIcon(member == project || icon?.Kind != ProjectIconKind.File
                ? icon : ProjectIconAppearance.Read(value, member.Location));
    }

    private void RefreshSidebarAfterSelection()
    {
        if (!_selectingSidebarRow)
        {
            UpdateThreadRows();
            return;
        }

        // Navigation leaves scope and ordering intact. Reuse each row's activity
        // projection and clear the status caption if opening it marks it as read.
        var activeId = ActiveThread?.ThreadId;
        var recentChanged = UpdateSelection(RecentThreads);
        var runningChanged = UpdateSelection(RunningThreads);
        var settledChanged = UpdateSelection(SettledThreads);
        if (recentChanged || runningChanged || settledChanged) RefreshShelves();
        OnPropertyChanged(nameof(IsBatchSelection));

        bool UpdateSelection(ObservableCollection<ThreadRow> rows)
        {
            var changed = false;
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var selected = row.Thread.ThreadId == activeId;
                var batchSelected = _batchSelection.Contains(row.Thread.ThreadId);
                var unread = _unreadThreads.Contains(row.Thread.ThreadId);
                if (row.IsSelected == selected && row.IsBatchSelected == batchSelected && row.IsUnread == unread)
                    continue;
                rows[i] = row with
                {
                    IsSelected = selected,
                    IsBatchSelected = batchSelected,
                    IsUnread = unread,
                    Status = row.IsUnread && !unread && !row.IsRunning
                        ? UiText.T(row.Thread.UpdatedRelative) : row.Status
                };
                changed = true;
            }
            return changed;
        }
    }

    private void UpdateThreadRows(bool refreshLabels = false)
    {
        // A local lifecycle change can invalidate the durable Unpin receipt
        // without replacing its ThreadRecord (for example a new snooze).
        // Retire the stale notice before it can claim the editor's next Undo.
        if (_sidebarUnpinClaim is { } unpin &&
            (!ReferenceEquals(_threadUiStates.GetValueOrDefault(unpin.Thread.ThreadId), unpin.Receipt.Unpinned) ||
             !Threads.Any(thread => ReferenceEquals(thread, unpin.Thread))))
            SetSidebarUnpinClaim(null);

        // Unavailable projects do not narrow the live view. Keep them in the
        // saved preference so unarchiving restores their scope without a write.
        var effectiveFilter = SidebarProjectScope.ResolveSelection(_preferredProjectFilter, IsProjectFilterAvailable);
        if (!_projectFilter.SequenceEqual(effectiveFilter, StringComparer.Ordinal))
        {
            _projectFilter = effectiveFilter;
            _batchSelection.RemoveWhere(id => !Threads.Any(thread =>
                thread.ThreadId == id && IsProjectInSidebarScope(thread.ProjectId) &&
                IsProjectFilterAvailable(thread.ProjectId)));
            _runningLimit = _settledLimit = ShelfInitialCount;
        }
        RefreshSidebarTagMembership();
        if (HasSidebarTagScope)
            _batchSelection.RemoveWhere(id => !IsInSidebarTagScope(id) ||
                !Threads.Any(thread => thread.ThreadId == id && IsInSidebarProjectAndArchiveScope(thread)));
        var now = DateTimeOffset.UtcNow;
        RefreshSidebarSnoozeWakeClaims(now);
        var recent = new List<ThreadRow>();
        var running = new List<ThreadRow>();
        var settled = new List<ThreadRow>();
        var announcements = PersistentEngine is not null && !IsStaticPreview && !IsOrchestrationClosing &&
            Threads.Count <= BackgroundThreadAnnouncement.MaximumThreads
            ? new List<BackgroundThreadAnnouncement.Snapshot>() : null;
        // Delegated conversations stay available through the parent, including after they settle.
        foreach (var thread in Threads.Where(IsSidebarRootThread).OrderByDescending(item => item.IsPinned))
        {
            var row = ToThreadRow(thread, announcements);
            // An owned question or approval requires the user's attention.
            // Keep its actual runtime/stop affordances but don't tuck it away
            // under a collapsed working shelf, even when the parent had settled.
            if (row.HasPendingTitleInput) recent.Add(row);
            else if (row.IsRunning && !thread.IsPinned) running.Add(row);
            else if (thread.IsSettled) settled.Add(row);
            else if (!row.IsRunning && _snoozes.TryGetValue(thread.ThreadId, out var wake) && wake > now)
                recent.Add(row with { SnoozedUntil = wake });
            else recent.Add(row);
        }

        // Change only local placement. Remote rows keep their existing
        // slots and explicit pin precedence stays intact.
        using var orderedLocal = settled.Where(row => !row.Project.IsRemote)
            .OrderByDescending(row => row.Thread.IsPinned)
            .ThenByDescending(row => LocalSettledThreadOrder.EffectiveTimestamp(row.Thread,
                _threadUiStates.GetValueOrDefault(row.Thread.ThreadId)?.SettledAt))
            .ThenBy(row => row.Thread.ThreadId, StringComparer.Ordinal)
            .GetEnumerator();
        var orderedSettled = new List<ThreadRow>(settled.Count);
        foreach (var row in settled)
        {
            if (row.Project.IsRemote) orderedSettled.Add(row);
            else if (orderedLocal.MoveNext()) orderedSettled.Add(orderedLocal.Current);
        }
        // Replace only changed rows instead of resetting the navigation on an
        // unrelated title, unread marker, or background update.
        // Resolve fallback activity ties first; real authored timestamps take precedence.
        var activityOrderedRecent = ResolveRecentActivityTies(recent);
        var authoredOrderedRecent = activityOrderedRecent as List<ThreadRow> ?? activityOrderedRecent.ToList();
        OrderLocalRecentByAuthoredInput(authoredOrderedRecent);
        SyncVisibleRows(RecentThreads, authoredOrderedRecent, refreshLabels);
        SyncVisibleRows(RunningThreads, running, refreshLabels);
        ApplyManualSettledOrder(orderedSettled);
        SyncVisibleRows(SettledThreads, orderedSettled, refreshLabels);
        RefreshShelves(refreshLabels);
        RefreshSidebarProjectDraftRows();
        RefreshSidebarSearch();
        OnPropertyChanged(nameof(HasProjectFilter));
        OnPropertyChanged(nameof(ShowEmptySidebarTagFilter));
        OnPropertyChanged(nameof(IsBatchSelection));
        NotifyThreadVisitAvailability();
        PublishBackgroundAnnouncementFrame(announcements);
    }

    private IReadOnlyList<ThreadRow> ResolveRecentActivityTies(List<ThreadRow> recent)
    {
        // The ordinary descending activity path can prove there are no ties
        // without allocating a dictionary on every sidebar refresh.
        var previous = long.MaxValue;
        var verifyBuckets = false;
        foreach (var row in recent)
        {
            if (EligibleInstant(row) is not { } instant) continue;
            if (instant >= previous) { verifyBuckets = true; break; }
            previous = instant;
        }
        if (!verifyBuckets) return recent;

        // Existing ordering may be non-monotonic. Refill only exact equal-time
        // slots, never shifting remote, ranked, pinned or older/newer rows.
        var firstSlots = new Dictionary<long, int>();
        Dictionary<long, List<int>>? ties = null;
        for (var slot = 0; slot < recent.Count; slot++)
        {
            if (EligibleInstant(recent[slot]) is not { } instant || firstSlots.TryAdd(instant, slot)) continue;
            ties ??= [];
            if (!ties.TryGetValue(instant, out var slots)) ties[instant] = slots = [firstSlots[instant]];
            slots.Add(slot);
        }

        if (ties is null) return recent;
        ThreadRow[]? ordered = null;
        foreach (var slots in ties.Values)
        {
            var occupants = slots.Select(slot => recent[slot])
                .OrderByDescending(row => row.Thread.ThreadId, StringComparer.Ordinal).ToArray();
            for (var index = 0; index < slots.Count; index++)
            {
                var slot = slots[index];
                if (ReferenceEquals(recent[slot], occupants[index])) continue;
                ordered ??= recent.ToArray();
                ordered[slot] = occupants[index];
            }
        }
        return (IReadOnlyList<ThreadRow>?)ordered ?? recent;

        long? EligibleInstant(ThreadRow row)
        {
            var thread = row.Thread;
            if (row.Project.IsRemote || row.IsRunning || row.HasPendingTitleInput || row.SnoozedUntil is not null ||
                thread.IsPinned || thread.IsSettled || thread.ImportedConversation is not null ||
                _threadUiStates.GetValueOrDefault(thread.ThreadId)?.SortIndex is not null)
                return null;
            return thread.LastActivityAt?.UtcTicks;
        }
    }

    private void RefreshShelves(bool refreshLabels = false)
    {
        var hadSnoozes = HasSnoozedThreads;
        SyncVisibleRows(VisibleRecentThreads, RecentThreads.Where(row => row.SnoozedUntil is null), refreshLabels);
        SyncVisibleRows(SnoozedThreads, RecentThreads.Where(row => row.SnoozedUntil is not null)
            .OrderBy(row => row.SnoozedUntil), refreshLabels);
        if (hadSnoozes != HasSnoozedThreads) OnPropertyChanged(nameof(HasSnoozedThreads));
        // The open conversation remains reachable even when it falls outside the visible page.
        SyncVisibleRows(VisibleRunningThreads, RunningThreads.Where((row, index) => row.IsSelected || index < _runningLimit), refreshLabels);
        SyncVisibleRows(VisibleSettledThreads, SettledThreads.Where((row, index) => row.IsSelected || index < _settledLimit), refreshLabels);
        OnPropertyChanged(nameof(CanShowMoreRunning));
        OnPropertyChanged(nameof(RunningMoreLabel));
        OnPropertyChanged(nameof(CanShowMoreSettled));
        OnPropertyChanged(nameof(SettledMoreLabel));
        RefreshSidebarActiveGroupProjection();
    }

    private static string ShowMoreLabel(int hiddenCount, int pageCount) =>
        string.Format(UiText.T("再展示 {0} 个"), Math.Clamp(hiddenCount, 0, pageCount));

    private static void SyncVisibleRows<T>(ObservableCollection<T> target, IEnumerable<T> rows, bool refreshLabels = false)
    {
        // Keep existing items mounted as a page grows, preserving scroll position and focused rows.
        var index = 0;
        foreach (var row in rows)
        {
            if (index == target.Count)
                target.Add(row);
            else if (refreshLabels || !EqualityComparer<T>.Default.Equals(target[index], row))
                target[index] = row;
            index++;
        }
        while (target.Count > index) target.RemoveAt(target.Count - 1);
    }

    private void LoadWorkspace()
    {
        var threads = _engine.ListThreads();
        var sqlite = PersistentEngine;
        if (sqlite is not null)
        {
            LoadManualSettledOrder(sqlite);
            _preferredProjectFilter = SidebarProjectScope.ReadSelection(sqlite.ReadSetting(SidebarProjectScope.SettingKey));
            _sidebarTagFilter = SqliteOrchestrationEngine.NormalizeThreadTag(sqlite.ReadSetting(SidebarTagSettingKey));
            _sidebarHiddenTags = (sqlite.ReadSetting(SidebarHiddenTagsSettingKey) ?? "").Split('\n')
                .Select(SqliteOrchestrationEngine.NormalizeThreadTag).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            var now = DateTimeOffset.UtcNow;
            PrunePersistedThreadSnoozes(now);
            foreach (var (id, state) in sqlite.ReadThreadUiStates())
            {
                _threadUiStates[id] = state.SnoozedUntil is { } deadline && deadline <= now
                    ? state with { SnoozedUntil = null } : state;
                if (state.IsArchived)
                    _archivedThreads.Add(id);
                if (!state.AutoSettleEnabled)
                    _autoSettleDisabled.Add(id);
                if (state.SnoozedUntil is { } until && until > now)
                    _snoozes[id] = until;
            }
            ScheduleThreadSnoozeExpiry();
        }

        if (threads.Count == 0 && !IsStaticPreview && sqlite is null)
        {
            var selection = CurrentSelection() ?? new ModelSelection("", ProviderDriverKind.Codex, "", "");
            var directory = new DirectoryInfo(Environment.CurrentDirectory);
            var name = directory.Name;
            threads = [_engine.CreateThread("default-workspace", name, "新会话", selection, DefaultRuntimeMode)];
        }

        foreach (var thread in threads.OrderBy(thread => _threadUiStates.GetValueOrDefault(thread.ThreadId)?.SortIndex ?? int.MaxValue))
        {
            Threads.Add(_threadUiStates.TryGetValue(thread.ThreadId, out var state)
                ? thread with { IsPinned = state.IsPinned, IsSettled = state.IsSettled }
                : thread);
        }
        foreach (var thread in threads.DistinctBy(thread => thread.ProjectId))
            GetOrAddProject(thread);
        if (sqlite is not null)
        {
            // Projects can be configured before creating their first session.
            foreach (var (id, location) in sqlite.ReadProjectLocations())
                if (!Projects.Any(project => project.Id == id))
                    AddProjectOption(id, ProjectNameFromLocation(location), "local", location);
        }
        if (Projects.Count == 0 && !IsStaticPreview && sqlite is null)
            Projects.Add(new ProjectOption("libercode", "LiberCode", "local", Environment.CurrentDirectory));
        RefreshSidebarTagMembership();
        var startupThreads = Threads.Where(thread => !_archivedThreads.Contains(thread.ThreadId) &&
            Projects.Any(project => project.Id == thread.ProjectId && !project.IsArchived) &&
            !IsHiddenBySidebarTags(thread.ThreadId));
        var startupScope = SidebarProjectScope.ResolveSelection(_preferredProjectFilter, IsProjectFilterAvailable);
        ActiveThread = Threads.FirstOrDefault(thread => thread.ThreadId == _previewThreadId)
            ?? (HasSidebarTagScope ? startupThreads.FirstOrDefault(thread =>
                (startupScope.Length == 0 || startupScope.Contains(thread.ProjectId, StringComparer.Ordinal)) &&
                IsInSidebarTagScope(thread.ThreadId) && _delegations.FindByChild(thread.ThreadId) is null) : null)
            ?? (startupScope.Length == 0 ? null : startupThreads.FirstOrDefault(thread =>
                startupScope.Contains(thread.ProjectId, StringComparer.Ordinal) && _delegations.FindByChild(thread.ThreadId) is null))
            ?? startupThreads.FirstOrDefault();
        if (sqlite is not null && !IsStaticPreview && threads.Count == 0)
        {
            // A fresh desktop has no checkout and no thread yet. Never create
            // a session or give the provider the process working directory.
            var project = PreferredNewThreadProject();
            if (project?.IsRemote != true) _ = OpenConversationStartForAsync(project, remember: false);
        }
        Settings.SelectedProject = AvailableProjects.FirstOrDefault(project => project.Id == ActiveThread?.ProjectId)
            ?? AvailableProjects.FirstOrDefault();
        Settings.LanguageChanged += RefreshLanguage;
        UpdateThreadRows();
    }

    private void RefreshLanguage()
    {
        RefreshConversationStart();
        RefreshTimelineWorkspaceForThread();
        UpdateThreadRows(refreshLabels: true);
        RefreshPicker();
        RefreshSidebarSearch(reset: true);
        OnPropertyChanged(nameof(SidebarTagFilterLabel));
        OnPropertyChanged(nameof(SearchStatus));
        OnPropertyChanged(nameof(VisibleContentHint));
        RefreshInspectorTabs();
        RefreshAgentRuns(refreshLabels: true);
        foreach (var turn in ActiveTurns)
            turn.RefreshLanguage();
        RefreshPendingHandoffPresentation();
        OnPropertyChanged(nameof(ConversationTitle));
        OnPropertyChanged(nameof(OverlayTitle));
        OnPropertyChanged(nameof(ActiveRuntimeModeLabel));
        OnPropertyChanged(nameof(PermissionPreviewLabel));
        OnPropertyChanged(nameof(PermissionDescription));
        OnPropertyChanged(nameof(ActiveModelTriggerLabel));
        OnPropertyChanged(nameof(PickerEffortHeading));
        OnPropertyChanged(nameof(PickerEffortEmptyMessage));
        OnPropertyChanged(nameof(SideThreadTitle));
        RefreshSideConversationPresentation();
        OnPropertyChanged(nameof(DetailsEditorLabel));
    }
}
