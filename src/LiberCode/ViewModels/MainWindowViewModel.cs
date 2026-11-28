using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Helpers;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly IOrchestrationEngine _engine;
    private bool _syncingThread;
    private readonly Dictionary<string, ChatTurnViewModel> _turnModels = [];

    public bool UsesLeftWindowChrome => DesktopWindowChrome.ButtonsOnLeft;
    public bool UsesRightWindowChrome => !UsesLeftWindowChrome;
    public double LeftCaptionInset => DesktopWindowChrome.LeftCaptionInset;
    public string ShortcutModifier => OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";
    public string SearchShortcut => ShortcutModifier + "K";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdatePillText))]
    private bool _hasUpdateAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdatePillText))]
    private string _availableUpdateVersion = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdatePillText))]
    private bool _isDownloadingUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdatePillText))]
    private double _updateDownloadProgress;

    [ObservableProperty]
    private string _updateStatusText = "当前已是最新版本";

    [ObservableProperty]
    private string _updateReleaseNotes = "";

    public string UpdatePillText => IsDownloadingUpdate
        ? $"{(int)Math.Round(UpdateDownloadProgress)}%"
        : $"↑ {AvailableUpdateVersion}";

    private readonly LiberCode.Core.Updates.UpdateService _updateService = new();
    private LiberCode.Core.Updates.AvailableUpdate? _pendingUpdate;

    [RelayCommand]
    private async Task CheckForUpdateAsync()
    {
        UpdateStatusText = "正在检查更新…";
        try
        {
            var current = LiberCode.Core.Updates.AppVersionProvider.GetCurrentVersion();
            var found = await _updateService.CheckForUpdateAsync(current);
            if (found is not null)
            {
                _pendingUpdate = found;
                AvailableUpdateVersion = found.Version.ToString(3);
                UpdateReleaseNotes = found.ReleaseNotes;
                HasUpdateAvailable = true;
                UpdateStatusText = $"发现新版本 {found.TagName}";
            }
            else
            {
                HasUpdateAvailable = false;
                UpdateStatusText = $"当前已是最新版本 (v{current.ToString(3)})";
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText = $"检查更新失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DownloadUpdateAsync()
    {
        if (_pendingUpdate?.MatchedAsset is not { } asset || IsDownloadingUpdate)
            return;

        IsDownloadingUpdate = true;
        UpdateDownloadProgress = 0;
        UpdateStatusText = $"正在下载 {asset.Name}…";
        try
        {
            var progress = new Progress<double>(pct =>
            {
                UpdateDownloadProgress = pct;
                UpdateStatusText = $"正在下载 {asset.Name} ({(int)Math.Round(pct)}%)";
            });
            var dir = Path.Combine(Path.GetTempPath(), "libercode-updates");
            var saved = await _updateService.DownloadAssetAsync(asset, dir, progress);
            UpdateStatusText = $"下载完成：{Path.GetFileName(saved)}";
        }
        catch (Exception ex)
        {
            UpdateStatusText = $"下载失败：{ex.Message}";
        }
        finally
        {
            IsDownloadingUpdate = false;
        }
    }

    public IReadOnlyList<ProviderInstanceInfo> Providers { get; }
    public ObservableCollection<ChatTurnViewModel> ActiveTurns { get; } = [];
    public SettingsViewModel Settings { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConversationTitle), nameof(IsActiveThreadRunning), nameof(CanSteer), nameof(IsDemoConversation))]
    private ThreadRecord? _activeThread;

    [ObservableProperty]
    private bool _isSidebarOpen = true;

    [ObservableProperty]
    private bool _isThreadDetailsOpen = true;

    [ObservableProperty]
    private bool _isSettingsOpen;

    [ObservableProperty]
    private bool _isPreviousAgentsOpen = true;

    public bool IsDemoConversation => _exampleThreadId is not null && ActiveThread?.ThreadId == _exampleThreadId;
    public string ConversationTitle => IsDemoConversation ? "Session history" : ActiveThread?.Title ?? "新会话";

    public bool CanSteer => ActiveThread?.Status == ThreadStatus.Running;
    public bool IsActiveThreadRunning => ActiveThread is not null && IsRunning(ActiveThread);
    public static bool IsRunning(ThreadRecord thread) => thread.Status is
        ThreadStatus.Preparing or ThreadStatus.Queued or ThreadStatus.Starting or ThreadStatus.Running or ThreadStatus.Waiting;

    public MainWindowViewModel(IOrchestrationEngine engine)
    {
        _engine = engine;
        Providers = BuiltInProviderCatalog.GetDefaultInstances();
        Settings = new SettingsViewModel(Providers);
        InitializePicker();
        LoadWorkspace();
    }

    partial void OnActiveThreadChanged(ThreadRecord? oldValue, ThreadRecord? newValue)
    {
        if (oldValue?.ThreadId != newValue?.ThreadId)
        {
            foreach (var turn in ActiveTurns)
                turn.SecretText = "";
            ActiveTurns.Clear();
            if (newValue is not null)
            {
                foreach (var record in newValue.Turns)
                    AddTurnModel(record);
            }

            SyncThreadSelection(newValue);
            UpdateThreadRows();
            NotifyQueue();
        }
        RefreshInspector(oldValue?.ThreadId != newValue?.ThreadId);
    }

    private void AddTurnModel(ChatTurnRecord record)
    {
        if (!_turnModels.TryGetValue(record.TurnId, out var model) || model.Record != record)
            _turnModels[record.TurnId] = model = new ChatTurnViewModel(record, record.TurnId == _exampleTurnId);
        ActiveTurns.Add(model);
    }

    private void SyncThreadSelection(ThreadRecord? thread)
    {
        if (thread is null)
            return;

        _syncingThread = true;
        try
        {
            var provider = Providers.FirstOrDefault(item => item.InstanceId == thread.Selection.InstanceId);
            var model = provider?.Models.FirstOrDefault(item => item.Id == thread.Selection.ModelId);
            if (provider is not null && model is not null)
                SetModel(provider, model, thread.Selection.Effort);
            ActiveRuntimeMode = thread.RuntimeMode;
        }
        finally
        {
            _syncingThread = false;
        }
    }

    private void UpdateThread(ThreadRecord thread, bool preserveTimeline = false)
    {
        var index = Threads.ToList().FindIndex(item => item.ThreadId == thread.ThreadId);
        if (index >= 0)
        {
            var previous = Threads[index];
            if (_demoThreads.Contains(thread.ThreadId))
                thread = thread with { DeviceLabel = previous.DeviceLabel, IsPinned = previous.IsPinned, IsSettled = previous.IsSettled };
            if (preserveTimeline)
                thread = thread with { Turns = previous.Turns, Status = previous.Status, UpdatedRelative = previous.UpdatedRelative };
            Threads[index] = thread;
        }
        ActiveThread = thread;
        UpdateThreadRows();
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;

    [RelayCommand]
    private void ToggleThreadDetails() => IsThreadDetailsOpen = !IsThreadDetailsOpen;

    [RelayCommand]
    private void ToggleSettings() => IsSettingsOpen = !IsSettingsOpen;

    [RelayCommand]
    private void OpenAbout()
    {
        Settings.OpenPage("About");
        IsSettingsOpen = true;
    }
}
