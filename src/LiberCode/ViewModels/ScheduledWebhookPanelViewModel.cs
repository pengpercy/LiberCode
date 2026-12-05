using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Automation;

namespace LiberCode.ViewModels;

public sealed record ScheduledWebhookTaskOption(ScheduledTaskRecord Task)
{
    public string Label => Task.Title;
}

public sealed record ScheduledWebhookDeliveryRow(string Time, string Outcome);

public sealed partial class ScheduledWebhookPanelViewModel(
    Func<Task<bool>> start,
    Func<Task> stop,
    Func<bool> isListening,
    Func<ScheduledTaskRecord, string?, string?, string?, Task<ScheduledWebhookEnrollment?>> enroll,
    Func<string, Task<bool>> revoke,
    Func<string, Task<IReadOnlyList<ScheduledWebhookEndpoint>>> endpoints,
    Func<string, Task<IReadOnlyList<ScheduledWebhookDelivery>>> deliveries) : ViewModelBase
{
    private ScheduledWebhookEndpoint? _current;
    private int _revision;
    [ObservableProperty] private IReadOnlyList<ScheduledWebhookTaskOption> _choices = [];
    [ObservableProperty] private ScheduledWebhookTaskOption? _selectedTask;
    [ObservableProperty] private IReadOnlyList<ScheduledWebhookDeliveryRow> _history = [];
    [ObservableProperty] private string _filterPath = "";
    [ObservableProperty] private string _filterValue = "";
    [ObservableProperty] private string _endpointUrl = "";
    [ObservableProperty] private string _oneTimeSecret = "";
    [ObservableProperty] private string _feedback = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private bool _confirmRevoke;
    public bool IsListening => isListening();
    public bool HasSelection => SelectedTask is not null;
    public bool HasEndpoint => _current is not null;
    public bool HasSecret => OneTimeSecret.Length > 0;
    public bool HasFeedback => Feedback.Length > 0;
    public bool NoHistory => History.Count == 0;
    public bool CanEnroll => !Busy && SelectedTask is { } option && MainWindowViewModel.IsScheduledWebhookEligible(option.Task);
    public string ToggleLabel => UiText.T(IsListening ? "停止本机监听" : "启动本机监听");
    public string ListenerLabel => UiText.T(IsListening ? "监听已开启" : "监听已关闭");
    public string EnrollmentLabel => UiText.T(HasEndpoint ? "轮换地址和签名密钥" : "生成地址和签名密钥");

    internal void UpdateChoices(IEnumerable<ScheduledTaskRecord> tasks)
    {
        var next = tasks.Select(t => new ScheduledWebhookTaskOption(t)).ToArray();
        // The settings list refreshes after each run. Do not clear a setup
        // form or one-time secret on a status-only refresh.
        if (Choices.Count == next.Length && Choices.Zip(next).All(pair =>
                ScheduledTaskService.MatchesDefinition(pair.First.Task, pair.Second.Task))) return;
        var previous = SelectedTask?.Task.TaskId;
        Choices = next;
        SelectedTask = Choices.FirstOrDefault(t => t.Task.TaskId == previous) ?? Choices.FirstOrDefault();
    }

    partial void OnSelectedTaskChanged(ScheduledWebhookTaskOption? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanEnroll));
        SetEndpoint(null, "");
        History = [];
        ForgetSecret();
        ConfirmRevoke = false;
        Feedback = "";
        _ = RefreshAsync(readFilter: true);
    }

    partial void OnBusyChanged(bool value) => OnPropertyChanged(nameof(CanEnroll));
    partial void OnOneTimeSecretChanged(string value) => OnPropertyChanged(nameof(HasSecret));
    partial void OnFeedbackChanged(string value) => OnPropertyChanged(nameof(HasFeedback));
    partial void OnHistoryChanged(IReadOnlyList<ScheduledWebhookDeliveryRow> value) => OnPropertyChanged(nameof(NoHistory));

    [RelayCommand]
    private async Task ToggleListening()
    {
        if (Busy) return;
        Busy = true;
        Feedback = "";
        try
        {
            if (IsListening) await stop();
            else if (!await start()) Feedback = UiText.T("无法启动本机 Webhook 监听。");
        }
        catch (Exception error) when (IsExpected(error))
        { Feedback = UiText.T("无法更改本机 Webhook 监听状态。"); }
        finally
        {
            Busy = false;
            OnPropertyChanged(nameof(IsListening));
            OnPropertyChanged(nameof(ListenerLabel));
            OnPropertyChanged(nameof(ToggleLabel));
        }
    }

    [RelayCommand]
    private async Task Configure()
    {
        if (!CanEnroll || SelectedTask is not { } selected) return;
        // Do not present stale settings as enrolled: runtime also binds a
        // separate exact persisted definition revision before dispatch.
        Busy = true;
        Feedback = "";
        ForgetSecret();
        try
        {
            var configured = await enroll(selected.Task, _current?.EndpointId, NullIfBlank(FilterPath), NullIfBlank(FilterValue));
            if (!ReferenceEquals(SelectedTask, selected)) return;
            if (configured is null)
            {
                Feedback = UiText.T("无法设置 Webhook。请确认任务和过滤条件。");
                return;
            }
            SetEndpoint(configured.Endpoint, configured.Url.AbsoluteUri);
            OneTimeSecret = configured.Secret;
            Feedback = UiText.T("签名密钥只显示这一次，请妥善保存。");
            History = [];
        }
        catch (Exception error) when (IsExpected(error))
        { Feedback = UiText.T("无法设置 Webhook。请确认任务和过滤条件。"); }
        finally { Busy = false; }
    }

    [RelayCommand]
    private void RequestRevoke() => ConfirmRevoke = HasEndpoint && !Busy;

    [RelayCommand]
    private void CancelRevoke() => ConfirmRevoke = false;

    [RelayCommand]
    private async Task ConfirmRevokeEndpoint()
    {
        if (!ConfirmRevoke || Busy || _current is not { } endpoint) return;
        Busy = true;
        try
        {
            if (await revoke(endpoint.EndpointId))
            {
                ForgetSecret();
                ConfirmRevoke = false;
                await RefreshAsync(readFilter: true);
            }
            else Feedback = UiText.T("无法撤销 Webhook，请刷新后重试。");
        }
        catch (Exception error) when (IsExpected(error))
        { Feedback = UiText.T("无法撤销 Webhook，请刷新后重试。"); }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task Refresh() => await RefreshAsync(readFilter: false);

    [RelayCommand]
    internal void ForgetSecret() => OneTimeSecret = "";

    private async Task RefreshAsync(bool readFilter)
    {
        var revision = ++_revision;
        try
        {
            var current = SelectedTask is { } selected ? (await endpoints(selected.Task.TaskId)).SingleOrDefault() : null;
            var history = current is null ? [] : await deliveries(current.EndpointId);
            if (revision != _revision) return;
            SetEndpoint(current, current is null ? "" : $"http://127.0.0.1:{MainWindowViewModel.DefaultScheduledWebhookPort}/libercode/webhooks/{current.EndpointId}");
            if (readFilter)
            {
                FilterPath = current?.FilterPath ?? "";
                FilterValue = current?.FilterValue ?? "";
            }
            History = history.Select(item => new ScheduledWebhookDeliveryRow(item.ReceivedAt.ToLocalTime().ToString("g"),
                UiText.T(item.Status switch
                {
                    "completed" => "已完成",
                    "failed" => "失败",
                    "interrupted" => "已中断",
                    "blocked" => "任务已阻止",
                    "stale" => "配置已更改",
                    _ => "已接收，结果未确认"
                }))).ToArray();
        }
        catch (Exception error) when (IsExpected(error))
        {
            if (revision == _revision)
            {
                SetEndpoint(null, "");
                History = [];
                Feedback = UiText.T("无法读取本机 Webhook 配置。");
            }
        }
    }

    private void SetEndpoint(ScheduledWebhookEndpoint? endpoint, string url)
    {
        _current = endpoint;
        EndpointUrl = url;
        OnPropertyChanged(nameof(HasEndpoint));
        OnPropertyChanged(nameof(EnrollmentLabel));
    }

    private static string? NullIfBlank(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    private static bool IsExpected(Exception error) => ScheduledTasksPageViewModel.IsStorageError(error) ||
        error is InvalidOperationException or ArgumentException or OperationCanceledException or System.Net.Sockets.SocketException;
}
