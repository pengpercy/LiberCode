using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Automation;
using LiberCode.Core.Orchestration;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed record ScheduledProjectChoice(string Id, string Label, string? Host = null)
{
    public string DisplayLabel => string.IsNullOrEmpty(Host) ? Label : $"{Label} · {Host}";
}
public sealed record ScheduledModelChoice(string ProviderId, string Driver, string ModelId, string Label, string? Host = null,
    IReadOnlyList<ModelEffortOption>? EffortOptions = null);
public sealed record ScheduledScopeChoice(string? Host, string Label, bool All = false);
public sealed record ScheduledWorkspaceChoice(string Mode, string Label);
public sealed record ScheduledThreadChoice(string? Id, string Label,
    string? ProviderId = null, string? Driver = null, string? ModelId = null);
public sealed record ScheduledTriggerChoice(ScheduleTriggerKind Kind, string Label);
public sealed partial class ScheduledWeekday(int bit, string label) : ViewModelBase
{
    public int Bit { get; } = bit;
    public string Label { get; } = label;
    [ObservableProperty] private bool _selected = true;
}

public sealed record ScheduledSettingsRow(ScheduledTaskOverview Overview, string Metadata, string NextLabel,
    string LastLabel, bool IsRunning, bool CanRun)
{
    public string Title => Overview.Task.Title;
    public bool IsEnabled => Overview.Task.Enabled;
    public bool HasConversation => Overview.Task.LastThreadId is { Length: > 0 };
    public bool CanToggle => IsEnabled || CanRun;
    public string ToggleLabel => UiText.T(IsEnabled ? "暂停任务" : "启用任务");
}

