using LiberCode.Core.Projects;
using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly IOrchestrationEngine _engine;
    private SqliteOrchestrationEngine? PersistentEngine => IsStaticPreview ? null : _engine as SqliteOrchestrationEngine;
    private bool _syncingThread;
    private readonly ProviderSetup _providerSetup;
    private readonly ProviderSecrets _providerSecrets;
    public bool IsStaticPreview { get; }
    public bool IsImportedPreview { get; }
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

    internal void DisposeUpdater() => _updateService.Dispose();

    [RelayCommand]
    private async Task CheckForUpdateAsync()
    {
        if (_hostLifetime.IsCancellationRequested) return;
        var current = LiberCode.Core.Updates.AppVersionProvider.GetCurrentVersion(typeof(MainWindowViewModel).Assembly);
        if (IsStaticPreview)
        {
            UpdateStatusText = string.Format(UiText.T("静态预览 · v{0}"), current.ToString(3));
            return;
        }
        UpdateStatusText = UiText.T("正在检查更新…");
        try
        {
            var found = await _updateService.CheckForUpdateAsync(current, _hostLifetime.Token);
            if (_hostLifetime.IsCancellationRequested) return;
            if (found is not null)
            {
                _pendingUpdate = found;
                AvailableUpdateVersion = found.Version.ToString(3);
                UpdateReleaseNotes = found.ReleaseNotes;
                HasUpdateAvailable = true;
                UpdateStatusText = string.Format(UiText.T("发现新版本 {0}"), found.TagName);
            }
            else
            {
                HasUpdateAvailable = false;
                UpdateStatusText = string.Format(UiText.T("当前已是最新版本 · v{0}"), current.ToString(3));
            }
        }
        catch (Exception) when (_hostLifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            UpdateStatusText = string.Format(UiText.T("检查更新失败：{0}"), ex.Message);
        }
    }

    [RelayCommand]
    private async Task DownloadUpdateAsync()
    {
        if (_hostLifetime.IsCancellationRequested || _pendingUpdate?.MatchedAsset is not { } asset || IsDownloadingUpdate)
            return;

        IsDownloadingUpdate = true;
        UpdateDownloadProgress = 0;
        UpdateStatusText = $"正在下载 {asset.Name}…";
        try
        {
            var progress = new Progress<double>(pct =>
            {
                if (_hostLifetime.IsCancellationRequested) return;
                UpdateDownloadProgress = pct;
                UpdateStatusText = $"正在下载 {asset.Name} ({(int)Math.Round(pct)}%)";
            });
            var dir = Path.Combine(Path.GetTempPath(), "libercode-updates");
            var saved = await _updateService.DownloadAssetAsync(asset, dir, progress, _hostLifetime.Token);
            if (_hostLifetime.IsCancellationRequested) return;
            UpdateStatusText = $"下载完成：{Path.GetFileName(saved)}";
        }
        catch (Exception) when (_hostLifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            UpdateStatusText = $"下载失败：{ex.Message}";
        }
        finally
        {
            if (!_hostLifetime.IsCancellationRequested)
                IsDownloadingUpdate = false;
        }
    }

    public IReadOnlyList<ProviderInstanceInfo> Providers { get; private set; }
    private readonly TimelineTurns _activeTurns = new();
    public ObservableCollection<ChatTurnViewModel> ActiveTurns => _activeTurns;

    private sealed class TimelineTurns : ObservableCollection<ChatTurnViewModel>
    {
        public void ReplaceWith(IEnumerable<ChatTurnViewModel> turns)
        {
            CheckReentrancy();
            Items.Clear();
            foreach (var turn in turns) Items.Add(turn);
            // Rebinding a conversation needs one layout invalidation, even for hundreds of turns.
            OnPropertyChanged(new(nameof(Count)));
            OnPropertyChanged(new("Item[]"));
            OnCollectionChanged(new(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
        }
    }
    public SettingsViewModel Settings { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConversationTitle), nameof(IsActiveThreadRunning), nameof(CanSteer), nameof(IsPlanMode),
        nameof(IsProjectDraftOpen), nameof(IsActiveThreadSettling), nameof(ActiveTurnStopLabel))]
    private ThreadRecord? _activeThread;

    [ObservableProperty]
    private bool _isSidebarOpen = true;

    [ObservableProperty]
    private bool _isThreadDetailsOpen;

    [ObservableProperty]
    private bool _isSettingsOpen;

    [ObservableProperty]
    private bool _isPreviousAgentsOpen;

    public string ConversationTitle => UiText.T(ActiveThread?.Title ?? "新会话");

    public bool CanSteer => !IsActiveThreadSettling && ActiveThread?.Status == ThreadStatus.Running;
    public bool IsActiveThreadRunning => ActiveThread is not null && IsRunning(ActiveThread);
    public static bool IsRunning(ThreadRecord thread) => thread.Status is
        ThreadStatus.Preparing or ThreadStatus.Queued or ThreadStatus.Starting or ThreadStatus.Running or ThreadStatus.Waiting;

    public MainWindowViewModel(IOrchestrationEngine engine, bool staticPreview = false) : this(engine, staticPreview, null) { }

    internal MainWindowViewModel(IOrchestrationEngine engine, bool staticPreview, PreviewConversationSnapshot? snapshot)
    {
        _engine = engine;
        IsStaticPreview = staticPreview;
        _favorites = PersistentEngine?.ReadModelFavorites()?.ToHashSet()
            ?? [new("codex", "gpt-6.2-sol"), new("claude", "claude-sonnet-4-6")];
        IsImportedPreview = staticPreview && snapshot is not null;
        if (IsImportedPreview) _previewThreadId = snapshot!.MainThreadId;
        _threadMailbox = new ThreadMailbox(engine);
        _delegations = new DelegationCoordinator(engine, ExecuteDelegatedAsync, IsImportedPreview ? snapshot?.Agents : null);
        _delegations.TaskChanged += AgentTaskChanged;
        var catalog = BuiltInProviderCatalog.GetDefaultInstances();
        var providerData = staticPreview
            ? Path.Combine(Path.GetTempPath(), $"libercode-providers-{Environment.ProcessId}")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".libercode");
        _providerSetup = new ProviderSetup(providerData);
        _providerSecrets = new ProviderSecrets(Path.Combine(providerData, "provider-credentials"));
        Providers = LoadConfiguredProviders(PersistentEngine, catalog);
        Settings = new SettingsViewModel(Providers, catalog, _providerSetup, _providerSecrets, Projects);
        var projectOrderStore = PersistentEngine;
        Settings.InitializeProjectPickerOrder(projectOrderStore?.ReadSetting(ProjectPickerOrder.SettingKey),
            projectOrderStore is null ? null : order => projectOrderStore.WriteSetting(ProjectPickerOrder.SettingKey, order));
        InitializeNewThreadProjectPickerOrder();
        Settings.ProviderModelOrderReader = ReadProviderModelOrder;
        Settings.ProviderModelOrderWriter = WriteProviderModelOrder;
        Settings.ProviderModelOrderIsFavorite = IsFavorite;
        Settings.InitializeGlobalProjectActions(ProjectConfiguration.Read(PersistentEngine?.ReadSetting(ProjectConfiguration.GlobalActionsKey)));
        Settings.GlobalProjectActionsChanged += configuration =>
            PersistentEngine?.WriteSetting(ProjectConfiguration.GlobalActionsKey, configuration.Serialize());
        Settings.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsViewModel.ProjectActions)) OnPropertyChanged(nameof(CurrentProjectActions));
        };
        Settings.ThreadWorkspaceDefaultsChanged += RefreshWorkspaceDefaultChoices;
        Settings.VerifyRemoteCheckout = VerifyRemoteCheckoutAsync;
        Settings.ProjectIconChanged += SaveProjectIcon;
        Settings.ProjectConfigurationChanged += SaveProjectConfiguration;
        Settings.ProjectRemovalRequested += RemoveWorkspaceProjects;
        if (PersistentEngine is not null)
        {
            Settings.ProjectImportScan = ScanProjectSessionsAsync;
            Settings.ProjectImportApply = ImportProjectSessionsAsync;
        }
        Settings.ManagedWorktreeReader = VisibleProjectWorktreesAsync;
        Settings.WorktreeCleanupRequested = CleanProjectWorktreeAsync;
        Settings.ProjectActionRequested += RunSelectedProjectAction;
        Settings.InitializeProviderDevices(LoadProviderDevices(PersistentEngine));
        Settings.ProviderDevicesChanged += devices =>
        {
            if (PersistentEngine is { } sqliteStore)
                sqliteStore.WriteSetting("providers.devices", JsonSerializer.Serialize(devices.ToList(), LiberCodeJsonContext.Default.ListProviderDevice));
        };
        Settings.ProviderConfigurationChanged += updated =>
        {
            if (PersistentEngine is { } sqliteStore)
                SaveConfiguredProviders(sqliteStore, updated);
        };
        Settings.ProvidersChanged += updated =>
        {
            Providers = updated;
            OnPropertyChanged(nameof(Providers));
            OnPropertyChanged(nameof(SessionProviders));
            OnPropertyChanged(nameof(NewThreadProviders));
            if (IsNewThreadOpen) SelectNewThreadProvider();
            Settings.RefreshProjectModels();
            ApplyConfiguredProviders();
            ResumeQueuedThreadMessages();
        };
        if (PersistentEngine is { } sqlite)
        {
            Settings.BindLocalUsageReader(sqlite.ReadLocalUsage);
            Settings.BindProviderUpdateChecks(sqlite.ReadSetting, sqlite.WriteSetting);
            Settings.BindThreadWorkspaceDefaults(sqlite.ReadSetting,
                (key, mode) => sqlite.WriteSetting(key, mode ?? ""));
            Settings.BindPickerShortcuts(sqlite.ReadSetting, sqlite.WriteSetting);
            Settings.PickerShortcutsChanged += RefreshPicker;
            Settings.BindComposerPreferences(ComposerPreferences.Read(sqlite.ReadSetting),
                preferences => sqlite.WriteSettings(preferences.StorageEntries()));
            var preferences = Settings.CurrentPages
                .Where(page => page.Name is "General" or "Appearance")
                .SelectMany(page => page.Cards.SelectMany(card => card.Rows))
                .Where(row => row.Name is "语言" or "主题")
                .ToArray();
            foreach (var row in preferences)
            {
                var key = row.Name == "语言" ? "language" : "theme";
                if (sqlite.ReadSetting(key) is { } value)
                    row.Value = value;
                row.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(SettingRowViewModel.Value))
                        sqlite.WriteSetting(key, row.Value);
                };
            }
        }
        Attachments.CollectionChanged += (_, _) => AdoptComposerDraftMetadataChange();
        InitializePicker();
        LoadWorkspace();
        RestoreThreadMailbox();
        if (PersistentEngine is not null)
        {
            _ = AppDiagnostics.ObserveStartupAsync("startup.adopt-worktrees", AdoptExistingProjectWorktreesAsync);
            _ = AppDiagnostics.ObserveStartupAsync("startup.worktree-maintenance", RunWorktreeMaintenanceAsync);
        }
    }

    partial void OnActiveThreadChanged(ThreadRecord? oldValue, ThreadRecord? newValue)
    {
        if (oldValue?.ThreadId != newValue?.ThreadId)
        {
            CloseThreadFind();
            DismissComposerSuggestions();
            _suggestionText = null;
            _activeComposerCapabilities = ProviderComposerCapabilities.Empty;
            RestoreComposerDraft(oldValue?.ThreadId ?? ProjectDraftId, newValue?.ThreadId ?? ProjectDraftId);

            foreach (var turn in ActiveTurns)
                turn.SecretText = "";
            ResetTimelineHistory(newValue);

            SyncThreadSelection(newValue);
            if (newValue is null && IsModelPickerOpen) RefreshPicker();
            UpdateThreadRows();
            NotifyQueue();
            ResetAgentPages();
            RefreshAgentRuns();
        }
        if (oldValue?.ThreadId == newValue?.ThreadId && oldValue?.Turns != newValue?.Turns && IsThreadFindOpen)
            QueueThreadFind(preserveSelection: true);
        RefreshInspector(oldValue?.ThreadId != newValue?.ThreadId);
        RefreshPendingAction();
    }

    private void RestoreComposerDraft(string? previous, string? next)
    {
        LeaveComposerHistory();
        FlushComposerTextDraft();
        AttachmentFeedback = "";
        if (previous is not null)
        {
            _drafts[previous] = ComposerText;
            _draftAttachments[previous] = Attachments.ToArray();
            if (ReplyDraft is { } reply) _replyDrafts[previous] = reply;
            else _replyDrafts.Remove(previous);
        }
        RestoreComposerDraftFields(next);
    }

    private void AddTurnModel(ChatTurnRecord record) => ActiveTurns.Add(GetTurnModel(record));

    private ChatTurnViewModel GetTurnModel(ChatTurnRecord record)
    {
        if (!_turnModels.TryGetValue(record.TurnId, out var model) || !model.IsLive && model.Record != record)
            _turnModels[record.TurnId] = model = new ChatTurnViewModel(record)
            {
                IsWorkExpanded = Settings.ExpandToolDetails,
                HistoricalAgents = IsImportedPreview && ActiveThread is { } thread
                    ? _delegations.ListByParent(thread.ThreadId)
                        .Where(task => task.ParentRunId == record.TurnId).Select(task => new AgentRunRow(task, null)).ToArray()
                    : []
            };
        return model;
    }

    private static IReadOnlyList<ProviderInstanceInfo> LoadConfiguredProviders(
        SqliteOrchestrationEngine? sqlite, IReadOnlyList<ProviderInstanceInfo> catalog)
    {
        var raw = sqlite?.ReadSetting("providers.configured");
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        if (raw.TrimStart().StartsWith('['))
        {
            try
            {
                return JsonSerializer.Deserialize(raw, LiberCodeJsonContext.Default.ListProviderInstanceInfo)?
                    .Where(item => !string.IsNullOrWhiteSpace(item.InstanceId) &&
                        item.InstanceId.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_') && Enum.IsDefined(item.Driver))
                    .Select(WithoutProviderStatus).DistinctBy(item => item.InstanceId).ToArray() ?? [];
            }
            catch (JsonException) { return []; }
        }

        // Earlier builds stored one tab-separated row per driver. Recover their path override.
        var byId = catalog.ToDictionary(item => item.InstanceId, StringComparer.OrdinalIgnoreCase);
        var list = new List<ProviderInstanceInfo>();
        foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('\t');
            if (!byId.TryGetValue(parts[0], out var template)) continue;
            var name = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1] : template.DisplayName;
            var binary = parts.Length > 2 && (parts[2].Contains('/') || parts[2].Contains('\\')) ? parts[2] : "";
            list.Add(template with { DisplayName = name, Configuration = new(BinaryPath: binary) });
        }
        return list;
    }

    private static IReadOnlyList<ProviderDevice> LoadProviderDevices(SqliteOrchestrationEngine? sqlite)
    {
        var raw = sqlite?.ReadSetting("providers.devices");
        if (string.IsNullOrEmpty(raw)) return [];
        try { return JsonSerializer.Deserialize(raw, LiberCodeJsonContext.Default.ListProviderDevice) ?? []; }
        catch (JsonException) { return []; }
    }

    private static ProviderInstanceInfo WithoutProviderStatus(ProviderInstanceInfo item) =>
        item with { IsAvailable = false, IsAuthenticated = false, Models = [], ModelUpdateRequirements = null, ModelUpdateChannel = null, NewModelIds = null };

    private static void SaveConfiguredProviders(SqliteOrchestrationEngine sqlite, IReadOnlyList<ProviderInstanceInfo> providers) =>
        sqlite.WriteSetting("providers.configured", JsonSerializer.Serialize(
            providers.Select(WithoutProviderStatus).ToList(), LiberCodeJsonContext.Default.ListProviderInstanceInfo));

    private void SyncThreadSelection(ThreadRecord? thread)
    {
        _draftRuntimeModeChosen = false;
        _draftInteractionMode = InteractionMode.Default;
        if (thread is null)
        {
            ActiveRuntimeMode = DefaultRuntimeMode;
            if (_unavailablePickerModel is not null)
            {
                _unavailablePickerModel = null;
                if (SessionProviders.FirstOrDefault(HasUsablePickerModels) is { } available)
                    SetModel(available, available.Models[0], available.Models[0].DefaultEffort);
                else RefreshPicker();
            }
            return;
        }

        _syncingThread = true;
        try
        {
            var selection = ResolveComposerPickerSelection(thread);
            var provider = ProvidersForProject(CurrentProject).FirstOrDefault(item => item.InstanceId == selection.InstanceId &&
                IsPickerProviderAllowed(item));
            var model = FindPickerModel(provider, selection.ModelId);
            if (provider is not null && HasUsablePickerModels(provider) && model is not null)
                SetModel(provider, model, selection.Effort, selection.ServiceTier, selection.Thinking, selection.Ultracode, restoreTier: true, contextWindow: selection.ContextWindow);
            else if (selection.InstanceId.Length > 0 && selection.ModelId.Length > 0)
                PreserveUnavailablePickerSelection(selection, provider, model);
            else if (SessionProviders.FirstOrDefault(HasUsablePickerModels) is { } first)
                SetModel(first, first.Models[0], first.Models[0].DefaultEffort);
            else
            {
                _unavailablePickerModel = null;
                SelectedProvider = null;
                SelectedModel = null;
                SelectedEffort = "";
                RefreshPicker();
            }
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
            thread = thread with { Title = previous.Title, IsPinned = previous.IsPinned, IsSettled = previous.IsSettled };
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

    [ObservableProperty]
    private bool _showInlineThreadDetails;

    [RelayCommand]
    private void ToggleSettings() => IsSettingsOpen = !IsSettingsOpen;

    [RelayCommand]
    private void OpenAbout()
    {
        Settings.OpenPage("About");
        IsSettingsOpen = true;
    }
}
