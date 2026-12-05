using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Automation;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed record ScheduledProjectChoice(string Id, string Label);
public sealed record ScheduledModelChoice(string ProviderId, string Driver, string ModelId, string Label);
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
    public string ToggleLabel => UiText.T(IsEnabled ? "暂停任务" : "启用任务");
}

public sealed partial class ScheduledTasksPageViewModel(
    Func<Task<ScheduledTaskService>> storeFactory,
    Func<IReadOnlyList<ScheduledProjectChoice>> projectChoices,
    Func<IReadOnlyList<ScheduledModelChoice>> modelChoices,
    Func<string, IReadOnlyList<ScheduledThreadChoice>> threadChoices,
    Func<ScheduledTaskRecord, Task<string?>> run,
    Action<string> openConversation, Func<string, bool> running) : ViewModelBase
{
    private ScheduledDefinitionEditBaseline? _baseline;
    private IReadOnlyList<ScheduledTaskOverview> _overview = [];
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
    [ObservableProperty] private IReadOnlyList<ScheduledProjectChoice> _projectFilters = [];
    [ObservableProperty] private IReadOnlyList<ScheduledModelChoice> _models = [];
    [ObservableProperty] private IReadOnlyList<ScheduledThreadChoice> _destinations = [];
    [ObservableProperty] private ScheduledProjectChoice? _projectFilter;
    [ObservableProperty] private ScheduledProjectChoice? _selectedProject;
    [ObservableProperty] private ScheduledModelChoice? _selectedModel;
    [ObservableProperty] private ScheduledThreadChoice? _destination;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCalendar), nameof(IsOnce), nameof(IsInterval))]
    private ScheduleTriggerKind _trigger = ScheduleTriggerKind.FixedTime;
    [ObservableProperty] private string _taskName = "";
    [ObservableProperty] private string _prompt = "";
    [ObservableProperty] private string _scheduleValue = "";
    [ObservableProperty] private bool _enabled;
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
    public bool CanSelectModel => Destination?.ProviderId is null;
    public string EditorHeading => UiText.T(_baseline is null ? "新建定时任务" : "编辑定时任务");

    partial void OnProjectFilterChanged(ScheduledProjectChoice? value) => BuildRows();
    partial void OnSelectedProjectChanged(ScheduledProjectChoice? value)
    {
        Destinations = [new(null, UiText.T("每次新建会话")), .. (value is null ? [] : threadChoices(value.Id))];
        Destination = Destinations[0];
    }
    partial void OnDestinationChanged(ScheduledThreadChoice? value)
    {
        if (value?.ProviderId is { } providerId)
            SelectedModel = Models.FirstOrDefault(model => model.ProviderId == providerId &&
                model.Driver == value.Driver && model.ModelId == value.ModelId);
        OnPropertyChanged(nameof(CanSelectModel));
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
            var result = await Task.Run(store.ListOverview);
            if (revision != _refreshRevision) return;
            // A running task can refresh the list while the editor is open.
            // Do not replace a live draft's ComboBox sources or selections.
            if (!EditorOpen)
            {
                var selected = ProjectFilter?.Id;
                Projects = projectChoices();
                Models = modelChoices();
                ProjectFilters = [new("", UiText.T("所有项目")), .. Projects];
                ProjectFilter = ProjectFilters.FirstOrDefault(p => p.Id == selected) ?? ProjectFilters[0];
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
        var filter = ProjectFilter?.Id;
        Rows = _overview.Where(x => string.IsNullOrEmpty(filter) || x.Task.ProjectId == filter)
            .Select(x =>
            {
                var t = x.Task;
                var project = Projects.FirstOrDefault(p => p.Id == t.ProjectId);
                var model = Models.FirstOrDefault(m => m.ProviderId == t.ProviderId && m.ModelId == t.ModelId && m.Driver == t.ProviderDriver);
                var live = running(t.TaskId);
                var summary = t.TriggerKind switch
                {
                    ScheduleTriggerKind.Interval => Format("每 {0} 分钟", (t.IntervalMs ?? 0) / 60_000),
                    ScheduleTriggerKind.Once => Format("仅一次：{0}", DateLabel(t.RunAt)),
                    _ => Format("{0} · {1}", WeekdayLabel(t.WeekdayMask), t.TimeOfDay ?? "")
                };
                var next = t.Enabled ? x.NextAt is null ? UiText.T("无后续计划") : Format("下次：{0}", DateLabel(x.NextAt)) : UiText.T("已暂停");
                var lastStatus = t.LastRunStatus switch
                {
                    "running" => live ? "正在运行" : "结果未确认",
                    "completed" => "已完成", "failed" => "失败", "interrupted" => "已中断", _ => ""
                };
                var last = t.LastRunAt is null ? UiText.T("尚未运行") : Format("上次：{0} · {1}", DateLabel(t.LastRunAt), UiText.T(lastStatus));
                return new ScheduledSettingsRow(x, $"{project?.Label ?? UiText.T("项目不可用")} · {model?.Label ?? t.ModelId ?? UiText.T("模型不可用")} · {summary}",
                    next, last, live, project is not null && model is not null && !live);
            }).ToArray();
    }

    private string WeekdayLabel(int? mask) => mask is null or 127
        ? UiText.T("每天") : string.Join(" / ", Weekdays.Where(d => (mask.Value & d.Bit) != 0).Select(d => d.Label));

    private string DateLabel(DateTimeOffset? date) => date is { } instant
        ? TimeZoneInfo.ConvertTime(instant, _displayZone).ToString("g", CultureInfo.CurrentCulture) : "–";
    private static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, UiText.T(key), args);

    [RelayCommand]
    private async Task NewTask()
    {
        await RefreshAsync(quiet: true);
        Fill(null, null, null);
    }

    [RelayCommand]
    private async Task Edit(ScheduledSettingsRow? row)
    {
        if (row is null) return;
        try
        {
            var store = await storeFactory();
            var baseline = await Task.Run(() => store.CaptureLocalDefinitionEdit(row.Overview.Task.TaskId));
            if (baseline is null) { Feedback = UiText.T("任务已更改，请刷新后重试。"); return; }
            Fill(baseline, baseline.Definition, store);
        }
        catch (Exception error) when (IsStorageError(error)) { Feedback = UiText.T("无法读取本机定时任务。"); }
    }

    private void Fill(ScheduledDefinitionEditBaseline? baseline, ScheduledTaskRecord? record, ScheduledTaskService? store)
    {
        _baseline = baseline;
        TaskName = record?.Title ?? "";
        Prompt = record?.Prompt ?? "";
        Trigger = record?.TriggerKind ?? ScheduleTriggerKind.FixedTime;
        ScheduleValue = record is null ? GetDefaultScheduleValue(Trigger) : Trigger switch
        {
            ScheduleTriggerKind.Interval => ((record.IntervalMs ?? 60_000) / 60_000).ToString(CultureInfo.InvariantCulture),
            ScheduleTriggerKind.Once => record.RunAt is { } at ? store!.ToLocalTime(at).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "",
            _ => record.TimeOfDay ?? "09:00"
        };
        foreach (var day in Weekdays) day.Selected = ((record?.WeekdayMask ?? 127) & day.Bit) != 0;
        SelectedProject = record is null
            ? Projects.FirstOrDefault(p => p.Id == ProjectFilter?.Id) ?? Projects.FirstOrDefault()
            : Projects.FirstOrDefault(p => p.Id == record.ProjectId);
        OnSelectedProjectChanged(SelectedProject);
        SelectedModel = record is null ? Models.FirstOrDefault()
            : Models.FirstOrDefault(m => m.ProviderId == record.ProviderId && m.ModelId == record.ModelId && m.Driver == record.ProviderDriver);
        Destination = Destinations.FirstOrDefault(t => t.Id == record?.DestinationThreadId);
        Enabled = record?.Enabled ?? false;
        Feedback = "";
        DeleteConfirmation = false;
        EditorOpen = true;
        OnPropertyChanged(nameof(EditorHeading));
    }

    [RelayCommand]
    private void Cancel()
    {
        EditorOpen = false;
        DeleteConfirmation = false;
        PendingDeletion = null;
        Feedback = "";
    }

    [RelayCommand]
    private async Task Save()
    {
        if (SelectedProject is not { } project || SelectedModel is not { } model || Destination is null ||
            string.IsNullOrWhiteSpace(TaskName) || TaskName.Trim().Length > 128 || string.IsNullOrWhiteSpace(Prompt) ||
            !ComposerSubmissionValidator.ValidateProviderTurn(Prompt, null).CanDispatch)
        { Feedback = UiText.T("请填写名称、提示词、项目、模型和目标会话。"); return; }
        try
        {
            var store = await storeFactory();
            long? interval = null;
            string? time = null;
            DateTimeOffset? once = null;
            int? days = null;
            var entered = ScheduleValue.Trim();
            if (Trigger == ScheduleTriggerKind.Interval &&
                int.TryParse(entered, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && minutes >= 1)
                interval = minutes * 60_000L;
            if (Trigger == ScheduleTriggerKind.FixedTime && TimeOnly.TryParseExact(entered, ["H:mm", "HH:mm"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var tod))
            {
                time = tod.ToString("HH:mm", CultureInfo.InvariantCulture);
                days = Weekdays.Where(day => day.Selected).Aggregate(0, (mask, day) => mask | day.Bit);
            }
            if (Trigger == ScheduleTriggerKind.Once && DateTime.TryParseExact(entered, "yyyy-MM-dd HH:mm",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var wall))
            {
                var previous = _baseline?.Definition.RunAt;
                once = previous is { } p && store.ToLocalTime(p).DateTime == wall ? p : store.FromLocalTime(wall);
                if (once is { } timePoint && timePoint <= store.UtcNow &&
                    (previous != once || _baseline?.Definition.TriggerKind != ScheduleTriggerKind.Once))
                    once = null;
            }
            var record = new ScheduledTaskRecord(_baseline?.Definition.TaskId ?? "", TaskName.Trim(), Prompt,
                Trigger, Enabled, interval, time, once, WeekdayMask: days, ProjectId: project.Id,
                ProviderId: model.ProviderId, ModelId: model.ModelId, ProviderDriver: model.Driver, DestinationThreadId: Destination.Id);
            var state = store.PreviewDefinition(record);
            if (state.Status is ScheduledDefinitionStatus.Invalid or ScheduledDefinitionStatus.NoRepresentableOccurrence ||
                state.Status == ScheduledDefinitionStatus.Expired && _baseline?.Definition.RunAt != once)
            { Feedback = UiText.T("请输入有效的运行时间；间隔至少一分钟，固定时间至少选择一天。"); return; }
            var baseline = _baseline;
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
        if (row is null) return;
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