public sealed partial class ScheduledTasksPageViewModel(
    Func<Task<ScheduledTaskService>> storeFactory,
    Func<IReadOnlyList<ScheduledProjectChoice>> projectChoices,
    Func<IReadOnlyList<ScheduledModelChoice>> modelChoices,
    Func<string, IReadOnlyList<ScheduledThreadChoice>> threadChoices,
    Func<ScheduledTaskRecord, Task<string?>> run,
    Action<string> openConversation, Func<string, bool> running, ScheduledWorkerRegistration? workerRegistration = null,
    Func<ScheduledTaskRecord, bool>? isVisible = null,
    Func<ScheduledProjectChoice, Task<string?>>? resolveLocalWorktreeDefault = null) : ViewModelBase
{
    public ScheduledWebhookPanelViewModel? WebhookPanel { get; internal set; }
    private ScheduledDefinitionEditBaseline? _baseline;
    private long _branchEditGeneration;
    private static readonly char[] BranchAsciiWhitespace = [' ', '\t', '\r', '\n', '\v', '\f'];
    private WebhookDraftSnapshot? _webhookDraftSnapshot;

    private sealed record WebhookDraftSnapshot(string Name, string Prompt, ScheduleTriggerKind Trigger, string Value,
        int Weekdays, ScheduledProjectChoice? Project, ScheduledModelChoice? Model, ScheduledThreadChoice? Destination,
        ScheduledWorkspaceChoice? Workspace, string BaseBranch, string Checkout, bool Enabled, bool AllowBackground,
        string? ReasoningEffort);

    private WebhookDraftSnapshot CaptureWebhookDraft() => new(TaskName, Prompt, Trigger, ScheduleValue,
        Weekdays.Where(day => day.Selected).Aggregate(0, (mask, day) => mask | day.Bit),
        SelectedProject, SelectedModel, Destination, SelectedWorkspaceMode, WorkspaceBaseBranch, WorkspaceCheckout,
        Enabled, AllowBackground, ReasoningEffortId);
    private IReadOnlyList<ScheduledTaskOverview> _overview = [];
    private IReadOnlyList<ScheduledProjectChoice> _allProjects = [];
    private IReadOnlyList<ScheduledModelChoice> _allModels = [];
    private const string ProjectMode = "project";
    private const string WorktreeMode = "worktree";
    private const string CheckoutMode = "checkout";
    private int _refreshRevision;
    private TimeZoneInfo _displayZone = TimeZoneInfo.Local;
    public IReadOnlyList<ScheduledTriggerChoice> Triggers =>
    [
        new(ScheduleTriggerKind.FixedTime, UiText.T("按时间运行")),
        new(ScheduleTriggerKind.Once, UiText.T("仅运行一次")),
        new(ScheduleTriggerKind.Interval, UiText.T("按间隔运行"))
    ];
    public IReadOnlyList<ScheduledWeekday> Weekdays { get; } =
        Enumerable.Range(0, 7).Select(index => (index + 1) % 7).Select(day =>
            new ScheduledWeekday(1 << day, CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)day))).ToArray();

    [ObservableProperty] private IReadOnlyList<ScheduledSettingsRow> _rows = [];
    [ObservableProperty] private IReadOnlyList<ScheduledProjectChoice> _projects = [];
    [ObservableProperty] private IReadOnlyList<ScheduledScopeChoice> _environmentFilters = [];
    [ObservableProperty] private ScheduledScopeChoice? _environmentFilter;
    [ObservableProperty] private IReadOnlyList<ScheduledWorkspaceChoice> _workspaceModes = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesWorktree), nameof(UsesCheckout), nameof(CanAllowBackground))]
    private ScheduledWorkspaceChoice? _selectedWorkspaceMode;
    [ObservableProperty] private string _workspaceBaseBranch = "";
    [ObservableProperty] private string _workspaceCheckout = "";
    [ObservableProperty] private IReadOnlyList<ScheduledProjectChoice> _projectFilters = [];
    [ObservableProperty] private IReadOnlyList<ScheduledModelChoice> _models = [];
    [ObservableProperty] private IReadOnlyList<ScheduledThreadChoice> _destinations = [];
    [ObservableProperty] private ScheduledProjectChoice? _projectFilter;
    [ObservableProperty] private ScheduledProjectChoice? _selectedProject;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAllowBackground))]
    private ScheduledModelChoice? _selectedModel;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsReasoningEffort))]
    private IReadOnlyList<ModelEffortOption> _reasoningEfforts = [];
    [ObservableProperty] private ModelEffortOption? _selectedReasoningEffort;
    public bool ShowsReasoningEffort => CanSelectModel && ReasoningEfforts.Count > 1;
    private string? ReasoningEffortId => SelectedReasoningEffort?.Id is { Length: > 0 } id ? id : null;

    partial void OnSelectedModelChanged(ScheduledModelChoice? oldValue, ScheduledModelChoice? newValue)
    {
        var same = oldValue is not null && newValue is not null &&
            IsModel(oldValue, newValue.ProviderId, newValue.Driver, newValue.ModelId, newValue.Host);
        RestoreReasoningEffort(same ? ReasoningEffortId : null);
    }

    private void RestoreReasoningEffort(string? selection)
    {
        var options = CanSelectModel && SelectedModel?.EffortOptions is { } configured
            ? configured.Where(option => option.Id.Length > 0).DistinctBy(option => option.Id).ToList()
            : [];
        if (CanSelectModel && selection is not null && !options.Any(option => option.Id == selection))
            options.Add(new(selection, $"{selection} · {UiText.T("不可用")}"));
        ReasoningEfforts = options.Count == 0 ? [] : [new("", UiText.T("使用默认设置")), .. options];
        SelectedReasoningEffort = ReasoningEfforts.FirstOrDefault(option => option.Id == selection) ??
            ReasoningEfforts.FirstOrDefault();
    }

    [ObservableProperty] private ScheduledThreadChoice? _destination;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCalendar), nameof(IsOnce), nameof(IsInterval))]
    private ScheduleTriggerKind _trigger = ScheduleTriggerKind.FixedTime;
    [ObservableProperty] private string _taskName = "";
    [ObservableProperty] private string _prompt = "";
    [ObservableProperty] private string _scheduleValue = "";
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _allowBackground;
    [ObservableProperty] private bool _changingBackgroundWorker;
    [ObservableProperty] private string _backgroundWorkerFeedback = "";
    public bool CanManageBackgroundWorker => workerRegistration?.IsSupported == true;
    public bool CanEnableBackgroundWorker => CanManageBackgroundWorker && !ChangingBackgroundWorker && workerRegistration?.IsEnabled == false;
    public bool CanDisableBackgroundWorker => !ChangingBackgroundWorker && workerRegistration?.CanDisable == true;
    public bool CanAllowBackground => CanManageBackgroundWorker && SelectedProject is { Host: null or "" } &&
        SelectedModel?.Driver == "Codex" && Destination is { Id: null } && SelectedWorkspaceMode?.Mode == ProjectMode;
    public string BackgroundWorkerTitle => UiText.T(workerRegistration?.UsesLinuxSystemd == true
        ? "Linux 后台调度" : "macOS 后台调度");
    public string BackgroundWorkerDescription => UiText.T(workerRegistration?.UsesLinuxSystemd == true
        ? "开启后，当前 Linux 用户的 systemd 每分钟检查一次。不启用登出后运行。退出应用后，仅单独授权、用本机 Codex 在项目原目录新建会话的任务可运行。"
        : "开启后，当前 macOS 用户每分钟检查一次。退出后，仅单独授权、用本机 Codex 在项目原目录新建会话的任务可运行。");
    public string BackgroundWorkerStatus => UiText.T(workerRegistration?.IsEnabled == true
        ? "已允许本机后台调度。" : "未授权本机后台调度。");

    partial void OnChangingBackgroundWorkerChanged(bool value) => NotifyBackgroundWorkerState();

    private void NotifyBackgroundWorkerState()
    {
        OnPropertyChanged(nameof(CanEnableBackgroundWorker));
        OnPropertyChanged(nameof(CanDisableBackgroundWorker));
        OnPropertyChanged(nameof(BackgroundWorkerStatus));
    }

    private static bool SameBackgroundExecution(ScheduledTaskRecord old, ScheduledTaskRecord replacement) =>
        old.Prompt == replacement.Prompt && old.ProjectId == replacement.ProjectId &&
        old.ProviderId == replacement.ProviderId && old.ProviderDriver == replacement.ProviderDriver &&
        old.ModelId == replacement.ModelId && old.ReasoningEffort == replacement.ReasoningEffort &&
        old.DestinationThreadId == replacement.DestinationThreadId &&
        old.EnvironmentHost == replacement.EnvironmentHost && old.WorkspaceMode == replacement.WorkspaceMode &&
        old.WorkspaceBaseBranch == replacement.WorkspaceBaseBranch && old.WorkspaceCheckout == replacement.WorkspaceCheckout;

    [RelayCommand]
    private Task EnableBackgroundWorker() => ChangeBackgroundWorkerAsync(true);

    [RelayCommand]
    private Task DisableBackgroundWorker() => ChangeBackgroundWorkerAsync(false);

    private async Task ChangeBackgroundWorkerAsync(bool enabled)
    {
        if (workerRegistration is null || !(enabled ? CanEnableBackgroundWorker : CanDisableBackgroundWorker)) return;
        ChangingBackgroundWorker = true;
        BackgroundWorkerFeedback = "";
        try { await workerRegistration.SetEnabledAsync(enabled); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
            System.ComponentModel.Win32Exception or OperationCanceledException or NotSupportedException)
        {
            BackgroundWorkerFeedback = UiText.T(enabled
                ? "未能完成后台调度设置，请重试。"
                : workerRegistration.IsEnabled ? "无法撤销后台授权，请重试。"
                    : "后台授权已撤销，但无法确认系统项已移除。请重试。");
        }
        finally { ChangingBackgroundWorker = false; }
    }

    [ObservableProperty] private bool _editorOpen;
    [ObservableProperty] private bool _deleteConfirmation;
    [ObservableProperty] private ScheduledSettingsRow? _pendingDeletion;
    [ObservableProperty] private bool _loading;
    [ObservableProperty] private string _feedback = "";
    [ObservableProperty] private string _timeZoneLabel = "";
    public bool IsCalendar => Trigger == ScheduleTriggerKind.FixedTime;
    public bool IsOnce => Trigger == ScheduleTriggerKind.Once;
    public bool IsInterval => Trigger == ScheduleTriggerKind.Interval;
    public bool IsEmpty => Rows.Count == 0 && !Loading;
    public bool HasFeedback => Feedback.Length > 0;
    public bool CanSelectModel => Destination?.Id is null;
    public bool CanSelectWorkspace => Destination?.Id is null;
    public bool UsesWorktree => CanSelectWorkspace && SelectedWorkspaceMode?.Mode == WorktreeMode;
    public bool UsesCheckout => CanSelectWorkspace && SelectedWorkspaceMode?.Mode == CheckoutMode;
    public string SelectedEnvironmentLabel => EnvironmentLabel(SelectedProject?.Host ?? _baseline?.Definition.EnvironmentHost);
    public bool ShowWebhookEditor => EditorOpen && WebhookPanel is not null;
    public bool ShowWebhookSavedTask => ShowWebhookEditor && _baseline is not null;
    public bool WebhookDraftChanged => _webhookDraftSnapshot is { } saved && saved != CaptureWebhookDraft();
    public bool ShowWebhookHelp => ShowWebhookEditor && (_baseline is null || !MainWindowViewModel.IsScheduledWebhookEligible(_baseline.Definition));
    public string EditorHeading => UiText.T(_baseline is null ? "新建任务" : "编辑任务");

    private static string? HostId(string? host) => string.IsNullOrEmpty(host) ? null : host;
    private static bool SameHost(string? a, string? b) => string.Equals(HostId(a), HostId(b), StringComparison.Ordinal);
    private static string EnvironmentLabel(string? host) => HostId(host) is { } remote
        ? Format("远程环境：{0}", remote) : UiText.T("本机环境");
    private bool IsInFilter(string? host) => EnvironmentFilter is not { All: false } filter || SameHost(filter.Host, host);
    private static bool IsProject(ScheduledProjectChoice project, string? id, string? host) =>
        project.Id == id && SameHost(project.Host, host);
    private static bool IsModel(ScheduledModelChoice model, string? provider, string? driver, string? id, string? host) =>
        model.ProviderId == provider && model.Driver == driver && model.ModelId == id && SameHost(model.Host, host);

    // Only a historical-card reveal carries this synchronous ownership
    // receipt. Normal direct Settings selection and refresh have no guard.
    private Func<bool>? _revealingCardScope;
    private bool CanPublishCardScope() => _revealingCardScope?.Invoke() != false;

    partial void OnEnvironmentFilterChanged(ScheduledScopeChoice? value) => RebuildProjectFilters();
    partial void OnProjectFilterChanged(ScheduledProjectChoice? value)
    {
        if (CanPublishCardScope()) BuildRows();
    }

    private void RebuildEnvironmentFilters(ScheduledScopeChoice? selected)
    {
        if (!CanPublishCardScope()) return;
        EnvironmentFilters =
        [
            new(null, UiText.T("所有环境"), All: true),
            new(null, EnvironmentLabel(null)),
            .. _allProjects.Select(project => HostId(project.Host)).OfType<string>()
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(host => new ScheduledScopeChoice(host, EnvironmentLabel(host)))
        ];
        if (!CanPublishCardScope()) return;
        EnvironmentFilter = EnvironmentFilters.FirstOrDefault(scope =>
            scope.All == selected?.All && SameHost(scope.Host, selected?.Host)) ?? EnvironmentFilters[0];
        if (!CanPublishCardScope()) return;
        RebuildProjectFilters();
    }

    private void RevealLocalTaskScope(ScheduledTaskRecord task, Func<bool> ownsEdit)
    {
        // Each filter publication can synchronously navigate or replace the
        // editor, including the nested EnvironmentFilter/ProjectFilter hooks.
        // Stop at the next boundary and let the outer receipt retire its own
        // editor; never cancel it from inside a property notification.
        var previous = _revealingCardScope;
        _revealingCardScope = ownsEdit;
        try
        {
            RebuildEnvironmentFilters(new(null, EnvironmentLabel(null)));
            if (CanPublishCardScope() && ProjectFilter is { Id.Length: > 0 } selected &&
                !IsProject(selected, task.ProjectId, task.EnvironmentHost))
                ProjectFilter = ProjectFilters[0];
        }
        finally { _revealingCardScope = previous; }
    }

    private void RebuildProjectFilters()
    {
        if (!CanPublishCardScope()) return;
        var selected = ProjectFilter;
        ProjectFilters = [new("", UiText.T("所有项目")), .. _allProjects.Where(project => IsInFilter(project.Host))];
        if (!CanPublishCardScope()) return;
        ProjectFilter = ProjectFilters.FirstOrDefault(project => IsProject(project, selected?.Id, selected?.Host)) ?? ProjectFilters[0];
        if (CanPublishCardScope()) BuildRows();
    }

    partial void OnSelectedProjectChanged(ScheduledProjectChoice? value)
    {
        Models = value is null ? [] : _allModels.Where(model => SameHost(model.Host, value.Host)).ToArray();
        SelectedModel = null;
        Destinations = [new(null, UiText.T("每次新建会话")), .. (value is null ? [] : threadChoices(value.Id))];
        Destination = Destinations[0];
        SelectedWorkspaceMode = WorkspaceModes.FirstOrDefault(choice => choice.Mode == ProjectMode);
        WorkspaceBaseBranch = "";
        WorkspaceCheckout = "";
        OnPropertyChanged(nameof(SelectedEnvironmentLabel));
        OnPropertyChanged(nameof(CanAllowBackground));
    }

    partial void OnDestinationChanged(ScheduledThreadChoice? value)
    {
        if (value?.Id is not null)
        {
            SelectedModel = Models.FirstOrDefault(model => IsModel(model, value.ProviderId, value.Driver, value.ModelId, SelectedProject?.Host));
            SelectedWorkspaceMode = WorkspaceModes.FirstOrDefault(choice => choice.Mode == ProjectMode);
            WorkspaceBaseBranch = "";
            WorkspaceCheckout = "";
        }
        RestoreReasoningEffort(value?.Id is null ? ReasoningEffortId : null);
        OnPropertyChanged(nameof(CanSelectModel));
        OnPropertyChanged(nameof(ShowsReasoningEffort));
        OnPropertyChanged(nameof(CanSelectWorkspace));
        OnPropertyChanged(nameof(UsesWorktree));
        OnPropertyChanged(nameof(UsesCheckout));
        OnPropertyChanged(nameof(CanAllowBackground));
        Feedback = "";
    }
    partial void OnTriggerChanged(ScheduleTriggerKind oldValue, ScheduleTriggerKind newValue)
    {
        ScheduleValue = GetDefaultScheduleValue(newValue);
        OnPropertyChanged(nameof(ScheduleTypeIndex));
    }
    partial void OnRowsChanged(IReadOnlyList<ScheduledSettingsRow> value) => OnPropertyChanged(nameof(IsEmpty));
    partial void OnLoadingChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));
    partial void OnFeedbackChanged(string value) => OnPropertyChanged(nameof(HasFeedback));

    private string GetDefaultScheduleValue(ScheduleTriggerKind kind) => kind switch
    {
        ScheduleTriggerKind.Interval => "60",
        ScheduleTriggerKind.Once => "",
        _ => "09:00"
    };

    [RelayCommand]
    private Task Reload() => RefreshAsync();

    internal async Task RefreshAsync(bool quiet = false)
    {
        var revision = ++_refreshRevision;
        if (!quiet) Loading = true;
        try
        {
            var store = await storeFactory();
            var result = await Task.Run(() => store.ListOverview()
                .Where(row => isVisible?.Invoke(row.Task) != false).ToArray());
            if (revision != _refreshRevision) return;
            // A running task can refresh the list while the editor is open.
            // Do not replace a live draft's ComboBox sources or selections.
            if (!EditorOpen)
            {
                var selected = EnvironmentFilter;
                _allProjects = projectChoices();
                _allModels = modelChoices();
                RebuildEnvironmentFilters(selected);
            }
            _overview = result;
            TimeZoneLabel = store.TimeZoneId;
            _displayZone = TimeZoneInfo.FindSystemTimeZoneById(store.TimeZoneId);
            BuildRows();
        }
        catch (Exception error) when (IsStorageError(error) || error is OperationCanceledException)
        {
            if (revision == _refreshRevision && !quiet) Feedback = UiText.T("无法读取本机定时任务。");
        }
        finally { if (revision == _refreshRevision) Loading = false; }
    }

    private void BuildRows()
    {
        var filter = ProjectFilter;
        Rows = _overview.Where(x => IsInFilter(x.Task.EnvironmentHost) &&
                (filter is not { Id.Length: > 0 } || x.Task.ProjectId == filter.Id && SameHost(x.Task.EnvironmentHost, filter.Host)))
            .Select(x =>
            {
                var t = x.Task;
                var project = _allProjects.FirstOrDefault(p => IsProject(p, t.ProjectId, t.EnvironmentHost));
                var model = _allModels.FirstOrDefault(m => IsModel(m, t.ProviderId, t.ProviderDriver, t.ModelId, t.EnvironmentHost));
                var live = running(t.TaskId);
                var summary = t.TriggerKind switch
                {
                    ScheduleTriggerKind.Interval => IntervalSummary(t.IntervalMs),
                    ScheduleTriggerKind.Once => Format("仅一次：{0}", DateLabel(t.RunAt)),
                    _ => Format("{0} · {1}", WeekdayLabel(t.WeekdayMask), t.TimeOfDay ?? "")
                };
                var next = t.Enabled ? x.NextAt is null ? UiText.T("无后续计划") : Format("下次：{0}", DateLabel(x.NextAt)) : UiText.T("已暂停");
                var lastStatus = t.LastRunStatus switch
                {
                    "running" => live ? "正在运行" : "结果未确认",
                    "completed" => "已完成", "failed" => "失败", "interrupted" => "已中断", _ => ""
                };
                var last = t.LastRunStatus == "missed" ? UiText.T("错过计划时段（未运行）") :
                    t.LastRunAt is null ? UiText.T("尚未运行") : Format("上次：{0} · {1}", DateLabel(t.LastRunAt), UiText.T(lastStatus));
                var mode = t.WorkspaceMode switch
                {
                    WorktreeMode => Format("新工作树：{0}", WorkspaceBranchLabel(t.WorkspaceBaseBranch)),
                    CheckoutMode => Format("指定检出：{0}", t.WorkspaceCheckout ?? ""),
                    _ => UiText.T("项目工作区")
                };
                var route = $"{EnvironmentLabel(t.EnvironmentHost)} · {mode}";
                return new ScheduledSettingsRow(x, $"{project?.Label ?? UiText.T("项目不可用")} · {model?.Label ?? t.ModelId ?? UiText.T("模型不可用")} · {route} · {summary}",
                    next, last, live, project is not null && model is not null && !live);
            }).ToArray();
    }

    private static string IntervalSummary(long? intervalMs)
    {
        const long minuteMs = 60_000;
        // This is only the list label. Keep the exact editor text (including
        // fractional minutes and historical values outside its admitted range).
        if (intervalMs is not long value || value <= 0 || value % minuteMs != 0 ||
            value / minuteMs > int.MaxValue)
            return Format("每 {0} 分钟", ScheduledIntervalEditorText.Format(intervalMs ?? 0));

        var minutes = value / minuteMs;
        if (minutes == 1) return UiText.T("每分钟");
        if (minutes < 60) return Format("每 {0} 分钟", minutes);
        var hours = minutes / 60;
        var remainder = minutes % 60;
        if (remainder == 0)
            return hours == 1 ? UiText.T("每小时") : Format("每 {0} 小时", hours);
        if (hours == 1)
            return remainder == 1 ? UiText.T("每 1 小时 1 分钟") : Format("每 1 小时 {0} 分钟", remainder);
        return remainder == 1 ? Format("每 {0} 小时 1 分钟", hours) : Format("每 {0} 小时 {1} 分钟", hours, remainder);
    }

    private string WeekdayLabel(int? mask) => mask is null or 127
        ? UiText.T("每天") : string.Join(" / ", Weekdays.Where(d => (mask.Value & d.Bit) != 0).Select(d => d.Label));

    private string DateLabel(DateTimeOffset? date) => date is { } instant
        ? TimeZoneInfo.ConvertTime(instant, _displayZone).ToString("g", CultureInfo.CurrentCulture) : "–";
    private static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, UiText.T(key), args);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AdvancedLabel))]
    private bool _showAdvanced;
    public string AdvancedLabel => UiText.T(ShowAdvanced ? "隐藏高级设置" : "高级设置");
    public string EditorSaveLabel => UiText.T(_baseline is null ? "创建任务" : "保存任务");

    [RelayCommand]
    private void ToggleAdvanced() => ShowAdvanced = !ShowAdvanced;

    [RelayCommand]
    private void NewTask()
    {
        if (EditorOpen) return;
        // Project and model choices are already in memory; don't wait on SQLite
        // before presenting a blank draft. Save revalidates all selections.
        _allProjects = projectChoices();
        _allModels = modelChoices();
        Fill(null, null, null);
    }

    [RelayCommand]
    private async Task Edit(ScheduledSettingsRow? row)
    {
        if (row is not null) await TryEditExactAsync(row.Overview.Task.TaskId, _ => true);
    }

    internal async Task<bool> TryEditExactAsync(string taskId, Func<ScheduledTaskRecord, bool> stillAllowed,
        Action<Func<bool>>? revealOwningLocalScope = null)
    {
        if (EditorOpen || string.IsNullOrWhiteSpace(taskId)) return false;
        try
        {
            var store = await storeFactory();
            var baseline = await Task.Run(() => store.CaptureLocalDefinitionEdit(taskId));
            if (EditorOpen) return false;
            if (baseline is null || baseline.Definition.TaskId != taskId ||
                isVisible?.Invoke(baseline.Definition) == false || !stillAllowed(baseline.Definition))
            {
                Feedback = UiText.T("任务已更改，请刷新后重试。");
                return false;
            }
            if (revealOwningLocalScope is not null && !string.IsNullOrEmpty(baseline.Definition.EnvironmentHost))
                return false;
            _allProjects = projectChoices();
            _allModels = modelChoices();
            if (revealOwningLocalScope is not null && (EditorOpen || !stillAllowed(baseline.Definition)))
                return false;
            Fill(baseline, baseline.Definition, store);
            if (revealOwningLocalScope is null) return true;

            // Opening the editor and changing filters raise synchronous UI
            // notifications. Only this newly opened exact receipt may be
            // retired if its historical conversation has left in the meantime;
            // never cancel a different or newer editor.
            bool OwnsEdit() => EditorOpen && ReferenceEquals(_baseline, baseline) && stillAllowed(baseline.Definition);
            bool StillOwnsEdit()
            {
                if (OwnsEdit()) return true;
                if (EditorOpen && ReferenceEquals(_baseline, baseline)) Cancel();
                return false;
            }

            if (!StillOwnsEdit()) return false;
            RevealLocalTaskScope(baseline.Definition, OwnsEdit);
            if (!StillOwnsEdit()) return false;
            // Complete the UI handoff inside this ownership check instead of
            // awaiting back into a potentially retired conversation visit.
            revealOwningLocalScope(StillOwnsEdit);
            if (!StillOwnsEdit()) return false;

            // Selecting the same Settings page does not necessarily reload
            // its prior list. Use the existing quiet read, which leaves a live
            // editor's selections alone and retires older refresh revisions.
            _ = RefreshAsync(quiet: true);
            return true;
        }
        catch (Exception error) when (IsStorageError(error))
        {
            Feedback = UiText.T("无法读取本机定时任务。");
            return false;
        }
    }

    private void Fill(ScheduledDefinitionEditBaseline? baseline, ScheduledTaskRecord? record, ScheduledTaskService? store)
    {
        _baseline = baseline;
        TaskName = record?.Title ?? "";
        Prompt = record?.Prompt ?? "";
        Trigger = record?.TriggerKind ?? ScheduleTriggerKind.FixedTime;
        ScheduleValue = record is null ? GetDefaultScheduleValue(Trigger) : Trigger switch
        {
            ScheduleTriggerKind.Interval => ScheduledIntervalEditorText.Format(record.IntervalMs),
            ScheduleTriggerKind.Once => record.RunAt is { } at ? store!.FormatOnceEditorTime(at) : "",
            _ => record.TimeOfDay ?? "09:00"
        };
        foreach (var day in Weekdays) day.Selected = ((record?.WeekdayMask ?? 127) & day.Bit) != 0;
        WorkspaceModes =
        [
            new(ProjectMode, UiText.T("项目工作区")),
            new(WorktreeMode, UiText.T("新工作树")),
            new(CheckoutMode, UiText.T("指定检出"))
        ];
        Projects = record is null ? _allProjects
            : _allProjects.Where(project => SameHost(project.Host, record.EnvironmentHost)).ToArray();
        SelectedProject = record is null
            ? Projects.FirstOrDefault(project => IsProject(project, ProjectFilter?.Id, ProjectFilter?.Host)) ??
                Projects.FirstOrDefault(project => IsInFilter(project.Host))
            : Projects.FirstOrDefault(project => IsProject(project, record.ProjectId, record.EnvironmentHost));
        OnSelectedProjectChanged(SelectedProject);
        SelectedModel = record is null ? Models.FirstOrDefault()
            : Models.FirstOrDefault(model => IsModel(model, record.ProviderId, record.ProviderDriver, record.ModelId, record.EnvironmentHost));
        Destination = Destinations.FirstOrDefault(target => target.Id == record?.DestinationThreadId);
        RestoreReasoningEffort(record?.ReasoningEffort);
        SelectedWorkspaceMode = WorkspaceModes.FirstOrDefault(choice => choice.Mode ==
            (record?.DestinationThreadId is null ? record?.WorkspaceMode ?? ProjectMode : ProjectMode));
        WorkspaceBaseBranch = record?.WorkspaceBaseBranch ?? "";
        WorkspaceCheckout = record?.WorkspaceCheckout ?? "";
        Enabled = record?.Enabled ?? false;
        AllowBackground = workerRegistration?.AllowsScheduledTask(record) == true;
        Feedback = record is not null && SelectedProject is null
            ? UiText.T("原项目不再属于已保存的运行环境；请在同一环境重新选择项目，不会自动切换。")
            : record is not null && (SelectedModel is null || Destination is null)
                ? UiText.T("目标项目、模型或会话已更改；请刷新后重新确认。") : "";
        DeleteConfirmation = false;
        EditorOpen = true;
        if (WebhookPanel is { } webhook && record is not null)
        {
            _webhookDraftSnapshot = CaptureWebhookDraft();
            foreach (var day in Weekdays) day.PropertyChanged += OnWebhookWeekdayChanged;
            webhook.SelectEditorTask(record);
            NotifyWebhookDraftChanged();
        }
        NotifyWebhookEditor();
        OnPropertyChanged(nameof(EditorHeading));
        OnPropertyChanged(nameof(EditorSaveLabel));
    }

    partial void OnEditorOpenChanged(bool value)
    {
        if (!value)
        {
            foreach (var day in Weekdays) day.PropertyChanged -= OnWebhookWeekdayChanged;
            _webhookDraftSnapshot = null;
            if (WebhookPanel is { } webhook)
            {
                webhook.EditorTaskUnchanged = false;
                webhook.SelectEditorTask(null);
            }
            OnPropertyChanged(nameof(WebhookDraftChanged));
        }
        NotifyWebhookEditor();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EditorOpen) or nameof(SelectedProject) or nameof(SelectedModel) or
            nameof(Destination) or nameof(SelectedWorkspaceMode) or nameof(WorkspaceBaseBranch) or
            nameof(WorkspaceCheckout) or nameof(TaskName) or nameof(Prompt) or nameof(Enabled))
            ++_branchEditGeneration;
        base.OnPropertyChanged(e);
        if (_webhookDraftSnapshot is not null && e.PropertyName is nameof(TaskName) or nameof(Prompt)
            or nameof(Trigger) or nameof(ScheduleValue) or nameof(SelectedProject) or nameof(SelectedModel)
            or nameof(Destination) or nameof(SelectedWorkspaceMode) or nameof(WorkspaceBaseBranch)
            or nameof(WorkspaceCheckout) or nameof(Enabled) or nameof(AllowBackground) or nameof(SelectedReasoningEffort))
            NotifyWebhookDraftChanged();
    }

    private void OnWebhookWeekdayChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScheduledWeekday.Selected)) NotifyWebhookDraftChanged();
    }

    private void NotifyWebhookDraftChanged()
    {
        if (WebhookPanel is { } webhook) webhook.EditorTaskUnchanged = !WebhookDraftChanged;
        OnPropertyChanged(nameof(WebhookDraftChanged));
    }

    private void NotifyWebhookEditor()
    {
        OnPropertyChanged(nameof(ShowWebhookEditor));
        OnPropertyChanged(nameof(ShowWebhookSavedTask));
        OnPropertyChanged(nameof(ShowWebhookHelp));
    }

    [RelayCommand]
    private void Cancel()
    {
        EditorOpen = false;
        DeleteConfirmation = false;
        PendingDeletion = null;
        Feedback = "";
    }

    private static string WorkspaceBranchLabel(string? branch)
    {
        const string remotePrefix = "refs/remotes/";
        return branch is null ? "" : branch.StartsWith(remotePrefix, StringComparison.Ordinal)
            ? branch[remotePrefix.Length..] : branch;
    }

    [RelayCommand]
    private async Task Save()
    {
        if (_baseline is { } editing && (SelectedProject is null || !SameHost(SelectedProject.Host, editing.Definition.EnvironmentHost)))
        { Feedback = UiText.T("原项目不再属于已保存的运行环境；请在同一环境重新选择项目，不会自动切换。"); return; }
        if (SelectedProject is not { } project || SelectedModel is not { } model || Destination is not { } destination ||
            string.IsNullOrWhiteSpace(TaskName) || TaskName.Trim().Length > 128 || string.IsNullOrWhiteSpace(Prompt) ||
            !ComposerSubmissionValidator.ValidateProviderTurn(Prompt, null).CanDispatch)
        { Feedback = UiText.T("请填写名称、提示词、项目、模型和目标会话。"); return; }
        var mode = destination.Id is not null ? ProjectMode : SelectedWorkspaceMode?.Mode;
        var rawBranch = WorkspaceBaseBranch;
        var branch = mode == WorktreeMode ? rawBranch.Trim(BranchAsciiWhitespace) : null;
        var checkout = mode == CheckoutMode ? WorkspaceCheckout.Trim() : null;
        if (mode is null || mode == WorktreeMode && string.IsNullOrEmpty(branch) &&
            (resolveLocalWorktreeDefault is null || !string.IsNullOrEmpty(project.Host)) ||
            mode == CheckoutMode && string.IsNullOrEmpty(checkout))
        { Feedback = UiText.T("请填写有效的基础分支或绝对检出路径。"); return; }
        var baseline = _baseline;
        var branchGeneration = _branchEditGeneration;
        var effort = ReasoningEffortId;
        var allowBackground = AllowBackground && CanAllowBackground;
        try
        {
            if (mode == WorktreeMode && branch is "")
            {
                branch = resolveLocalWorktreeDefault is { } resolve ? await resolve(project) : null;
                if (!EditorOpen || _branchEditGeneration != branchGeneration || !ReferenceEquals(_baseline, baseline))
                    return;
                if (branch is null)
                {
                    Feedback = UiText.T("无法验证项目的默认分支，请明确选择基础分支。");
                    return;
                }
            }
            var store = await storeFactory();
            if ((AllowBackground && CanAllowBackground) != allowBackground || !EditorOpen || !ReferenceEquals(_baseline, baseline) ||
                SelectedProject != project || SelectedModel != model || ReasoningEffortId != effort ||
                Destination != destination || (destination.Id is null && SelectedWorkspaceMode?.Mode != mode) ||
                (mode == WorktreeMode && (_branchEditGeneration != branchGeneration ||
                    !string.Equals(WorkspaceBaseBranch, rawBranch, StringComparison.Ordinal))) ||
                (mode == CheckoutMode && WorkspaceCheckout.Trim() != checkout))
                return;
            if (!projectChoices().Any(choice => IsProject(choice, project.Id, project.Host)) ||
                !modelChoices().Any(choice => IsModel(choice, model.ProviderId, model.Driver, model.ModelId, project.Host)) ||
                !SameHost(model.Host, project.Host) ||
                (destination.Id is { } threadId && !threadChoices(project.Id).Any(thread => thread.Id == threadId &&
                    IsModel(model, thread.ProviderId, thread.Driver, thread.ModelId, project.Host))))
            { Feedback = UiText.T("目标项目、模型或会话已更改；请刷新后重新确认。"); return; }
            if (effort is not null && (destination.Id is not null || !modelChoices().Any(choice =>
                IsModel(choice, model.ProviderId, model.Driver, model.ModelId, project.Host) &&
                choice.EffortOptions?.Any(option => option.Id == effort) == true)))
            { Feedback = UiText.T("所选推理强度已不可用，请重新选择。"); return; }
            long? interval = null;
            string? time = null;
            DateTimeOffset? once = null;
            int? days = null;
            var entered = ScheduleValue.Trim();
            if (Trigger == ScheduleTriggerKind.Interval)
                interval = ScheduledIntervalEditorText.ParseMilliseconds(entered);
            if (Trigger == ScheduleTriggerKind.FixedTime && TimeOnly.TryParseExact(entered, ["H:mm", "HH:mm"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var tod))
            {
                time = tod.ToString("HH:mm", CultureInfo.InvariantCulture);
                days = Weekdays.Where(day => day.Selected).Aggregate(0, (mask, day) => mask | day.Bit);
            }
            if (Trigger == ScheduleTriggerKind.Once)
            {
                var previous = _baseline?.Definition is { TriggerKind: ScheduleTriggerKind.Once } priorOnce ? priorOnce.RunAt : null;
                once = store.ParseOnceEditorTime(entered, previous);
                if (once is { } timePoint && timePoint <= store.UtcNow && previous != once)
                    once = null;
            }
            if (Trigger == ScheduleTriggerKind.Interval && interval is null || Trigger == ScheduleTriggerKind.FixedTime &&
                (time is null || days is null or 0) || Trigger == ScheduleTriggerKind.Once && once is null)
            { Feedback = UiText.T("请输入有效的运行时间；间隔至少一分钟，固定时间至少选择一天。"); return; }
            var record = new ScheduledTaskRecord(_baseline?.Definition.TaskId ?? "", TaskName.Trim(), Prompt,
                Trigger, Enabled, interval, time, once, WeekdayMask: days, ProjectId: project.Id,
                ProviderId: model.ProviderId, ModelId: model.ModelId, ProviderDriver: model.Driver, DestinationThreadId: destination.Id,
                EnvironmentHost: HostId(project.Host), WorkspaceMode: mode == ProjectMode && _baseline?.Definition.WorkspaceMode != ProjectMode ? null : mode,
                WorkspaceBaseBranch: branch, WorkspaceCheckout: checkout, ReasoningEffort: effort);
            // Keep a different platform's authorization only for an unchanged execution route and prompt.
            // Enabling Linux does not copy the historical macOS flag (nor the reverse).
            var prior = baseline?.Definition;
            var sameExecution = prior is not null && SameBackgroundExecution(prior, record);
            record = record with
            {
                AllowBackground = workerRegistration is { IsSupported: true, UsesLinuxSystemd: false }
                    ? allowBackground : sameExecution && prior!.AllowBackground,
                AllowLinuxBackground = workerRegistration?.UsesLinuxSystemd == true
                    ? allowBackground : sameExecution && prior!.AllowLinuxBackground
            };
            var state = store.PreviewDefinition(record);
            if (state.Status is ScheduledDefinitionStatus.Invalid or ScheduledDefinitionStatus.NoRepresentableOccurrence ||
                state.Status == ScheduledDefinitionStatus.Expired && _baseline?.Definition.RunAt != once)
            {
                Feedback = UiText.T(state.Status == ScheduledDefinitionStatus.Invalid && mode is WorktreeMode or CheckoutMode
                    ? "请填写有效的基础分支或绝对检出路径。"
                    : "请输入有效的运行时间；间隔至少一分钟，固定时间至少选择一天。");
                return;
            }
            if (baseline is null) await Task.Run(() => store.Upsert(record));
            else
            {
                var outcome = await Task.Run(() => store.TryApplyLocalDefinitionEdit(baseline, record));
                if (outcome is not (ScheduledDefinitionEditStatus.Updated or ScheduledDefinitionEditStatus.Unchanged))
                { Feedback = UiText.T("任务已更改或计划无效，请重新打开确认。"); return; }
            }
            Cancel();
            await RefreshAsync(quiet: true);
        }
        catch (Exception error) when (IsStorageError(error) || error is ArgumentException)
        { Feedback = UiText.T("无法保存任务；请检查运行时间。"); }
    }

    [RelayCommand]
    private async Task Toggle(ScheduledSettingsRow? row)
    {
        if (row is null || !row.CanToggle) return;
        var task = row.Overview.Task;
        if (!row.IsEnabled && (!projectChoices().Any(project => IsProject(project, task.ProjectId, task.EnvironmentHost)) ||
            !modelChoices().Any(model => IsModel(model, task.ProviderId, task.ProviderDriver, task.ModelId, task.EnvironmentHost))))
        { Feedback = UiText.T("目标项目、模型或会话已更改；请刷新后重新确认。"); return; }
        try
        {
            var store = await storeFactory();
            var taskId = row.Overview.Task.TaskId;
            var baseline = await Task.Run(() => store.CaptureLocalDefinitionEdit(taskId));
            var status = baseline is not null && ScheduledTaskService.MatchesDefinition(baseline.Definition, row.Overview.Task)
                ? await Task.Run(() => store.TryApplyLocalDefinitionEdit(baseline, baseline.Definition with { Enabled = !row.IsEnabled }))
                : ScheduledDefinitionEditStatus.Stale;
            if (status is not (ScheduledDefinitionEditStatus.Updated or ScheduledDefinitionEditStatus.Unchanged))
                Feedback = UiText.T("任务已更改或计划无效，请重新打开确认。");
            await RefreshAsync(quiet: true);
        }
        catch (Exception error) when (IsStorageError(error)) { Feedback = UiText.T("无法保存任务；请检查运行时间。"); }
    }

    [RelayCommand]
    private void RequestDelete(ScheduledSettingsRow? row)
    {
        if (row is null || row.IsRunning) return;
        PendingDeletion = row;
        DeleteConfirmation = true;
    }

    [RelayCommand]
    private async Task Delete()
    {
        if (PendingDeletion is not { } pending || running(pending.Overview.Task.TaskId)) return;
        try
        {
            var store = await storeFactory();
            var id = pending.Overview.Task.TaskId;
            var b = await Task.Run(() => store.CaptureLocalDefinitionEdit(id));
            // Recheck after the asynchronous read; a local timer may now own the run.
            if (running(id)) { Feedback = UiText.T("此任务正在运行。"); return; }
            var removed = b is not null && ScheduledTaskService.MatchesDefinition(b.Definition, pending.Overview.Task) &&
                store.TryDeleteLocalDefinition(b);
            if (!removed) { Feedback = UiText.T("任务已更改，请刷新后重试。"); return; }
            Cancel();
            await RefreshAsync(quiet: true);
        }
        catch (Exception error) when (IsStorageError(error)) { Feedback = UiText.T("无法删除任务。"); }
    }

    [RelayCommand]
    private async Task RunNow(ScheduledSettingsRow? row)
    {
        if (row is null || !row.CanRun) return;
        Feedback = "";
        if (await run(row.Overview.Task) is { } error) Feedback = UiText.T(error);
        await RefreshAsync(quiet: true);
    }

    [RelayCommand]
    private void OpenRun(ScheduledSettingsRow? row)
    {
        if (row?.Overview.Task.LastThreadId is { Length: > 0 } id) openConversation(id);
    }

    internal static bool IsStorageError(Exception error) => error is IOException or UnauthorizedAccessException
        or System.Data.Common.DbException or TimeZoneNotFoundException or InvalidTimeZoneException;

    public int ScheduleTypeIndex
    {
        get => Trigger switch { ScheduleTriggerKind.Once => 1, ScheduleTriggerKind.Interval => 2, _ => 0 };
        set => Trigger = value switch { 1 => ScheduleTriggerKind.Once, 2 => ScheduleTriggerKind.Interval, _ => ScheduleTriggerKind.FixedTime };
    }
}
