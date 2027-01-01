using LiberCode.Core.Projects;
using LiberCode.Core.Lifecycle;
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
    internal bool IsAssistantProgressHostOpen => !IsOrchestrationClosing;

    private readonly IOrchestrationEngine _engine;
    private SqliteOrchestrationEngine? PersistentEngine => IsStaticPreview ? null : _engine as SqliteOrchestrationEngine;
    internal bool AutoRenderLargeMarkdown => Settings.AutoRenderLargeMarkdown;
    private bool _syncingThread;
    private readonly ProviderSetup _providerSetup;
    private readonly ProviderSecrets _providerSecrets;
    public bool IsStaticPreview { get; }
    public bool IsImportedPreview { get; }
    private readonly Dictionary<string, ChatTurnViewModel> _turnModels = [];

    public string ShortcutModifier => OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";
    internal bool CanRouteNewConversationShortcut => !IsOrchestrationClosing && !_hostLifetime.IsCancellationRequested &&
        !_creatingThread && !IsRecordingVoice && !ComposerImportInProgress() && !IsSavingCurrentComposerQueue;
    public string SearchShortcut => Settings.PaletteUsesSearchShortcut ? "" : ShortcutModifier + "K";
    public string CommandPaletteShortcutHint => UiText.T("命令面板") +
        (Settings.PaletteShortcutText == "off" ? "" : " · " +
            (Settings.HasCustomPaletteShortcut ? Settings.PaletteShortcutText.Replace("mod+", ShortcutModifier, StringComparison.Ordinal) :
                OperatingSystem.IsMacOS() ? "⌘⇧P" : "Ctrl+Shift+P"));
    internal event Action? CommandPaletteRequested;

    [RelayCommand]
    private void OpenCommandPalette() => CommandPaletteRequested?.Invoke();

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
        nameof(IsProjectDraftOpen), nameof(IsActiveThreadSettling), nameof(ActiveTurnStopLabel),
        nameof(PermissionPreviewLabel), nameof(PermissionDescription), nameof(ImportedHistoryOmissionLabel))]
    private ThreadRecord? _activeThread;

    public string? ImportedHistoryOmissionLabel =>
        ActiveThread is { ImportedConversation: not null, ImportedOmittedMessageCount: > 0 } thread
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture,
                UiText.T("初次导入时省略了 {0} 条消息"), thread.ImportedOmittedMessageCount)
            : null;

    [ObservableProperty]
    private bool _isSidebarOpen = true;

    [ObservableProperty]
    private bool _isThreadDetailsOpen;

    [ObservableProperty]
    private bool _isSettingsOpen;

    [ObservableProperty]
    private bool _isPreviousAgentsOpen;

    public string ConversationTitle => UiText.T(ActiveThread?.Title ?? (IsProjectDraftOpen ? "新建会话" : "新会话"));

    public bool CanSteer => ActiveThread is { Status: ThreadStatus.Running } thread && !IsActiveThreadSettling &&
        (IsStaticPreview || IsConfirmedNativeSteerAvailable(thread.ThreadId));
    public bool IsActiveThreadRunning => ActiveThread is not null && IsRunning(ActiveThread);
    public static bool IsRunning(ThreadRecord thread) => thread.Status is
        ThreadStatus.Preparing or ThreadStatus.Queued or ThreadStatus.Starting or ThreadStatus.Running or ThreadStatus.Waiting;

    public MainWindowViewModel(IOrchestrationEngine engine, bool staticPreview = false) : this(engine, staticPreview, null) { }

    internal MainWindowViewModel(IOrchestrationEngine engine, bool staticPreview, PreviewConversationSnapshot? snapshot,
        LiberCode.Core.Updates.UpdateService? updateService = null, string? updateCacheDirectory = null,
        bool? updateMotionEnabled = null)
        : this(engine, staticPreview, snapshot, updateService, updateCacheDirectory, updateMotionEnabled, scheduledWorker: false) { }

    internal MainWindowViewModel(IOrchestrationEngine engine, bool staticPreview, PreviewConversationSnapshot? snapshot,
        LiberCode.Core.Updates.UpdateService? updateService, string? updateCacheDirectory,
        bool? updateMotionEnabled, bool scheduledWorker)
    {
        _engine = engine;
        IsScheduledWorker = scheduledWorker;
        _updateService = updateService ?? new();
        _getOrDownloadUpdateAsset = _updateService.GetOrDownloadOfficialAssetAsync;
        _updateMotionEnabled = updateMotionEnabled;
        _updateCacheDirectory = updateCacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".libercode", "updates");
        IsStaticPreview = staticPreview;
        _isSidebarOpen = ReadSidebarVisibilityPreference();
        _favorites = PersistentEngine?.ReadModelFavorites()?.ToHashSet()
            ?? InitialFavorites.ToHashSet();
        IsImportedPreview = staticPreview && snapshot is not null;
        if (IsImportedPreview) _previewThreadId = snapshot!.MainThreadId;
        // Constructing either durable helper recovers unrelated execution
        // records. The worker owns one scheduled attempt, not desktop recovery.
        var communication = scheduledWorker ? new InMemoryOrchestrationEngine() : engine;
        _threadMailbox = new ThreadMailbox(communication);
        _delegations = new DelegationCoordinator(communication, ExecuteDelegatedAsync,
            IsImportedPreview ? snapshot?.Agents : null, IsImportedPreview ? null : _managedWorktrees);
        if (!scheduledWorker) _delegations.TaskChanged += AgentTaskChanged;
        var catalog = BuiltInProviderCatalog.GetDefaultInstances();
        var providerData = staticPreview
            ? Path.Combine(Path.GetTempPath(), $"libercode-providers-{Environment.ProcessId}")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".libercode");
        _projectImportDataRoot = providerData;
        _providerSetup = new ProviderSetup(providerData)
        {
            EnableCodexSkillsAppServerReuse = !staticPreview,
            OnProviderProbeDiagnostic = code => AppDiagnostics.Event(code)
        };
        _providerSecrets = new ProviderSecrets(Path.Combine(providerData, "provider-credentials"));
        Providers = LoadConfiguredProviders(PersistentEngine, catalog);
        Settings = new SettingsViewModel(Providers, catalog, _providerSetup, _providerSecrets, Projects);
        InitializeScheduledTasks();
        InitializeLocalDevicePairing();
        if (scheduledWorker)
        {
            Settings.InitializeProviderDevices(PersistentEngine?.ReadProviderDeviceCatalog() ?? []);
            LoadScheduledWorkerInventory();
            return;
        }
        var projectOrderStore = PersistentEngine;
        if (!IsImportedPreview)
            Settings.InitializeTerminalDrawerClose(projectOrderStore?.ReadSetting(SettingsViewModel.ConfirmTerminalDrawerCloseKey),
                projectOrderStore is null ? null : value => projectOrderStore.WriteSetting(SettingsViewModel.ConfirmTerminalDrawerCloseKey, value));
        Settings.InitializeAssistantProgressAnnouncements(projectOrderStore?.ReadSetting(SettingsViewModel.AssistantProgressAnnouncementsKey),
            projectOrderStore is null ? null : value => projectOrderStore.WriteSetting(SettingsViewModel.AssistantProgressAnnouncementsKey, value));
        Settings.InitializeSidebarNavigation(projectOrderStore?.ReadSetting(SettingsViewModel.SidebarNavigationKey),
            projectOrderStore is null ? null : value => projectOrderStore.WriteSetting(SettingsViewModel.SidebarNavigationKey, value));
        Settings.InitializeAutoRenderLargeMarkdown(IsImportedPreview ? null : projectOrderStore);
        Settings.InitializeAutoSettlePolicy(IsStaticPreview || IsImportedPreview ? null : projectOrderStore);
        Settings.InitializeHideAllSettledTools(IsStaticPreview || IsImportedPreview || IsScheduledWorker ? null : projectOrderStore);
        Settings.InitializeImportedEditorThemes(IsImportedPreview ? null : projectOrderStore);
        Settings.InitializeProjectPickerOrder(projectOrderStore?.ReadSetting(ProjectPickerOrder.SettingKey),
            projectOrderStore is null ? null : order => projectOrderStore.WriteSetting(ProjectPickerOrder.SettingKey, order));
        InitializeNewThreadProjectPickerOrder();
        Settings.CustomNameReader = ReadCustomModelName;
        Settings.CustomNameWriter = WriteCustomModelName;
        Settings.ProviderModelOrderReader = ReadProviderModelOrder;
        Settings.ProviderModelOrderWriter = WriteProviderModelOrder;
        Settings.ProviderModelOrderIsFavorite = IsFavorite;
        Settings.HiddenProviderModelsReader = ReadHiddenProviderModels;
        Settings.HiddenProviderModelsWriter = WriteHiddenProviderModels;
        Settings.RemoteHiddenProviderModelsWriter = WriteRemoteHiddenProviderModels;
        Settings.InitializeGlobalProjectActions(ProjectConfiguration.Read(PersistentEngine?.ReadSetting(ProjectConfiguration.GlobalActionsKey)));
        Settings.GlobalProjectActionsChanged += configuration =>
            PersistentEngine?.WriteSetting(ProjectConfiguration.GlobalActionsKey, configuration.Serialize());
        Settings.NewGlobalProjectActionSaved += (expected, configuration) =>
        {
            if (PersistentEngine?.TryWriteNewGlobalProjectAction(expected, configuration) == false)
                throw new IOException(UiText.T("项目操作已在另一窗口变更或无法读取，请重新打开设置后重试。"));
        };
        Settings.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsViewModel.ProjectActions)) OnPropertyChanged(nameof(CurrentProjectActions));
            if (args.PropertyName == nameof(SettingsViewModel.AutoRenderLargeMarkdown))
                OnPropertyChanged(nameof(AutoRenderLargeMarkdown));
            if (args.PropertyName == nameof(SettingsViewModel.HideAllSettledTools))
                ApplyOwnedSettledToolVisibilityPreference();
            if (args.PropertyName == nameof(SettingsViewModel.HideSuccessfulTools))
            {
                var hide = Settings.HideSuccessfulTools;
                foreach (var model in _turnModels.Values) model.HideSuccessfulTools = hide;
            }
        };
        Settings.ThreadWorkspaceDefaultsChanged += RefreshWorkspaceDefaultChoices;
        Settings.VerifyRemoteCheckout = VerifyRemoteCheckoutAsync;
        Settings.ProjectIconChanged += SaveProjectIcon;
        Settings.ProjectConfigurationChanged += SaveProjectConfiguration;
        Settings.NewProjectActionSaved += (project, configuration, inheritedActionsBaseline) =>
            SaveProjectConfigurationCore(project, configuration, addingAction: true, inheritedActionsBaseline);
        Settings.ProjectRemovalRequested += RemoveWorkspaceProjects;
        Settings.ReadLocalCheckoutRemovalCount = project =>
            !IsOrchestrationClosing && !project.IsRemote && Projects.Any(item => ReferenceEquals(item, project))
                ? PersistentEngine?.ReadLocalCheckoutListedThreadCount(project.Id, project.Location) : null;
        if (PersistentEngine is not null)
        {
            Settings.ProjectImportScan = ScanProjectSessionsAsync;
            Settings.ProjectImportApply = ImportProjectSessionsAsync;
        }
        Settings.ManagedWorktreeReader = VisibleProjectWorktreesAsync;
        Settings.WorktreeCleanupRequested = CleanProjectWorktreeAsync;
        Settings.ProjectActionRequested += RunSelectedProjectAction;
        Settings.InitializeProviderDevices(PersistentEngine?.ReadProviderDeviceCatalog(quarantineMalformed: true) ?? []);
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
        Settings.ProviderInstanceRetired += RetireOwnedProviderInstanceRuns;
        Settings.ProvidersChanged += OnComposerProvidersChanged;
        if (PersistentEngine is { } sqlite)
        {
            Settings.BindLocalUsageReader(sqlite.ReadLocalUsage);
            Settings.BindLocalModelRateStore(sqlite);
            Settings.BindLocalHourlyUsageReader(() => sqlite.ReadLocalUsageLast24Hours(DateTimeOffset.UtcNow));
            Settings.BindDefaultPermission(sqlite.ReadSetting, sqlite.WriteSetting);
            Settings.BindInterfaceFont(sqlite.ReadSetting, sqlite.WriteSetting);
            Settings.BindTypography(sqlite.ReadSetting, sqlite.WriteSetting);
            Settings.BindUsageLimitRecoveryPreferences(sqlite.ReadSetting, sqlite.WriteSetting);
            Settings.UsageLimitRecoveryPreferencesChanged += () =>
            {
                RefreshUsageLimitBanner();
                InvalidateUsageLimitRecovery();
            };
            Settings.BindProviderUpdateChecks(sqlite.ReadSetting, sqlite.WriteSetting);
            Settings.BindThreadWorkspaceDefaults(sqlite.ReadSetting,
                (key, mode) => sqlite.WriteSetting(key, mode ?? ""));
            Settings.BindPickerShortcuts(sqlite.ReadSetting, sqlite.WriteSetting, sqlite);
            Settings.PickerShortcutsChanged += RefreshPicker;
            Settings.BindPaletteShortcut(sqlite.ReadSetting, sqlite.WriteSetting);
            Settings.BindNewConversationShortcut(sqlite.ReadSetting, sqlite.WriteSetting);
            Settings.BindUsageOpenShortcut(sqlite.ReadSetting, sqlite.WriteSetting);
            Settings.BindThreadNavigationShortcuts(sqlite.ReadSetting, sqlite.WriteSetting);
            Settings.BindComposerActionShortcuts(sqlite.ReadSetting, sqlite.WriteSetting);
            Settings.BindComposerCaptureShortcut(sqlite.ReadSetting, sqlite.WriteSetting);
            Settings.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(SettingsViewModel.PaletteShortcutText)) return;
                OnPropertyChanged(nameof(SearchShortcut));
                OnPropertyChanged(nameof(CommandPaletteShortcutHint));
            };
            Settings.BindVoiceVocabulary(
                () => sqlite.ReadSetting(LiberCode.Core.Composer.LocalDictationVocabulary.SettingKey),
                sqlite.TryWriteVoiceVocabulary);
            Settings.BindLinuxMicrophonePreference(sqlite.ReadLinuxMicrophonePreference,
                sqlite.TryWriteLinuxMicrophonePreference);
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
        InspectorRecentPullRequests.CollectionChanged += (_, _) =>
        {
            QueueDetailsLinkedPullRequestRefresh();
            if (!HasPullRequestFilter) return;
            OnPropertyChanged(nameof(VisibleInspectorPullRequests));
            OnPropertyChanged(nameof(NoMatchingPullRequests));
        };
        PalettePullRequestLinksChanged += QueueDetailsLinkedPullRequestRefresh;
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ActiveThread) or nameof(DraftProject) or nameof(CurrentProject) or
                nameof(InspectorWorkingDirectory) or nameof(ActiveRightPanelTab) or nameof(IsRightPanelOpen))
                QueueDetailsLinkedPullRequestRefresh();
            if (args.PropertyName is nameof(ActiveThread) or nameof(DraftProject) or nameof(CurrentProject) or
                nameof(InspectorWorkingDirectory) or nameof(ActiveRightPanelTab) or nameof(IsRightPanelOpen) or nameof(IsViewingNativeAgent))
                RetireStalePrLinkedThreadSummaries();
            if (args.PropertyName == nameof(IsViewingNativeAgent))
            {
                NotifyThreadVisitAvailability();
                OnPropertyChanged(nameof(SupportsLiteralPreTranscript));
                if (IsThreadFindOpen) QueueThreadFind(preserveSelection: true);
            }
            if (args.PropertyName == nameof(HasSidebarTagScope) && SelectedPullRequest is { } selected)
                RefreshPrLinkedThreadSummaries(selected);
        };
        PropertyChanged += OnQueueGuidePropertyChanged;
        PropertyChanged += OnSidebarGroupRankAvailabilityChanged;
        PropertyChanged += OnSideQueuedFollowUpScopeChanged;
        Attachments.CollectionChanged += (_, _) =>
        {
            AdoptComposerDraftMetadataChange();
            NotifyQueueShortcut();
            NotifyQueueOnlyFollowUp();
            UpdateCitationCommentLengthFeedback();
        };
        InitializePicker();
        LoadWorkspace();
        InitializeRecordedDetailsPreferences();
        ObserveClaudeResumeContext();
        RestoreThreadMailbox();
        Threads.CollectionChanged += OnUsageLimitThreadProjectionChanged;
        InvalidateUsageLimitRecovery();
        if (PersistentEngine is not null)
        {
            _ = AppDiagnostics.ObserveStartupAsync("startup.adopt-worktrees", AdoptExistingProjectWorktreesAsync);
            _ = AppDiagnostics.ObserveStartupAsync("startup.worktree-maintenance", RunWorktreeMaintenanceAsync);
        }
    }

    private void LoadScheduledWorkerInventory()
    {
        // Read only saved projects and thread workspace identity. The normal
        // desktop path selects a conversation, restores its draft, probes every
        // checkout, and may create an unrelated default project/thread.
        if (PersistentEngine is not { } sqlite) return;
        var threads = sqlite.ListThreads();
        foreach (var (id, state) in sqlite.ReadThreadUiStates())
        {
            _threadUiStates[id] = state;
            if (state.IsArchived) _archivedThreads.Add(id);
            if (!state.AutoSettleEnabled) _autoSettleDisabled.Add(id);
        }
        foreach (var thread in threads)
            Threads.Add(thread);
        var projects = threads.DistinctBy(thread => thread.ProjectId)
            .ToDictionary(thread => thread.ProjectId, StringComparer.Ordinal);
        foreach (var (id, location) in sqlite.ReadProjectLocations())
        {
            var configured = ProjectConfiguration.Read(sqlite.ReadSetting(ProjectConfiguration.SettingKey(id)));
            var existing = projects.GetValueOrDefault(id);
            Projects.Add(new ProjectOption(id, existing?.ProjectName ?? ProjectNameFromLocation(location),
                existing?.DeviceLabel ?? "local", location, configuration: configured));
        }
    }

    internal void CloseScheduledWorkerOrchestration()
    {
        if (!IsScheduledWorker || Interlocked.Exchange(ref _closingOrchestration, 1) != 0) return;
        Settings.StopProviderBackgroundRefresh();
        BackgroundCancellation.Request(_hostLifetime);
        _providerSetup.CloseCodexSkillsAppServer();
        _providerRouter.Dispose();
        WaitForStartedTurnWrites();
        _delegations.Dispose();
    }

    internal event Action<string>? SidebarConversationOpening;
    private string? _deferredTimelineThreadId;

    internal void DeferTimelineHistoryForOpening(string threadId) => _deferredTimelineThreadId = threadId;

    internal void CommitDeferredTimelineHistory()
    {
        if (_deferredTimelineThreadId is null) return;
        _deferredTimelineThreadId = null;
        ResetTimelineHistory(ActiveThread);
    }

    partial void OnActiveThreadChanging(ThreadRecord? oldValue, ThreadRecord? newValue)
    {
        _deferredTimelineThreadId = null;
        if (oldValue is not null && oldValue.ThreadId != newValue?.ThreadId)
            DrawerVisitLeaving?.Invoke();
        if (_selectingSidebarRow && !IsSearchingThreads && newValue is { Turns.Count: > 0 } &&
            oldValue?.ThreadId != newValue.ThreadId)
            SidebarConversationOpening?.Invoke(newValue.ThreadId);
    }

    private void OnComposerProvidersChanged(IReadOnlyList<ProviderInstanceInfo> updated)
    {
        RetireChangedProviderStatusDismissals(updated);
        Providers = updated;
        foreach (var model in _turnModels.Values) model.ConversationProviders = updated;
        OnPropertyChanged(nameof(Providers));
        OnPropertyChanged(nameof(SessionProviders));
        OnPropertyChanged(nameof(NewThreadProviders));
        if (IsNewThreadOpen) SelectNewThreadProvider();
        Settings.RefreshProjectModels();
        ApplyConfiguredProviders();
        RefreshPendingHandoffPresentation();
        RefreshComposerProviderStatus();
        ResumeQueuedThreadMessages();
    }

    partial void OnActiveThreadChanged(ThreadRecord? oldValue, ThreadRecord? newValue)
    {
        if (oldValue?.ThreadId != newValue?.ThreadId)
            RetireOwnedSettledToolVisibilityForVisit();
        ObserveThreadVisit(oldValue, newValue);
        RefreshConversationStart();
        OnPropertyChanged(nameof(SupportsLiteralPreTranscript));
        OnPropertyChanged(nameof(LocalIssueAssociationLabel));
        OnPropertyChanged(nameof(HasNativeThreadStash));
        OnPropertyChanged(nameof(HasCanceledQuestionDraftRecovery));
        if (oldValue?.ThreadId != newValue?.ThreadId)
        {
            InvalidatePullRequestNumberLookup();
            ++_sidebarArchiveSelectionVersion;
            ResetInspectorSqlite();
            ResetInspectorArchiveRasterScope();
            ResetInspectorSvg();
            ResetInspectorHtml();
            NotifyDetailsEditorScopeChanged();
            CloseWorkspaceTextCreation();
            OnPropertyChanged(nameof(CanCreateWorkspaceText));
            Settings.DevicePairing.ScopeChanged();
            CloseThreadFind();
            DismissComposerUsage();
            DismissComposerSuggestions();
            _suggestionText = null;
            _activeComposerCapabilities = ProviderComposerCapabilities.Empty;
            SuspendQueuedPromptEdit(oldValue?.ThreadId);
            RestoreComposerDraft(oldValue?.ThreadId ?? ProjectDraftId, newValue?.ThreadId ?? ProjectDraftId);

            foreach (var turn in ActiveTurns)
                turn.SecretText = "";
            if (_deferredTimelineThreadId is null || _deferredTimelineThreadId != newValue?.ThreadId)
            {
                _deferredTimelineThreadId = null;
                ResetTimelineHistory(newValue);
            }
            RefreshTimelineWorkspaceForThread();

            SyncThreadSelection(newValue);
            if (newValue is null && IsModelPickerOpen) RefreshPicker();
            RefreshSidebarAfterSelection();
            NotifyQueue();
            TryResumeQueuedPromptEdit();
            ResetAgentPages();
            RefreshAgentRuns();
        }
        if (oldValue?.ThreadId == newValue?.ThreadId && oldValue?.Turns != newValue?.Turns && newValue is not null)
        {
            _deferredTimelineThreadId = null;
            RefreshTimelineHistoryAfterRevision(newValue);
        }
        if (oldValue?.ThreadId == newValue?.ThreadId && IsThreadFindOpen &&
            (oldValue?.Turns != newValue?.Turns || oldValue?.LocalSideChatParentId != newValue?.LocalSideChatParentId ||
                (oldValue?.ImportedConversation is null) != (newValue?.ImportedConversation is null)))
            QueueThreadFind(preserveSelection: true);
        RefreshDetailsGitFeedbackScope();
        RetireDetailsSavedBranchPendingIfStale();
        if (oldValue?.ThreadId != newValue?.ThreadId || oldValue?.IsBorrowedWorktree != newValue?.IsBorrowedWorktree ||
            oldValue?.LocalSideChatParentId != newValue?.LocalSideChatParentId ||
            (oldValue?.ImportedConversation is null) != (newValue?.ImportedConversation is null))
            NotifyDetailsLocalBranchMismatch();
        RefreshInspector(oldValue?.ThreadId != newValue?.ThreadId);
        if (oldValue?.ThreadId != newValue?.ThreadId)
        {
            // Wait until the departing side draft and approvals no longer gate this owner's offers.
            _deniedSideHistory.Clear();
            OnPropertyChanged(nameof(CanReopenClosedInspectorTab));
        }
        RefreshPendingAction();
        RefreshSideConversationPresentation();
        NotifyFreshComposerContext();
        RefreshQueuedPromptEditor();
        NotifyComposerStopPresentation();
        RefreshUsageLimitBanner();
        RefreshComposerProviderStatus();
        NotifyRecordedDetails();
        NotifyThreadVisitAvailability();
    }

    private void RestoreComposerDraft(string? previous, string? next)
    {
        if (previous != next)
        {
            CancelComposerMedia();
            CancelComposerDraftOperations(previous);
        }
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
        if (next is not null && next == ProjectDraftId) BindCenteredDraftWorkspace(restore: true);
        else _centeredDraftWorkspaceOwner = null;
    }

    private void AddTurnModel(ChatTurnRecord record) => AppendActiveTimelineModel(GetTurnModel(record));

    private ChatTurnViewModel GetTurnModel(ChatTurnRecord record)
    {
        if (_turnModels.TryGetValue(record.TurnId, out var model))
        {
            if (!model.IsLive && (model.Record != record || model.SentReviews.Any(chip => chip.Owner != ActiveThread?.ThreadId)))
            {
                model.Complete(record);
                LoadSentReviews(ActiveThread?.ThreadId, record, model);
                model.HistoricalAgents = ActiveThread is { } current ? HistoricalTurnAgents(current.ThreadId, record) : [];
            }
            model.RetireHistoricalAgentFoldIfOwnerChanged(ActiveThread?.ThreadId, record);
            model.RetireOwnedSettledToolVisibilityIfChanged(ActiveThread?.ThreadId, record);
            AdoptOwnedSettledToolVisibilityIfEligible(model);
            return model;
        }

        _turnModels[record.TurnId] = model = new ChatTurnViewModel(record, IsImportedPreview
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".libercode", "attachments")
                : ComposerAttachmentRoot)
            {
                IsWorkExpanded = Settings.ExpandToolDetails,
                HideSuccessfulTools = Settings.HideSuccessfulTools,
                ConversationProviders = Providers,
                IsReadOnlyConversation = !CanWriteMainConversation,
                HistoricalAgents = ActiveThread is { } thread ? HistoricalTurnAgents(thread.ThreadId, record) : []
            };
        // Only a fresh historical projection may adopt a completed-only
        // fold receipt. The exact local durable check is read-only; static
        // fixture views can use their supplied SQLite engine without enabling
        // the desktop's PersistentEngine or any startup/dispatch route.
        if (!IsImportedPreview && ActiveThread is { } historicalOwner &&
            _engine is SqliteOrchestrationEngine historicalStore &&
            model.CanAdmitHistoricalAgentFold(historicalOwner.ThreadId))
        {
            try
            {
                if (historicalStore.IsOwnedLocalHistoricalAgentFold(historicalOwner, record,
                    model.HistoricalAgents.Select(card => card.Row.Task).ToArray()))
                    model.AdoptInitialOwnedHistoricalAgentFold(historicalOwner.ThreadId);
            }
            catch (System.Data.Common.DbException) { } // keep existing cards visible
        }
        AdoptOwnedSettledToolVisibilityIfEligible(model);
        LoadSentReviews(ActiveThread?.ThreadId, record, model);
        return model;
    }

    private IReadOnlyList<HistoricalAgentCard> HistoricalTurnAgents(string threadId, ChatTurnRecord record)
    {
        var owner = record.Execution?.ApplicationRunId ?? (IsImportedPreview ? record.TurnId : null);
        return owner is null ? [] : _delegations.ListByParent(threadId)
            .Where(task => string.Equals(task.ParentRunId, owner, StringComparison.Ordinal))
            .Select(task => new HistoricalAgentCard(new AgentRunRow(task, null))).ToArray();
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
                if (!TryApplyAutomaticPickerModel()) ClearAutomaticPickerModel();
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
            if (provider is not null && ApplyVisibleThreadModel(provider, selection)) { }
            else if (selection.InstanceId.Length > 0 && selection.ModelId.Length > 0)
                PreserveUnavailablePickerSelection(selection, provider, model);
            else if (!TryApplyAutomaticPickerModel())
                ClearAutomaticPickerModel();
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
    private void ToggleSidebar()
    {
        var open = !IsSidebarOpen;
        IsSidebarOpen = open;
        WriteSidebarVisibilityPreference(open);
    }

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
