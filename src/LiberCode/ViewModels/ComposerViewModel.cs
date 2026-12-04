using System.Collections.ObjectModel;
using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed record PickerProvider(ProviderInstanceInfo? Provider, string Label, bool IsSelected)
{
    public bool IsFavorites => Provider is null;
}
public sealed record PickerSpeed(string Label, bool IsSelected)
{
    public bool IsStandard => Label == "Standard";
    public bool IsFast => Label == "Fast";
    public bool IsUltra => Label == "Ultrafast";
    public string Description => UiText.T(Label switch
    {
        "Fast" => "响应更快，费用更高",
        "Ultrafast" => "响应最快，费用更高",
        _ => "默认响应速度"
    });
}
public sealed record PickerModel(ProviderInstanceInfo Provider, ModelDescriptor Model, string Shortcut, bool IsSelected, bool IsFavorite = false)
{
    public string FavoriteIcon => IsFavorite ? "FavoriteIcon" : "StarIcon";
}

public sealed record PickerEffort(string Label, bool IsSelected);
public sealed record QueuedPrompt(Guid Id, ModelSelection Selection, ComposerSubmission Submission)
{
    public string Text => Submission.Text;
    public bool CanEdit => Submission.ThreadDelivery is null;
    public bool RequiresManualStart { get; init; }
    public bool NeedsReview { get; init; }
    public bool NeedsContentReview { get; init; }
    public long SavedQueueOrder { get; init; }
    private string PreviewText => Text.Length > 0 ? Text : string.Join("、", Submission.Attachments.Select(attachment => attachment.Name));
    public string DisplayText => NeedsReview ? $"{UiText.T("上次发送结果未知，点此检查")} · {PreviewText}" :
        NeedsContentReview ? $"{UiText.T("发送前需检查内容")} · {PreviewText}" : PreviewText;
}

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<string, ObservableCollection<QueuedPrompt>> _queues = [];
    private readonly List<PickerModel> _parallelModels = [];
    private readonly HashSet<ModelFavorite> _favorites;
    private readonly Dictionary<string, string> _drafts = [];
    private readonly Dictionary<string, ComposerAttachment[]> _draftAttachments = [];
    private int _composerImports;
    // Null follows the active model or first configured provider. Empty selects Favorites explicitly.
    private string? _pickerProviderId;

    private readonly ObservableCollection<QueuedPrompt> _emptyQueue = [];

    public ObservableCollection<PickerProvider> PickerProviders { get; } = [];
    public ObservableCollection<PickerModel> PickerModels { get; } = [];
    public ObservableCollection<PickerEffort> PickerEfforts { get; } = [];
    public ObservableCollection<PickerSpeed> PickerSpeeds { get; } = [];
    private readonly Dictionary<(string Thread, string Provider, string Model), string> _speedBySelection = [];
    public bool HasPickerSpeeds => PickerSpeeds.Count > 0;
    public ObservableCollection<ComposerAttachment> Attachments { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAttachmentFeedback))]
    private string _attachmentFeedback = "";

    public bool HasAttachmentFeedback => AttachmentFeedback.Length > 0;

    internal void BeginComposerImport() => _composerImports++;
    internal void EndComposerImport() => _composerImports--;

    private bool ComposerImportInProgress()
    {
        if (_composerImports == 0) return false;
        AttachmentFeedback = UiText.T("正在准备附件，请稍候。");
        return true;
    }
    public ObservableCollection<QueuedPrompt> QueuedPrompts => ActiveThread is null || !_queues.TryGetValue(ActiveThread.ThreadId, out var queue)
        ? _emptyQueue : queue;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveModelTriggerLabel))]
    private ProviderInstanceInfo? _selectedProvider;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveModelTriggerLabel), nameof(HasEffortLevels))]
    private ModelDescriptor? _selectedModel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveModelTriggerLabel))]
    private string _selectedEffort = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveRuntimeModeLabel), nameof(PermissionPreviewLabel), nameof(PermissionDescription),
        nameof(IsApprovalMode), nameof(IsAutoAcceptMode), nameof(IsAutoMode), nameof(IsFullAccessMode))]
    private RuntimeMode _activeRuntimeMode = RuntimeMode.Auto;

    [ObservableProperty]
    private string _composerText = "";

    [ObservableProperty]
    private bool _isModelPickerOpen;

    [ObservableProperty]
    private bool _isPermissionsPopoverOpen;

    [ObservableProperty]
    private bool _isRecordingVoice;

    [ObservableProperty]
    private bool _isQueueExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveModelTriggerLabel), nameof(IsFastSpeed), nameof(IsUltrafastSpeed))]
    private string _responseSpeed = "Standard";

    public bool IsFastSpeed => ResponseSpeed == "Fast";
    public bool IsUltrafastSpeed => ResponseSpeed == "Ultrafast";

    private (string Thread, string Provider, string Model) SpeedKey => (ActiveThread?.ThreadId ?? "", SelectedProvider?.InstanceId ?? "", SelectedModel?.Id ?? "");

    [ObservableProperty]
    private bool _isMultiModel;

    [ObservableProperty]
    private bool _hasPickerModels;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPickerProviders))]
    private string _modelSearch = "";

    public bool ShowPickerProviders => string.IsNullOrWhiteSpace(ModelSearch);

    [ObservableProperty]
    private PickerProvider? _browsingProvider;

    [ObservableProperty]
    private string _pickerEmptyMessage = "";

    public bool CanOpenPickerProviderSetup => BrowsingProvider?.Provider is { Models.Count: 0 } && ModelSearch.Trim().Length == 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PermissionPreviewLabel), nameof(PermissionDescription))]
    private RuntimeMode? _hoveredRuntimeMode;

    public RuntimeMode DefaultRuntimeMode => Settings.DefaultPermission;
    private bool _draftRuntimeModeChosen;
    public string ActiveModelTriggerLabel => SelectedModel is not { } model ? UiText.T("选择模型")
        : Settings.ShowEffort && SelectedEffort.Length > 0 ? $"{model.Label} · {SelectedEffort}" : model.Label;
    public bool HasEffortLevels => SelectedModel?.EffortLevels.Count > 0;
    public string ActiveRuntimeModeLabel => UiText.T(ModeLabel(ActiveRuntimeMode));
    public string PermissionPreviewLabel => UiText.T(ModeLabel(HoveredRuntimeMode ?? ActiveRuntimeMode));
    public string PermissionDescription => DescribeRuntimeMode(HoveredRuntimeMode ?? ActiveRuntimeMode);
    public bool IsApprovalMode => ActiveRuntimeMode == RuntimeMode.ApprovalRequired;
    public bool IsAutoAcceptMode => ActiveRuntimeMode == RuntimeMode.AutoAcceptEdits;
    public bool IsAutoMode => ActiveRuntimeMode == RuntimeMode.Auto;
    public bool IsFullAccessMode => ActiveRuntimeMode == RuntimeMode.FullAccess;
    public bool HasQueuedPrompts => QueuedPrompts.Count != 0;

    private static string ModeLabel(RuntimeMode mode) => mode switch
    {
        RuntimeMode.ApprovalRequired => "需审批",
        RuntimeMode.AutoAcceptEdits => "自动接受编辑",
        RuntimeMode.Auto => "智能自动",
        RuntimeMode.FullAccess => "完全访问",
        _ => ""
    };

    private static string ModeDescription(RuntimeMode mode) => mode switch
    {
        RuntimeMode.ApprovalRequired => "执行受限命令或修改工作区前，先请求确认。",
        RuntimeMode.AutoAcceptEdits => "自动接受文件修改，其余受限操作前询问。",
        RuntimeMode.Auto => "由提供方自动批准常规操作，必要时请求确认。",
        RuntimeMode.FullAccess => "允许提供方在其原生策略范围内直接执行操作。",
        _ => ""
    };

    private string DescribeRuntimeMode(RuntimeMode mode)
    {
        if (IsStaticPreview) return UiText.T(ModeDescription(mode));
        var limitation = SelectedProvider?.Driver switch
        {
            ProviderDriverKind.Claude when mode is RuntimeMode.Auto or RuntimeMode.FullAccess =>
                "Claude 使用默认工具规则，仍会显示提供方要求的审批。",
            ProviderDriverKind.Cursor when SelectedProvider.Configuration is { LoginMethod: "sdk", RemoteHost.Length: 0 } =>
                "Cursor SDK 提供自动审核和沙箱设置，会话内审批不可用。",
            ProviderDriverKind.Cursor =>
                "此 CLI 只能在完全访问的普通会话中运行，会话内审批不可用。",
            ProviderDriverKind.Pi => "Pi 仅能在完全访问的普通会话中运行，只有扩展发出的确认请求可在会话内审批。",
            ProviderDriverKind.Muse => "Muse 使用原生询问规则，计划模式会禁用命令与写入。",
            ProviderDriverKind.AcpRegistry or ProviderDriverKind.OpenCode when mode is RuntimeMode.ApprovalRequired or RuntimeMode.AutoAcceptEdits =>
                "当前连接无法保证所选权限模式。此通道会显示原生审批请求。",
            ProviderDriverKind.AcpRegistry or ProviderDriverKind.OpenCode =>
                "工具权限由智能体或服务器决定。此通道会显示原生审批请求。",
            ProviderDriverKind.Antigravity or ProviderDriverKind.Kiro or ProviderDriverKind.Grok or ProviderDriverKind.Fx =>
                "工具权限由智能体的原生模式决定。此通道会显示原生审批请求。",
            _ => null
        };
        return UiText.T(limitation ?? ModeDescription(mode));
    }

    private void InitializePicker()
    {
        ActiveRuntimeMode = DefaultRuntimeMode;
        var provider = Providers.FirstOrDefault(item => item.Driver == ProviderDriverKind.Codex && item.Models.Count > 0)
            ?? Providers.FirstOrDefault(item => item.Models.Count > 0);
        if (provider?.Models.FirstOrDefault() is { } model)
            SetModel(provider, model, model.DefaultEffort);
        else
            RefreshPicker();
        _ = Settings.RefreshProviderStatusesAsync();
        Settings.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsViewModel.DefaultPermission))
            {
                if (ActiveThread is null && !_draftRuntimeModeChosen) ActiveRuntimeMode = DefaultRuntimeMode;
            }
            if (args.PropertyName == nameof(SettingsViewModel.ShowEffort))
                OnPropertyChanged(nameof(ActiveModelTriggerLabel));
            if (args.PropertyName == nameof(SettingsViewModel.IsRefreshingProviderStatuses) &&
                ShowPickerProviders && BrowsingProvider?.Provider is { Models.Count: 0 } emptyProvider)
                PickerEmptyMessage = Settings.PickerStatus(emptyProvider.InstanceId);
        };
    }

    private void ApplyConfiguredProviders()
    {
        if (ActiveThread is { } thread && !string.IsNullOrEmpty(thread.Selection.InstanceId))
            SyncThreadSelection(thread);
        else if (SessionProviders.FirstOrDefault() is { } first)
            SetModel(first, first.Models[0], first.Models[0].DefaultEffort);
        else
        {
            SelectedProvider = null;
            SelectedModel = null;
            RefreshPicker();
        }
        OnPropertyChanged(nameof(ActiveModelTriggerLabel));
    }

    private void SetModel(ProviderInstanceInfo provider, ModelDescriptor model, string effort)
    {
        SelectedProvider = provider;
        SelectedModel = model;
        ResponseSpeed = _speedBySelection.GetValueOrDefault(SpeedKey, "Standard");
        SelectedEffort = model.EffortLevels.Contains(effort) ? effort : model.DefaultEffort;
        RefreshPicker();
    }

    partial void OnIsModelPickerOpenChanged(bool value)
    {
        if (value)
        {
            if (!IsStaticPreview && Providers.Any(provider => provider.Models.Count == 0))
            {
                // Let the popup lay out and start animating before probing incomplete provider catalogs.
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsModelPickerOpen && !Settings.IsRefreshingProviderStatuses && Providers.Any(provider => provider.Models.Count == 0))
                        _ = Settings.RefreshProviderStatusesAsync();
                }, DispatcherPriority.Background);
            }
        }
        else
        {
            IsPermissionsPopoverOpen = false;
            var wasBrowsing = _pickerProviderId is not null;
            _pickerProviderId = null;
            if (ModelSearch.Length > 0) ModelSearch = "";
            else if (wasBrowsing) RefreshPicker();
        }
    }

    partial void OnIsPermissionsPopoverOpenChanged(bool value) => HoveredRuntimeMode = null;

    partial void OnModelSearchChanged(string value) => RefreshPicker();

    partial void OnIsMultiModelChanged(bool value)
    {
        _parallelModels.Clear();
        RefreshPicker();
    }

    partial void OnActiveRuntimeModeChanged(RuntimeMode value)
    {
        if (!_syncingThread && ActiveThread is { } thread)
        {
            UpdateThread(_engine.SetRuntimeMode(thread.ThreadId, value), preserveTimeline: true);
            if (value < thread.RuntimeMode && _liveRuns.TryGetValue(thread.ThreadId, out var run)) run.Cancel();
        }
    }

    private void RefreshPicker()
    {
        var availableProviders = ProvidersForProject(CurrentProject).ToArray();
        var browsing = _pickerProviderId == "" ? null
            : availableProviders.FirstOrDefault(item => item.InstanceId == _pickerProviderId)
                ?? availableProviders.FirstOrDefault(item => item.InstanceId == SelectedProvider?.InstanceId)
                ?? SessionProviders.FirstOrDefault() ?? availableProviders.FirstOrDefault();

        PickerProviders.Clear();
        PickerProviders.Add(new PickerProvider(null, UiText.T("收藏"), browsing is null));
        var preferredOrder = new[] { ProviderDriverKind.Codex, ProviderDriverKind.Claude, ProviderDriverKind.Antigravity,
            ProviderDriverKind.OpenCode, ProviderDriverKind.Pi, ProviderDriverKind.Grok, ProviderDriverKind.Cursor };
        foreach (var provider in availableProviders.OrderBy(item =>
                 Array.IndexOf(preferredOrder, item.Driver) is var index && index >= 0 ? index : preferredOrder.Length))
            PickerProviders.Add(new PickerProvider(provider, provider.DisplayName, provider == browsing));
        BrowsingProvider = PickerProviders.First(item => item.IsSelected);

        var term = ModelSearch.Trim();
        var allModels = SessionProviders.SelectMany(provider => provider.Models.Select(model => (Provider: provider, Model: model)));
        var candidates = term.Length > 0 ? allModels
            : browsing is null ? allModels.Where(item => _favorites.Contains(new(item.Provider.InstanceId, item.Model.Id)))
            : browsing.Models.Select(model => (Provider: browsing, Model: model));
        PickerModels.Clear();
        foreach (var (provider, model) in candidates.Where(item => item.Model.Label.Contains(term, StringComparison.OrdinalIgnoreCase)
                     || item.Model.Id.Contains(term, StringComparison.OrdinalIgnoreCase)))
        {
            var selected = IsMultiModel ? _parallelModels.Any(item => item.Provider.InstanceId == provider.InstanceId && item.Model.Id == model.Id)
                : SelectedProvider?.InstanceId == provider.InstanceId && SelectedModel?.Id == model.Id;
            PickerModels.Add(new PickerModel(provider, model,
                PickerModels.Count < 9 ? $"{ShortcutModifier}{PickerModels.Count + 1}" : "",
                selected, _favorites.Contains(new(provider.InstanceId, model.Id))));
        }
        HasPickerModels = PickerModels.Count > 0;
        PickerEmptyMessage = term.Length > 0 ? UiText.T("没有匹配的模型")
            : browsing is { Models.Count: 0 } ? Settings.PickerStatus(browsing.InstanceId)
            : Providers.Count == 0 ? UiText.T("尚未添加智能体提供方") : UiText.T("暂无收藏模型");
        OnPropertyChanged(nameof(CanOpenPickerProviderSetup));

        PickerEfforts.Clear();
        if (SelectedModel is not null)
        {
            foreach (var effort in SelectedModel.EffortLevels)
                PickerEfforts.Add(new PickerEffort(effort, effort == SelectedEffort));
        }
        RefreshPickerSpeeds();
    }

    private void RefreshPickerSpeeds()
    {
        // The live catalog can replace this fixture with its per-model service tier descriptors.
        IReadOnlyList<string> speeds = SelectedModel?.Id switch
        {
            "gpt-6.2-sol" => ["Standard", "Fast", "Ultrafast"],
            "gpt-6.2-astra" => ["Standard", "Fast"],
            _ when SelectedModel?.SupportsFastMode == true => ["Standard", "Fast"],
            _ => []
        };
        PickerSpeeds.Clear();
        foreach (var speed in speeds)
            PickerSpeeds.Add(new PickerSpeed(speed, speed == ResponseSpeed));
        OnPropertyChanged(nameof(HasPickerSpeeds));
    }

    [RelayCommand]
    private void SelectSpeed(PickerSpeed speed)
    {
        _speedBySelection[SpeedKey] = speed.Label;
        ResponseSpeed = speed.Label;
        RefreshPickerSpeeds();
    }

    [RelayCommand]
    private void ToggleModelPicker() => IsModelPickerOpen = !IsModelPickerOpen;

    [RelayCommand]
    private void TogglePermissionsPopover() => IsPermissionsPopoverOpen = !IsPermissionsPopoverOpen;

    [RelayCommand]
    private void SelectProvider(PickerProvider provider)
    {
        _pickerProviderId = provider.Provider?.InstanceId ?? "";
        if (ModelSearch.Length > 0) ModelSearch = "";
        else RefreshPicker();
    }

    [RelayCommand]
    private void ToggleFavorite(PickerModel item)
    {
        var key = new ModelFavorite(item.Provider.InstanceId, item.Model.Id);
        if (!_favorites.Add(key))
            _favorites.Remove(key);
        try { PersistentEngine?.WriteModelFavorites(_favorites); }
        catch (DbException exception)
        {
            Trace.TraceWarning("Could not save local model favorites: {0}", exception.ErrorCode);
        }
        RefreshPicker();
    }

    [RelayCommand]
    private void SelectModel(PickerModel item)
    {
        if (IsMultiModel)
        {
            var index = _parallelModels.FindIndex(model => item.Provider.InstanceId == model.Provider.InstanceId && item.Model.Id == model.Model.Id);
            if (index >= 0)
                _parallelModels.RemoveAt(index);
            else
                _parallelModels.Add(item);
        }

        var effort = SelectedModel == item.Model ? SelectedEffort : item.Model.DefaultEffort;
        SetModel(item.Provider, item.Model, effort);
        CommitSelection();
    }

    [RelayCommand]
    private void SelectEffort(PickerEffort effort)
    {
        SelectedEffort = effort.Label;
        RefreshPicker();
        CommitSelection();
    }

    private void CommitSelection()
    {
        if (ActiveThread is not null && CurrentSelection() is { } selection && selection != ActiveThread.Selection)
            UpdateThread(_engine.SwitchModel(ActiveThread.ThreadId, selection), preserveTimeline: true);
    }

    private ModelSelection? CurrentSelection() => SelectedProvider is null || SelectedModel is null
        ? null : new ModelSelection(SelectedProvider.InstanceId, SelectedProvider.Driver, SelectedModel.Id, SelectedEffort);

    [RelayCommand]
    private void SelectRuntimeMode(string modeName)
    {
        if (Enum.TryParse<RuntimeMode>(modeName, out var mode))
        {
            if (ActiveThread is null) _draftRuntimeModeChosen = true;
            ActiveRuntimeMode = mode;
        }
    }

    public void PreviewRuntimeMode(string? modeName) =>
        HoveredRuntimeMode = IsPermissionsPopoverOpen && Enum.TryParse<RuntimeMode>(modeName, out var mode) ? mode : null;

    [RelayCommand]
    private void ToggleVoice() => IsRecordingVoice = !IsRecordingVoice;

    internal async Task AddComposerAttachmentAsync(string? threadId, ComposerAttachment attachment)
    {
        var snapshotFailed = false;
        if (threadId is not null && PersistentEngine is { } store && Threads.Any(thread => thread.ThreadId == threadId))
        {
            try
            {
                attachment = await attachment.SnapshotForQueueAsync(store.QueuedFiles, _hostLifetime.Token);
            }
            catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // Keep a usable temporary attachment if durable storage is unavailable.
                snapshotFailed = true;
            }
        }
        if (_hostLifetime.IsCancellationRequested) return;

        if (threadId != ComposerContextId)
        {
            if (threadId is not null && (Threads.Any(thread => thread.ThreadId == threadId) ||
                Projects.Any(project => threadId == $"draft:{project.Id}")))
            {
                var draft = _draftAttachments.GetValueOrDefault(threadId) ?? [];
                if (draft.Length < ComposerAttachment.MaxCount && !draft.Any(attachment.Matches) && !ExceedsImageBudget(draft, attachment))
                {
                    _draftAttachments[threadId] = [.. draft, attachment];
                    SaveBackgroundDraftAttachment(threadId, attachment);
                }
            }
            return;
        }
        if (Attachments.Any(attachment.Matches)) return;
        if (Attachments.Count >= ComposerAttachment.MaxCount)
        {
            AttachmentFeedback = UiText.T("每条消息最多添加 100 个附件。");
            return;
        }
        if (ExceedsImageBudget(Attachments, attachment))
        {
            AttachmentFeedback = UiText.T("每条消息中的图片总大小不能超过 80 MB。");
            return;
        }
        Attachments.Add(attachment);
        if (snapshotFailed) AttachmentFeedback = UiText.T("附件仅保留在当前运行期间，未能保存到本机草稿。");
    }

    private static bool ExceedsImageBudget(IEnumerable<ComposerAttachment> current, ComposerAttachment added) =>
        added.IsImage && current.Where(item => item.IsImage).Sum(item => item.SizeBytes) + added.SizeBytes > ComposerAttachment.MaxTotalImageBytes;

    [RelayCommand]
    private void RemoveAttachment(ComposerAttachment attachment)
    {
        Attachments.Remove(attachment);
        AttachmentFeedback = "";
    }

    private string? ValidateAttachments(IReadOnlyList<ComposerAttachment> files, ModelSelection selection)
    {
        if (files.Any(file => !file.SnapshotIsAvailable))
            return UiText.T("附件缺失或已损坏，请移除后重新添加；没有发送。");
        if (files.Count == 0 || IsStaticPreview) return null;
        var provider = Providers.FirstOrDefault(item => item.InstanceId == selection.InstanceId);
        var remote = provider?.Configuration?.RemoteHost is { Length: > 0 };
        var streamsImages = selection.Driver is ProviderDriverKind.Claude or ProviderDriverKind.Antigravity or ProviderDriverKind.AcpRegistry or ProviderDriverKind.OpenCode;
        if (remote && (!streamsImages || files.Any(file => !file.IsImage)))
            return UiText.T("此 SSH 提供方无法接收这些本地附件。");
        if (!files.Any(file => file.IsImage)) return null;
        if (provider?.Models.FirstOrDefault(model => model.Id == selection.ModelId)?.SupportsImageInput == false)
            return UiText.T("当前模型不支持图像附件。请移除图片或切换模型。");
        var supportsImages = selection.Driver switch
        {
            ProviderDriverKind.Codex or ProviderDriverKind.Claude or ProviderDriverKind.OpenCode or ProviderDriverKind.Pi => true,
            ProviderDriverKind.Antigravity or ProviderDriverKind.AcpRegistry => SelectedProvider?.InstanceId != selection.InstanceId || _activeComposerCapabilities.SupportsImages != false,
            ProviderDriverKind.Cursor => provider?.Configuration?.LoginMethod == "sdk" && provider.Configuration.RemoteHost.Length == 0,
            _ => false
        };
        return supportsImages ? null : UiText.T("当前智能体不支持图像附件。请移除图片或切换智能体。");
    }

    private IReadOnlyList<ModelSelection> ComposerSelections(ModelSelection selection) => IsMultiModel && _parallelModels.Count > 0
        ? _parallelModels.Select(item => new ModelSelection(item.Provider.InstanceId, item.Provider.Driver,
            item.Model.Id, item.Model == SelectedModel ? SelectedEffort : item.Model.DefaultEffort)).ToArray()
        : [selection];

    [RelayCommand]
    private async Task SendPrompt()
    {
        if (_creatingThread || _savingComposerQueue || ComposerImportInProgress()) return;
        var prompt = ComposerText.Trim();
        if (Attachments.Count == 0 && ReplyDraft is null && RunComposerCommand(prompt))
        {
            ComposerText = "";
            DismissComposerSuggestions();
            return;
        }
        if ((prompt.Length == 0 && Attachments.Count == 0) || CurrentSelection() is not { } selection)
            return;
        var submission = SnapshotComposer(prompt, selection);
        var selections = IsActiveThreadRunning ? [selection] : ComposerSelections(selection);
        foreach (var target in selections)
            if (ValidateAttachments(submission.Attachments, target) is { } feedback)
            {
                AttachmentFeedback = feedback;
                return;
            }

        if (submission.Attachments.Any(file => file.QueueSnapshot is not null))
        {
            if (!await VerifyComposerAttachmentsBeforeSendAsync(submission) || ComposerImportInProgress()) return;
            if (CurrentSelection() != selection ||
                !(IsActiveThreadRunning ? [selection] : ComposerSelections(selection)).SequenceEqual(selections))
            {
                AttachmentFeedback = UiText.T("验证附件时输入有改动，请再发送一次。");
                return;
            }
        }

        ProjectComposerDraftSnapshot? starterDraft = null;
        if (ActiveThread is null)
        {
            if ((DraftProject is { IsArchived: false } draftProject ? draftProject : AvailableProjects.FirstOrDefault()) is not { } project)
            {
                OpenAddProject();
                return;
            }
            starterDraft = CaptureProjectComposerDraft(project);
            var created = await CreateProjectThreadFromComposerAsync(project, selection, submission, starterDraft);
            if (created is null) return;
            if (ActiveThread?.ThreadId != created.ThreadId)
            {
                SendPreviewTurn(submission, selections, target: created);
                ConsumeProjectComposerDraft(starterDraft, submission);
                return;
            }
        }

        CommitSelection();
        if (CanSteer && TryDispatchSteer(submission, selection))
            return;

        if (IsActiveThreadRunning)
        {
            var threadId = ActiveThread.ThreadId;
            if (await SnapshotQueueSubmissionAsync(threadId, submission) is not { } saved ||
                !TryEnqueueComposerPrompt(threadId, new QueuedPrompt(Guid.NewGuid(), selection, saved), promote: false))
                return;
            // The original turn can finish while a large attachment is copied.
            if (ActiveThread is { } current && current.ThreadId == threadId && !IsRunning(current))
                TryRunNextQueuedPrompt(threadId);
        }
        else
        {
            SendPreviewTurn(submission, selections);
        }
        ClearComposer();
        ConsumeProjectComposerDraft(starterDraft, submission);
    }

    private bool TryDispatchSteer(ComposerSubmission submission, ModelSelection selection)
    {
        if (ActiveThread is not { } thread || Settings.ReadComposerPreferences().FollowUp != ComposerFollowUp.Steer)
            return false;

        if (IsStaticPreview)
        {
            _ = AddStaticPreviewRepliesAsync(thread, submission, [selection], steering: true);
            ClearComposer();
            return true;
        }

        if (!_liveRuns.TryGetValue(thread.ThreadId, out var run))
            return false;
        var active = _activeProviderExecutions.GetValueOrDefault(thread.ThreadId);
        var matchingLocal = active is { IsLocal: true, IsDirectComposerTurn: true }
            ? new ComposerRunningTurn(active.Selection, active.RuntimeMode, active.InteractionMode)
            : null;
        var plainText = submission.Attachments.Count == 0 && submission.ReplyTo is null &&
            !string.IsNullOrWhiteSpace(submission.Text) && !submission.Text.StartsWith('/') &&
            !submission.Text.Any(IsCurrencyPrefix);
        if (!ComposerFollowUpRouting.CanRestart(
                matchingLocal, selection, submission.RuntimeCeiling, submission.InteractionCeiling,
                CanSteer, run.IsCancellationRequested, _pendingActions.ContainsKey(thread.ThreadId), IsMultiModel,
                _delegations.ListByParent(thread.ThreadId).Any(task => task.IsActive), plainText))
            return false;

        // The ordinary queue keeps incompatible input without interrupting the
        // provider. Only cancel after the priority follow-up has been accepted.
        if (!TryEnqueueComposerPrompt(thread.ThreadId, new QueuedPrompt(Guid.NewGuid(), selection, submission), promote: true))
            return true;
        ClearComposer();
        _restartAfterSteer.Add(thread.ThreadId);
        run.Cancel();
        return true;
    }

    [RelayCommand]
    private async Task EditQueuedPrompt(QueuedPrompt prompt)
    {
        var index = QueuedPrompts.IndexOf(prompt);
        if (_savingComposerQueue || index < 0 || !prompt.CanEdit || ActiveThread is not { } thread)
            return;
        QueuedPrompt? replacement = null;
        if (!string.IsNullOrWhiteSpace(ComposerText) || Attachments.Count > 0 || ReplyDraft is not null)
        {
            if (CurrentSelection() is not { } selection)
            {
                AttachmentFeedback = UiText.T("未选模型，原草稿未替换。");
                return;
            }
            var submission = SnapshotComposer(ComposerText.Trim(), selection);
            if (await SnapshotQueueSubmissionAsync(thread.ThreadId, submission) is not { } saved) return;
            replacement = new QueuedPrompt(Guid.NewGuid(), selection, saved);
        }
        // The queue can be reordered or drain while copying. Refresh the index, and
        // apply no UI change if the selected item was dispatched or removed.
        index = QueuedPrompts.IndexOf(prompt);
        if (index < 0 || ActiveThread?.ThreadId != thread.ThreadId) return;
        if (prompt.Submission.ComposerQueueId is not null && PersistentEngine is { } store)
        {
            var focused = ToStoredPrompt(thread.ThreadId, prompt);
            var savedReplacement = replacement is null ? null : ToStoredPrompt(thread.ThreadId, replacement);
            if (!SaveComposerQueueChange(() => store.MoveComposerPromptToDraft(focused, savedReplacement))) return;
            if (replacement is not null) replacement = MarkPersisted(replacement);
        }
        if (replacement is not null) QueuedPrompts[index] = replacement;
        else QueuedPrompts.RemoveAt(index);
        SetComposerDraftFields(prompt.Text, prompt.Submission.ReplyTo, files: prompt.Submission.Attachments);
        if (CurrentSelection()?.InstanceId == prompt.Submission.ProviderId)
            _activeComposerCapabilities = _activeComposerCapabilities with { Actions = prompt.Submission.Actions };
        AttachmentFeedback = "";
        NotifyQueue();
    }

    [RelayCommand]
    private void PromoteQueuedPrompt(QueuedPrompt prompt)
    {
        var index = QueuedPrompts.IndexOf(prompt);
        if (index <= 0 || ActiveThread is not { } thread) return;
        var to = prompt.Submission.ThreadDelivery is null ? index - 1 : 0;
        var order = QueuedPrompts.ToList();
        order.RemoveAt(index);
        order.Insert(to, prompt);
        if (!PersistQueueMove(thread.ThreadId, order)) return;
        if (PersistentEngine is null && prompt.Submission.ThreadDelivery is { } delivery)
            _threadMailbox.Promote(delivery.RunId);
        QueuedPrompts.Move(index, to);
    }

    [RelayCommand]
    private void CancelQueuedPrompt(QueuedPrompt prompt)
    {
        if (prompt.Submission.ThreadDelivery is { } delivery)
            _threadMailbox.CancelIfQueued(delivery.RunId);
        if (prompt.Submission.ComposerQueueId is { } id && PersistentEngine is { } store && ActiveThread is { } thread &&
            !SaveComposerQueueChange(() => store.RemoveComposerPrompt(thread.ThreadId, id))) return;
        QueuedPrompts.Remove(prompt);
        NotifyQueue();
    }

    [RelayCommand]
    private async Task RunQueuedPrompt()
    {
        if (_savingComposerQueue || IsActiveThreadRunning || ActiveThread is not { } thread ||
            QueuedPrompts.FirstOrDefault() is not { } prompt)
            return;
        if (prompt.NeedsReview || prompt.NeedsContentReview)
        {
            AttachmentFeedback = UiText.T(prompt.NeedsReview ? "上次发送结果未知，请先检查内容再发送。" : "发送前需检查内容");
            return;
        }
        if (prompt.RequiresManualStart && !SessionProviders.Any(provider => provider.IsAvailable &&
            provider.InstanceId == prompt.Selection.InstanceId && provider.Driver == prompt.Selection.Driver &&
            provider.Models.Any(model => model.Id == prompt.Selection.ModelId)))
        {
            AttachmentFeedback = UiText.T("原提供方或模型暂不可用，排队消息仍已保留。");
            return;
        }
        if (ValidateAttachments(prompt.Submission.Attachments, prompt.Selection) is { } feedback)
        {
            AttachmentFeedback = feedback;
            return;
        }
        if (prompt.Submission.Attachments.Count > 0)
        {
            _savingComposerQueue = true;
            try
            {
                foreach (var file in prompt.Submission.Attachments)
                    if (!await file.VerifySnapshotAsync(_hostLifetime.Token))
                    {
                        if (ActiveThread?.ThreadId == thread.ThreadId)
                            AttachmentFeedback = UiText.T("排队附件缺失或已损坏，请打开消息检查；没有发送。");
                        return;
                    }
            }
            catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { return; }
            finally { _savingComposerQueue = false; }
        }
        if (ActiveThread?.ThreadId == thread.ThreadId && !IsActiveThreadRunning && QueuedPrompts.FirstOrDefault() == prompt)
            TryRunNextQueuedPrompt(thread.ThreadId, manualStart: true);
    }

    private void NotifyQueue()
    {
        OnPropertyChanged(nameof(QueuedPrompts));
        OnPropertyChanged(nameof(HasQueuedPrompts));
    }

    private void ClearComposer()
    {
        ClearComposerDraftFields();
        AttachmentFeedback = "";
        DismissComposerSuggestions();
        IsRecordingVoice = false;
        IsModelPickerOpen = false;
    }

    private void SendPreviewTurn(ComposerSubmission submission, IReadOnlyList<ModelSelection> selections,
        ThreadRecord? target = null)
    {
        if ((target ?? ActiveThread) is not { } thread) return;
        if (IsStaticPreview)
        {
            if (selections.Count == 1)
                _ = PlayPreviewTurnAsync(thread, submission, selections[0]);
            else
                _ = AddStaticPreviewRepliesAsync(thread, submission, selections, steering: false);
            return;
        }

        _ = RunProviderTurnsAsync(thread, submission, selections);
    }

    private async Task AddStaticPreviewRepliesAsync(ThreadRecord thread, ComposerSubmission submission,
        IReadOnlyList<ModelSelection> selections, bool steering)
    {
        var attachments = await PersistComposerAttachmentsAsync(submission, CancellationToken.None);
        var turns = (Threads.FirstOrDefault(item => item.ThreadId == thread.ThreadId)?.Turns ?? thread.Turns).ToList();
        foreach (var target in selections)
        {
            var reply = steering ? UiText.T("已添加中途引导。") : $"静态预览 · **{target.Driver}** · `{target.ModelId}` · {target.Effort}。";
            var turn = _engine.AppendTurn(thread.ThreadId, submission.Text, reply, target, attachments: attachments, replyTo: submission.ReplyTo);
            turns.Add(turn);
            if (ActiveThread?.ThreadId == thread.ThreadId) AddTurnModel(turn);
        }
        if (Threads.FirstOrDefault(item => item.ThreadId == thread.ThreadId) is { } current)
            ReplaceSidebarThread(current with { Turns = turns });
    }
}
