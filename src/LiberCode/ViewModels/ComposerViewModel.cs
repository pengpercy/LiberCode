using System.Collections.ObjectModel;
using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed record PickerProvider(ProviderInstanceInfo? Provider, string Label, bool IsSelected)
{
    public bool IsFavorites => Provider is null;
}
public sealed record PickerSpeed(ModelServiceTier Tier, bool IsSelected)
{
    public string Label => Tier.Label;
    public bool IsStandard => Label == "Standard";
    public bool IsFast => Label == "Fast";
    public bool IsUltra => Label == "Ultrafast";
    public string Description => Tier.Description.Length > 0 ? Tier.Description : UiText.T(Label switch
    {
        "Fast" => "响应更快，费用更高",
        "Ultrafast" => "响应最快，费用更高",
        _ => "默认响应速度"
    });
}
public sealed class PickerModel : ObservableObject
{
    private bool _isSelected;

    public PickerModel(ProviderInstanceInfo provider, ModelDescriptor model, string shortcut, bool selected,
        bool favorite = false, bool selectable = true)
    {
        Provider = provider;
        Model = model;
        DisplayName = model.Label;
        Shortcut = shortcut;
        _isSelected = selected;
        IsFavorite = favorite;
        IsSelectable = selectable;
    }

    public ProviderInstanceInfo Provider { get; }
    public ModelDescriptor Model { get; }
    public string Shortcut { get; }
    public bool IsFavorite { get; }
    public bool IsSelectable { get; }
    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    public string FavoriteIcon => IsFavorite ? "FavoriteIcon" : "StarIcon";
    public bool IsUnavailable => !IsSelectable;
    public string DisplayName { get; init; }
    // Literal source metadata is shown only for otherwise indistinguishable
    // flattened OpenCode search rows. It never participates in model routing.
    public string SearchSourceLabel { get; init; } = "";
    public bool HasSearchSourceLabel => SearchSourceLabel.Length > 0;
    public string AccessibleName => HasSearchSourceLabel ? $"{DisplayName} — {SearchSourceLabel}" : DisplayName;
    public string Tooltip => $"{DisplayName}\n{Provider.DisplayName} · {Model.Id}";
    public bool ShowProviderBadge { get; init; }
    public bool ShowNewBadge => IsSelectable && Provider.NewModelIds?.Contains(Model.Id, StringComparer.Ordinal) == true;
    public string ProviderBadge => string.Concat(Provider.DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Take(2).Select(word => char.ToUpperInvariant(word[0])));
}

public sealed record PickerListEntry(PickerModel? Model, string Key, string Label = "", bool Expanded = false)
{
    public bool IsSection => Model is null;
    public string SectionLabel => (Expanded ? "▾  " : "▸  ") + Label;
    public static string ModelKey(PickerModel model) => $"model:{model.Provider.InstanceId.Length}:{model.Provider.InstanceId}{model.Model.Id}";
}

public sealed record PickerEffort(string Value, bool IsSelected, string? ProviderLabel = null, string? Description = null, bool IsDefault = false)
{
    public bool ShowDefault => IsDefault && Value != "default" && Value.Length > 0;
    public string DisplayLabel => ProviderLabel ?? (Value switch
    {
        "" or "default" => "Default",
        "xhigh" => "Extra High",
        "max" => "Max",
        _ => char.ToUpperInvariant(Value[0]) + Value[1..]
    });
}
public sealed record QueuedPrompt(Guid Id, ModelSelection Selection, ComposerSubmission Submission)
{
    public string Text => Submission.Text;
    public bool CanEdit => Submission.ThreadDelivery is null;
    public bool RequiresManualStart { get; init; }
    public bool NeedsReview { get; init; }
    public bool NeedsContentReview { get; init; }
    public long SavedQueueOrder { get; init; }
    internal string? SavedQueueReplyKey { get; init; }
    private string PreviewText => Text.Length > 0
        ? ComposerInlineTokens.FileLinksToPlainText(ComposerInlineSkills.ProjectPreview(Text,
            Submission.ProviderId == Selection.InstanceId ? Submission.Actions.Where(action => action.IsSkill).ToArray() : [],
            skill => skill.Name, skill => skill.DisplayName))
        : string.Join("、", Submission.Attachments.Select(attachment => attachment.Name));
    public string QueuePreviewText => PreviewText;
    public string QueueStatusLabel => (Submission.FreshContextRequested ? UiText.T("新会话上下文") + " · " : "") + UiText.T(NeedsReview ? "上次发送结果未知，点此检查" :
        NeedsContentReview ? "发送前需检查内容" : RequiresManualStart ? "等待手动继续" : "已排队");
    public string QueueEditButtonLabel => UiText.T(NeedsReview || NeedsContentReview ? "取回核对" : "编辑排队消息");
    public string DisplayText => NeedsReview ? $"{UiText.T("上次发送结果未知，点此检查")} · {PreviewText}" :
        NeedsContentReview ? $"{UiText.T("发送前需检查内容")} · {PreviewText}" : PreviewText;
}

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<string, ObservableCollection<QueuedPrompt>> _queues = [];
    private readonly List<PickerModel> _parallelModels = [];
    private static readonly ModelFavorite[] InitialFavorites =
        [new("codex", "gpt-6.2-sol"), new("claude", "claude-sonnet-4-6")];
    private readonly HashSet<ModelFavorite> _favorites;
    private readonly Dictionary<(ProviderInstanceInfo Provider, string Model, string Directory), ModelDescriptor> _pickerModelOptions = [];
    private CancellationTokenSource? _modelOptionsRequest;
    private readonly Dictionary<string, string> _drafts = [];
    private readonly Dictionary<string, ComposerAttachment[]> _draftAttachments = [];
    // Null follows the active model or first configured provider. Empty selects Favorites explicitly.
    private string? _pickerProviderId;

    private readonly ObservableCollection<QueuedPrompt> _emptyQueue = [];

    public ObservableCollection<PickerProvider> PickerProviders { get; } = [];
    public ObservableCollection<PickerModel> PickerModels { get; } = [];
    public ObservableCollection<PickerEffort> PickerEfforts { get; } = [];
    public ObservableCollection<PickerListEntry> PickerRows { get; } = [];
    private readonly HashSet<string> _expandedPickerSections = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedPickerSections = new(StringComparer.Ordinal);
    private PickerModel? _unavailablePickerModel;
    private const string UnavailablePickerDraftFeedback = "当前模型暂不可用，草稿未发送。";
    public ObservableCollection<PickerSpeed> PickerSpeeds { get; } = [];
    private readonly Dictionary<(string Thread, string Provider, string Model), string?> _speedBySelection = [];
    private (string Thread, string Provider, string Model) SpeedKey =>
        (ActiveThread?.ThreadId ?? "", SelectedProvider?.InstanceId ?? "", SelectedModel?.Id ?? "");
    public bool HasPickerSpeeds => PickerSpeeds.Count > 0;
    public ObservableCollection<ComposerAttachment> Attachments { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAttachmentFeedback))]
    private string _attachmentFeedback = "";

    public bool HasAttachmentFeedback => AttachmentFeedback.Length > 0;

    private bool ComposerImportInProgress() => IsAttachmentImporting;
    public ObservableCollection<QueuedPrompt> QueuedPrompts => ActiveThread is null || !_queues.TryGetValue(ActiveThread.ThreadId, out var queue)
        ? _emptyQueue : queue;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveModelTriggerLabel))]
    private ProviderInstanceInfo? _selectedProvider;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveModelTriggerLabel), nameof(HasEffortLevels), nameof(HasNoPickerEffort), nameof(PickerEffortModelLabel), nameof(PickerEffortHeading))]
    private ModelDescriptor? _selectedModel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveModelTriggerLabel))]
    private string _selectedEffort = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveRuntimeModeLabel), nameof(ActiveRuntimeModeIcon), nameof(PermissionPreviewLabel), nameof(PermissionDescription),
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

    private string? _selectedServiceTier;
    private bool? _selectedThinking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUltracodeEnabled))]
    private bool? _selectedUltracode;
    public bool IsUltracodeEnabled => SelectedUltracode == true;

    [ObservableProperty]
    private bool _isMultiModel;

    [ObservableProperty]
    private bool _hasPickerModels;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PickerEffortEmptyMessage))]
    private bool _isLoadingPickerModelOptions;
    public string PickerEffortEmptyMessage => UiText.T(_unavailablePickerModel is not null
        ? "当前模型暂不可用，恢复连接后可以调整推理强度。"
        : IsLoadingPickerModelOptions ? "正在读取模型选项…"
        : AreSelectedModelOptionsUnknown ? "未能确认模型选项，将使用提供方默认设置。" : "无推理强度选项");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPickerProviders))]
    private string _modelSearch = "";

    public bool ShowPickerProviders => string.IsNullOrWhiteSpace(ModelSearch);

    [ObservableProperty]
    private PickerProvider? _browsingProvider;

    [ObservableProperty]
    private string _pickerEmptyMessage = "";

    public bool CanOpenPickerProviderSetup => BrowsingProvider?.Provider is { } provider && ModelSearch.Trim().Length == 0 &&
        (!HasUsablePickerModels(provider) || _unavailablePickerModel?.Provider.InstanceId == provider.InstanceId);
    public bool ShowPickerSetupWithModels => HasPickerModels && CanOpenPickerProviderSetup;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PermissionPreviewLabel), nameof(PermissionDescription))]
    private RuntimeMode? _hoveredRuntimeMode;

    public RuntimeMode DefaultRuntimeMode => Settings.DefaultPermission;
    private bool _draftRuntimeModeChosen;
    public string ActiveModelTriggerLabel
    {
        get
        {
            if (_unavailablePickerModel is { } unavailable)
                return $"{unavailable.Model.Label} · {UiText.T("不可用")}";
            if (SelectedModel is not { } model) return UiText.T("选择模型");
            var displayName = PickerDisplayName(SelectedProvider, model);
            if (model.Driver == ProviderDriverKind.Codex)
            {
                var label = displayName == model.Label && displayName.StartsWith("GPT-", StringComparison.OrdinalIgnoreCase)
                    ? displayName[4..] : displayName;
                return !Settings.ShowEffort || AreSelectedModelOptionsUnknown || SelectedEffort is "" or "default"
                    ? label : $"{label} {new PickerEffort(SelectedEffort, false).DisplayLabel}";
            }
            if (!Settings.ShowEffort || AreSelectedModelOptionsUnknown) return displayName;

            var effortLabel = SelectedEffort;
            if (model.Driver == ProviderDriverKind.Pi && model.EffortLevels.Any(level => !string.IsNullOrWhiteSpace(level)))
            {
                // Pi may report reasoning capability without a current or default level.
                // The name is a passive hint, not a level or a selection override.
                effortLabel = model.EffortLevels.Contains(SelectedEffort, StringComparer.Ordinal) && SelectedEffort.Length > 0
                    ? new PickerEffort(SelectedEffort, false,
                        model.EffortOptions?.FirstOrDefault(option => option.Id == SelectedEffort)?.Label is { Length: > 0 } label
                            ? label : null).DisplayLabel
                    : "Thinking";
            }
            return effortLabel.Length == 0 ? displayName : $"{displayName} · {effortLabel}";
        }
    }
    public bool HasEffortLevels => !AreSelectedModelOptionsUnknown &&
        SelectedModel is { EffortLevels.Count: > 0 } or { SupportsThinkingToggle: true };
    public bool HasNoPickerEffort => !HasEffortLevels;
    public string PickerEffortModelLabel => SelectedModel is { } model
        ? PickerDisplayName(SelectedProvider, model) : _unavailablePickerModel?.Model.Label ?? "";
    public string PickerEffortHeading => UiText.T(SelectedModel is { EffortLevels.Count: 0, SupportsThinkingToggle: true }
        ? "思考开关" : "推理强度");
    internal event Action<bool>? PickerModelCommitted;
    public string ActiveRuntimeModeLabel => UiText.T(ModeLabel(ActiveRuntimeMode));
    public string ActiveRuntimeModeIcon => ActiveRuntimeMode switch
    {
        RuntimeMode.ApprovalRequired => "LockIcon",
        RuntimeMode.AutoAcceptEdits => "PenIcon",
        RuntimeMode.FullAccess => "ShieldOffIcon",
        _ => "ShieldIcon"
    };
    public string PermissionPreviewLabel => IsPlanMode ? UiText.T("计划模式") : UiText.T(ModeLabel(HoveredRuntimeMode ?? ActiveRuntimeMode));
    public string PermissionDescription => IsPlanMode
        ? UiText.T("计划模式优先。此处权限用于普通会话；可用工具取决于提供方。")
        : DescribeRuntimeMode(HoveredRuntimeMode ?? ActiveRuntimeMode);
    public bool IsApprovalMode => ActiveRuntimeMode == RuntimeMode.ApprovalRequired;
    public bool IsAutoAcceptMode => ActiveRuntimeMode == RuntimeMode.AutoAcceptEdits;
    public bool IsAutoMode => ActiveRuntimeMode == RuntimeMode.Auto;
    public bool IsFullAccessMode => ActiveRuntimeMode == RuntimeMode.FullAccess;
    public bool CanSelectApprovalMode => SelectedProvider?.Driver is not (ProviderDriverKind.AcpRegistry or ProviderDriverKind.OpenCode or ProviderDriverKind.Cursor);
    public bool CanSelectAutoMode => SelectedProvider is not { Driver: ProviderDriverKind.Cursor } provider ||
        provider.Configuration is { LoginMethod: "sdk", RemoteHost.Length: 0 };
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
        var provider = Providers.FirstOrDefault(item => item.Driver == ProviderDriverKind.Codex && HasUsablePickerModels(item))
            ?? Providers.FirstOrDefault(HasUsablePickerModels);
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
        _pickerModelOptions.Clear();
        if (!TryRestoreProjectModelSeed()) RestoreCatalogSelection();
        OnPropertyChanged(nameof(ActiveModelTriggerLabel));
        if (SelectedProvider is { } selectedProvider && SelectedModel is { } selectedModel)
            RequestPickerModelOptions(selectedProvider, selectedModel);
    }

    private void RestoreCatalogSelection()
    {
        if (ActiveThread is { } thread && !string.IsNullOrEmpty(thread.Selection.InstanceId))
            SyncThreadSelection(thread);
        else if (CurrentSelection() is { } selection && SessionProviders.FirstOrDefault(provider => provider.InstanceId == selection.InstanceId && HasUsablePickerModels(provider)) is { } provider &&
                 FindPickerModel(provider, selection.ModelId) is { } updated && !IsProviderModelHidden(provider.InstanceId, updated.Id))
            SetModel(provider, updated, selection.Effort, selection.ServiceTier, selection.Thinking, selection.Ultracode, contextWindow: selection.ContextWindow);
        else if (!TryApplyAutomaticPickerModel())
            ClearAutomaticPickerModel();
    }

    // Catalogue-generated defaults are not an explicit choice. Keep retired
    // models in the picker and respect an already selected/saved identity,
    // but never generate a new choice from a legacy-only visible roster.
    private ModelDescriptor? AutomaticPickerModel(ProviderInstanceInfo provider)
    {
        var models = OrderedPickerModels(provider);
        // The frozen defaultability rule exempts Antigravity; leave remote
        // and unknown project routes on their established selection policy.
        return CurrentProject is { IsRemote: false } &&
            string.IsNullOrEmpty(provider.Configuration?.RemoteHost) && provider.Driver != ProviderDriverKind.Antigravity
            ? models.FirstOrDefault(model => !model.IsLegacy)
            : models.FirstOrDefault();
    }

    private bool TryApplyAutomaticPickerModel()
    {
        // Preserve the historical implicit provider route. A local
        // legacy-only roster is not authority to switch to another provider
        // (especially a remote or exempt Antigravity instance).
        var provider = SessionProviders.FirstOrDefault(HasUsablePickerModels);
        if (provider is null || AutomaticPickerModel(provider) is not { } model) return false;
        SetModel(provider, model, model.DefaultEffort);
        return true;
    }

    private void ClearAutomaticPickerModel()
    {
        _unavailablePickerModel = null;
        // Retire the old model authority before notifying option changes:
        // synchronous observers cannot dispatch the old choice with reset options.
        SelectedProvider = null;
        SelectedModel = null;
        _modelOptionsRequest?.Cancel();
        IsLoadingPickerModelOptions = false;
        _selectedServiceTier = null;
        _selectedThinking = null;
        _selectedContextWindow = null;
        SelectedUltracode = null;
        SelectedEffort = "";
        RefreshPicker();
    }

    private void SetModel(ProviderInstanceInfo provider, ModelDescriptor model, string effort, string? serviceTier = null,
        bool? thinking = null, bool? ultracode = null, bool restoreTier = false, string? contextWindow = null) =>
        SetModelCore(provider, model, effort, serviceTier, thinking, ultracode, restoreTier, contextWindow,
            preserveSavedEmptyClaudeEffort: false);

    private void SetModelCore(ProviderInstanceInfo provider, ModelDescriptor model, string effort, string? serviceTier,
        bool? thinking, bool? ultracode, bool restoreTier, string? contextWindow, bool preserveSavedEmptyClaudeEffort)
    {
        if (_unavailablePickerModel is not null && AttachmentFeedback == UiText.T(UnavailablePickerDraftFeedback))
            AttachmentFeedback = "";
        _unavailablePickerModel = null;
        _modelOptionsRequest?.Cancel();
        IsLoadingPickerModelOptions = false;
        model = _pickerModelOptions.GetValueOrDefault((provider, model.Id, ComposerDirectory(ActiveThread))) ?? model;
        SelectedProvider = provider;
        SelectedModel = model;
        var candidateTier = restoreTier ? serviceTier : serviceTier ?? _speedBySelection.GetValueOrDefault(SpeedKey);
        var validated = ComposerModelOptionPolicy.ValidateCatalogSelection(
            new(provider.InstanceId, provider.Driver, model.Id, effort, candidateTier, thinking, ultracode, contextWindow), model)
            ?? new ModelSelection(provider.InstanceId, provider.Driver, model.Id, "", null);
        // Only an exact saved blank from the ordinary local existing-thread
        // restoration path is distinct from a missing/invalid draft default.
        if (preserveSavedEmptyClaudeEffort && effort == "" && model.Driver == ProviderDriverKind.Claude)
            validated = validated with { Effort = "" };
        _selectedServiceTier = validated.ServiceTier;
        ResponseSpeed = model.ServiceTiers?.FirstOrDefault(tier => tier.Id == (_selectedServiceTier ?? model.DefaultServiceTier))?.Label ?? "Standard";
        _selectedThinking = validated.Thinking;
        SelectedUltracode = validated.Ultracode;
        _selectedContextWindow = validated.ContextWindow;
        SelectedEffort = validated.Effort;
        RefreshPicker();
    }

    private void PreserveUnavailablePickerSelection(ModelSelection selection, ProviderInstanceInfo? provider, ModelDescriptor? model)
    {
        var prior = _unavailablePickerModel;
        provider ??= (SelectedProvider?.InstanceId == selection.InstanceId ? SelectedProvider : null)
            ?? (prior?.Provider.InstanceId == selection.InstanceId ? prior.Provider : null)
            ?? new(selection.InstanceId, selection.Driver, selection.InstanceId, "", false, false, []);
        model ??= SelectedProvider?.InstanceId == selection.InstanceId && SelectedModel is { } selected &&
            (selected.Id == selection.ModelId || selected.Aliases?.Contains(selection.ModelId, StringComparer.Ordinal) == true)
            ? selected : prior?.Provider.InstanceId == selection.InstanceId && prior.Model.Id == selection.ModelId ? prior.Model : null;
        _modelOptionsRequest?.Cancel();
        IsLoadingPickerModelOptions = false;
        // A retained row displays identity only. It never becomes CurrentSelection
        // and never advertises selectable efforts or speed.
        var placeholder = new ModelDescriptor(selection.ModelId, model?.Label ?? selection.ModelId,
            selection.Driver, [], "", ShortName: model?.ShortName, SubProvider: model?.SubProvider);
        _unavailablePickerModel = new(provider with { Models = [], IsAvailable = false, IsAuthenticated = false },
            placeholder, "", true, selectable: false);
        SelectedProvider = null;
        SelectedModel = null;
        SelectedEffort = "";
        _selectedServiceTier = null;
        _selectedThinking = null;
        SelectedUltracode = null;
        _selectedContextWindow = null;
        RefreshPicker();
        OnPropertyChanged(nameof(ActiveModelTriggerLabel));
        OnPropertyChanged(nameof(PickerEffortModelLabel));
    }

    partial void OnIsModelPickerOpenChanged(bool value)
    {
        if (value)
        {
            _expandedPickerSections.Clear();
            _collapsedPickerSections.Clear();
            var providers = ProvidersForProject(CurrentProject).Where(IsPickerProviderAllowed).ToArray();
            var active = providers.FirstOrDefault(provider => provider.InstanceId == SelectedProvider?.InstanceId);
            _pickerProviderId = _unavailablePickerModel?.Provider.InstanceId ??
                ((active is null || HasUsablePickerModels(active)) &&
                providers.Any(provider => HasUsablePickerModels(provider) &&
                    provider.Models.Any(model => IsFavorite(provider, model))) ? "" : active?.InstanceId);
            RefreshPicker();
            if (SelectedProvider is { } selectedProvider && SelectedModel is { } selectedModel)
                RequestPickerModelOptions(selectedProvider, selectedModel);
            if (!IsStaticPreview && Providers.Count > 0)
            {
                // Let the popup lay out and start animating before probing incomplete provider catalogs.
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsModelPickerOpen && !Settings.IsRefreshingProviderStatuses)
                        _ = Settings.RefreshProviderStatusesForPickerAsync();
                }, DispatcherPriority.Background);
            }
        }
        else
        {
            ClearClaudeWorkspaceEffortScope();
            _modelOptionsRequest?.Cancel();
            IsLoadingPickerModelOptions = false;
            IsPermissionsPopoverOpen = false;
            var wasBrowsing = _pickerProviderId is not null;
            _pickerProviderId = null;
            if (ModelSearch.Length > 0) ModelSearch = "";
            else if (wasBrowsing) RefreshPicker();
            RefreshPendingHandoffPresentation();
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
        var availableProviders = ProvidersForProject(CurrentProject).Where(IsPickerProviderAllowed).ToArray();
        var providerList = availableProviders.AsEnumerable();
        var currentUnavailable = _unavailablePickerModel is { } unavailable && IsPickerProviderAllowed(unavailable.Provider)
            ? unavailable : null;
        if (currentUnavailable is not null && !availableProviders.Any(provider => provider.InstanceId == currentUnavailable.Provider.InstanceId))
            providerList = providerList.Append(currentUnavailable.Provider);
        var browsingId = _pickerProviderId ?? currentUnavailable?.Provider.InstanceId;
        var browsing = browsingId == "" ? null
            : providerList.FirstOrDefault(item => item.InstanceId == browsingId)
                ?? providerList.FirstOrDefault(item => item.InstanceId == SelectedProvider?.InstanceId)
                ?? availableProviders.FirstOrDefault();

        var providerRows = new List<PickerProvider> { new(null, UiText.T("收藏"), browsing is null) };
        var preferredOrder = new[] { ProviderDriverKind.Codex, ProviderDriverKind.Claude, ProviderDriverKind.Antigravity,
            ProviderDriverKind.OpenCode, ProviderDriverKind.Pi, ProviderDriverKind.Grok, ProviderDriverKind.Cursor };
        foreach (var provider in providerList.OrderBy(item =>
                 Array.IndexOf(preferredOrder, item.Driver) is var index && index >= 0 ? index : preferredOrder.Length))
            providerRows.Add(new PickerProvider(provider, provider.DisplayName, provider == browsing));
        SyncVisibleRows(PickerProviders, providerRows);
        BrowsingProvider = PickerProviders.First(item => item.IsSelected);

        var term = ModelSearch.Trim();
        var allModels = availableProviders.Where(HasUsablePickerModels)
            .SelectMany(provider => OrderedPickerModels(provider).Select(model => (Provider: provider, Model: model, Selectable: true)))
            .DistinctBy(item => (item.Provider.InstanceId, item.Model.Id));
        if (currentUnavailable is not null)
            allModels = allModels.Where(item => item.Provider.InstanceId != currentUnavailable.Provider.InstanceId ||
                item.Model.Id != currentUnavailable.Model.Id)
                .Append((currentUnavailable.Provider, currentUnavailable.Model, false));
        var candidates = term.Length > 0
            ? ModelPickerSearch.Rank(allModels, term, item => new ModelPickerSearch.Fields(PickerDisplayName(item.Provider, item.Model),
                ModelPickerSearch.DriverId(item.Provider.Driver), item.Provider.DisplayName, item.Model.Id,
                item.Model.ShortName, item.Model.SubProvider, item.Selectable && IsFavorite(item.Provider, item.Model)))
            : browsing is null ? ProviderModelOrdering.SortByProviderOrder(
                allModels.Where(item => item.Selectable && IsFavorite(item.Provider, item.Model)),
                item => item.Provider.InstanceId, PickerProviders.Select(item => item.Provider?.InstanceId).OfType<string>())
            : allModels.Where(item => item.Provider.InstanceId == browsing.InstanceId)
                .OrderByDescending(item => IsFavorite(item.Provider, item.Model));
        var modelRows = new List<PickerModel>();
        var pickerRows = new List<PickerListEntry>();
        var choices = candidates.ToArray();
        // A search flattens the ordinary backend section headings. Retain a
        // literal source label for same-instance, same-display-name OpenCode
        // choices only; provider/model IDs and rank/order stay unchanged.
        var ambiguousOpenCodeNames = term.Length == 0 ? new HashSet<(string, string)>()
            : choices.Where(item => item.Selectable && item.Provider.Driver == ProviderDriverKind.OpenCode)
                .GroupBy(item => (item.Provider.InstanceId, PickerDisplayName(item.Provider, item.Model)))
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        if (term.Length > 0 || browsing is null)
        {
            foreach (var (provider, model, selectable) in choices) AddModel(provider, model, selectable);
        }
        else
        {
            foreach (var item in choices.Where(item => !item.Selectable)) AddModel(item.Provider, item.Model, false);
            var usable = choices.Where(item => item.Selectable).ToArray();
            var ungrouped = usable.Where(item => string.IsNullOrEmpty(item.Model.SubProvider)).ToArray();
            foreach (var item in ungrouped.Where(item => !item.Model.IsLegacy || IsFavorite(item.Provider, item.Model)))
                AddModel(item.Provider, item.Model);
            foreach (var group in usable.Where(item => !string.IsNullOrEmpty(item.Model.SubProvider)).GroupBy(item => item.Model.SubProvider!))
                AddSection($"backend:{browsing.InstanceId.Length}:{browsing.InstanceId}{group.Key}", group.Key, group.ToArray());
            var legacy = ungrouped.Where(item => item.Model.IsLegacy && !IsFavorite(item.Provider, item.Model)).ToArray();
            if (legacy.Length > 0)
                AddSection($"legacy:{browsing.InstanceId}", UiText.T("旧版模型"), legacy);
        }
        // Do not tear down unchanged rows, focus targets, and their visual trees on each pick.
        SyncVisibleRows(PickerModels, modelRows);
        SyncVisibleRows(PickerRows, pickerRows);
        HasPickerModels = PickerRows.Count > 0;

        void AddModel(ProviderInstanceInfo provider, ModelDescriptor model, bool selectable = true)
        {
            if (!selectable && currentUnavailable is not null)
            {
                pickerRows.Add(new(currentUnavailable, PickerListEntry.ModelKey(currentUnavailable)));
                return;
            }
            var selected = IsMultiModel ? _parallelModels.Any(item => item.Provider.InstanceId == provider.InstanceId && item.Model.Id == model.Id)
                : SelectedProvider?.InstanceId == provider.InstanceId && SelectedModel?.Id == model.Id;
            var shortcut = Settings.PickerJumpShortcutHint(modelRows.Count);
            var favorite = IsFavorite(provider, model);
            var showBadge = availableProviders.Count(instance => instance.Driver == provider.Driver) > 1;
            var displayName = PickerDisplayName(provider, model);
            var sourceLabel = provider.Driver == ProviderDriverKind.OpenCode &&
                ambiguousOpenCodeNames.Contains((provider.InstanceId, displayName)) &&
                model.SubProvider is { Length: > 0 } source && PlainModelName(source) ? source.Trim() : "";
            var previous = modelRows.Count < PickerModels.Count ? PickerModels[modelRows.Count] : null;
            var row = previous is { IsSelectable: true } && previous.Provider == provider && previous.Model == model &&
                previous.DisplayName == displayName && previous.SearchSourceLabel == sourceLabel &&
                previous.Shortcut == shortcut && previous.IsFavorite == favorite && previous.ShowProviderBadge == showBadge
                ? previous
                : new PickerModel(provider, model, shortcut, selected, favorite)
                    { ShowProviderBadge = showBadge, DisplayName = displayName, SearchSourceLabel = sourceLabel };
            // Update the checkmark and selected style without replacing a clickable row.
            row.IsSelected = selected;
            modelRows.Add(row);
            pickerRows.Add(new(row, PickerListEntry.ModelKey(row)));
        }

        void AddSection(string key, string label, (ProviderInstanceInfo Provider, ModelDescriptor Model, bool Selectable)[] entries)
        {
            var containsSelected = entries.Any(item =>
                item.Provider.InstanceId == SelectedProvider?.InstanceId && item.Model.Id == SelectedModel?.Id);
            var expanded = _expandedPickerSections.Contains(key) || !_collapsedPickerSections.Contains(key) && containsSelected;
            pickerRows.Add(new(null, key, label, expanded));
            if (expanded)
                foreach (var (provider, model, selectable) in entries) AddModel(provider, model, selectable);
        }
        PickerEmptyMessage = term.Length > 0 ? UiText.T("没有匹配的模型")
            : browsing is not null && !HasUsablePickerModels(browsing) ? Settings.PickerStatus(browsing.InstanceId)
            : Providers.Count == 0 ? UiText.T("尚未添加智能体提供方") : UiText.T("暂无收藏模型");
        OnPropertyChanged(nameof(CanOpenPickerProviderSetup));
        OnPropertyChanged(nameof(ShowPickerSetupWithModels));
        OnPropertyChanged(nameof(PickerEffortEmptyMessage));
        OnPropertyChanged(nameof(HasEffortLevels));
        OnPropertyChanged(nameof(HasNoPickerEffort));
        OnPropertyChanged(nameof(PickerEffortModelLabel));
        OnPropertyChanged(nameof(ActiveModelTriggerLabel));

        RefreshClaudeWorkspaceEffortScope();
        var effortRows = new List<PickerEffort>();
        if (!AreSelectedModelOptionsUnknown && SelectedModel is { EffortLevels.Count: > 0 } selectedModel)
        {
            foreach (var effort in selectedModel.EffortLevels.Where(effort => !string.IsNullOrWhiteSpace(effort)).Distinct(StringComparer.Ordinal))
            {
                var option = selectedModel.EffortOptions?.FirstOrDefault(option => option.Id == effort);
                effortRows.Add(new PickerEffort(effort, effort == SelectedEffort,
                    option?.Label is { Length: > 0 } label ? label : null,
                    option?.Description is { Length: > 0 } detail ? detail : null,
                    effort == selectedModel.DefaultEffort));
            }
        }
        else if (!AreSelectedModelOptionsUnknown && SelectedModel?.SupportsThinkingToggle == true)
        {
            effortRows.Add(new PickerEffort("on", _selectedThinking != false, UiText.T("启用")));
            effortRows.Add(new PickerEffort("off", _selectedThinking == false, UiText.T("停用")));
        }
        SyncVisibleRows(PickerEfforts, effortRows);
        RefreshPickerReasoningBars();
        RefreshPickerContext();
        RefreshPickerSpeeds();
        RefreshPickerUpdateNotices(availableProviders, browsing, term);
    }

    internal void TogglePickerSection(PickerListEntry item)
    {
        if (!item.IsSection) return;
        if (item.Expanded)
        {
            _expandedPickerSections.Remove(item.Key);
            _collapsedPickerSections.Add(item.Key);
        }
        else
        {
            _collapsedPickerSections.Remove(item.Key);
            _expandedPickerSections.Add(item.Key);
        }
        RefreshPicker();
    }

    private static ModelDescriptor? FindPickerModel(ProviderInstanceInfo? provider, string id) =>
        ProviderModelAliasLookup.Resolve(provider, id);

    private bool IsFavorite(ProviderInstanceInfo provider, ModelDescriptor model) =>
        ModelFavoriteCatalog.IsFavorite(_favorites, provider, model);

    private bool HasUsablePickerModels(ProviderInstanceInfo provider) => provider.Models.Any(model => !IsProviderModelHidden(provider.InstanceId, model.Id)) &&
        (IsStaticPreview || provider.IsAvailable && (provider.IsAuthenticated || Settings.PickerCatalogHasUnverifiedLogin(provider.InstanceId)));

    private void RefreshPickerSpeeds()
    {
        var speedRows = new List<PickerSpeed>();
        if (!AreSelectedModelOptionsUnknown && SelectedModel?.ServiceTiers is { Count: > 0 } tiers)
        {
            var defaultId = SelectedModel.DefaultServiceTier ?? "default";
            var choices = SelectedModel.Driver == ProviderDriverKind.Codex && !tiers.Any(tier => tier.Id == defaultId)
                ? [new ModelServiceTier(defaultId, "Standard"), .. tiers] : tiers;
            foreach (var tier in choices)
                speedRows.Add(new PickerSpeed(tier, tier.Id == (_selectedServiceTier ?? defaultId)));
        }
        SyncVisibleRows(PickerSpeeds, speedRows);
        ResponseSpeed = PickerSpeeds.FirstOrDefault(speed => speed.IsSelected)?.Label ?? "Standard";
        OnPropertyChanged(nameof(HasPickerSpeeds));
    }

    [RelayCommand]
    private void SelectSpeed(PickerSpeed speed)
    {
        if (!PickerSpeeds.Contains(speed) || SelectedProvider is null || !IsPickerProviderAllowed(SelectedProvider)) return;
        _speedBySelection[SpeedKey] = _selectedServiceTier = speed.Tier.Id == "default" ? null : speed.Tier.Id;
        ResponseSpeed = speed.Label;
        RefreshPickerSpeeds();
        ApplyPickerSelection();
    }

    [RelayCommand]
    private void ToggleUltracode()
    {
        if (SelectedModel?.SupportsUltracode != true || SelectedProvider is null || !IsPickerProviderAllowed(SelectedProvider)) return;
        SelectedUltracode = SelectedUltracode != true;
        ApplyPickerSelection();
    }

    [RelayCommand]
    private void ToggleModelPicker() => IsModelPickerOpen = !IsModelPickerOpen;

    [RelayCommand]
    private void SelectProvider(PickerProvider provider)
    {
        if (provider.Provider is { } instance && !IsPickerProviderAllowed(instance)) return;
        _pickerProviderId = provider.Provider?.InstanceId ?? "";
        if (ModelSearch.Length > 0) ModelSearch = "";
        else RefreshPicker();
    }

    [RelayCommand]
    private void ToggleFavorite(PickerModel item)
    {
        if (!item.IsSelectable) return;
        var current = ProvidersForProject(CurrentProject).FirstOrDefault(provider =>
            provider.InstanceId == item.Provider.InstanceId && provider.Driver == item.Provider.Driver);
        if (current is null || !IsPickerProviderAllowed(current) || !HasUsablePickerModels(current) ||
            !current.Models.Any(model => model.Id == item.Model.Id)) return;
        var favorite = new ModelFavorite(current.InstanceId, item.Model.Id);
        var enabled = !item.IsFavorite;
        try
        {
            if (PersistentEngine is { } store)
            {
                var committed = store.SetModelFavorite(favorite, enabled, InitialFavorites);
                _favorites.Clear();
                _favorites.UnionWith(committed);
            }
            else if (enabled) _favorites.Add(favorite);
            else _favorites.Remove(favorite);
        }
        catch (Exception error) when (error is DbException or IOException)
        {
            Trace.TraceWarning("Could not save local model favorites: {0}", error.GetType().Name);
        }
        RefreshPicker();
    }

    [RelayCommand]
    private void SelectModel(PickerModel item) => PickModel(item, additive: false);

    internal void PickModel(PickerModel item, bool additive)
    {
        if (!item.IsSelectable) return;
        var current = ProvidersForProject(CurrentProject).FirstOrDefault(provider => provider.InstanceId == item.Provider.InstanceId);
        var model = current?.Models.FirstOrDefault(model => model.Id == item.Model.Id);
        if (current is null || !IsPickerProviderAllowed(current) || !HasUsablePickerModels(current) || model is null || IsProviderModelHidden(current.InstanceId, model.Id)) return;

        if (additive)
        {
            _pendingProjectModelSeed = null;
            if (!IsMultiModel)
            {
                IsMultiModel = true;
                if (SelectedProvider is { } provider && SelectedModel is { } selected)
                    _parallelModels.Add(new(provider, selected, "", true, IsFavorite(provider, selected)));
            }
            var index = _parallelModels.FindIndex(candidate => candidate.Provider.InstanceId == current.InstanceId && candidate.Model.Id == model.Id);
            if (index >= 0) _parallelModels.RemoveAt(index);
            else _parallelModels.Add(item);
            if (_parallelModels.Count == 0) IsMultiModel = false;
            RefreshPicker();
            return;
        }

        if (IsMultiModel) IsMultiModel = false;
        var sameModel = SelectedProvider?.InstanceId == current.InstanceId && SelectedModel?.Id == model.Id;
        var directory = ComposerDirectory(ActiveThread);
        var catalogModel = _pickerModelOptions.GetValueOrDefault((current, model.Id, directory)) ?? model;
        SetModel(current, catalogModel, sameModel ? SelectedEffort : catalogModel.DefaultEffort,
            sameModel ? _selectedServiceTier : null, sameModel ? _selectedThinking : null, sameModel ? SelectedUltracode : null,
            contextWindow: sameModel ? _selectedContextWindow : null);
        ApplyPickerSelection();
        RequestPickerModelOptions(current, model);
        PickerModelCommitted?.Invoke(HasEffortLevels);
    }

    private void RequestPickerModelOptions(ProviderInstanceInfo provider, ModelDescriptor model)
    {
        if (IsStaticPreview || !IsModelPickerOpen || !ComposerModelOptionPolicy.RequiresLiveOptions(provider.Driver)) return;
        var directory = ComposerDirectory(ActiveThread);
        if (!_pickerModelOptions.ContainsKey((provider, model.Id, directory)))
            _ = RefreshPickerModelOptionsAsync(provider, model, directory);
    }

    private async Task RefreshPickerModelOptionsAsync(ProviderInstanceInfo provider, ModelDescriptor model, string directory)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _modelOptionsRequest?.Cancel();
        _modelOptionsRequest = request;
        IsLoadingPickerModelOptions = true;
        try
        {
            ProviderDevice? device = null;
            var optionsProvider = provider;
            if (provider is { Driver: ProviderDriverKind.AcpRegistry, Configuration: { AcpV2Preview: true, RemoteHost.Length: > 0 } config })
            {
                // A local project with a remote provider must not be mistaken for its remote checkout.
                if (CurrentProject?.Configuration.RemoteHost != config.RemoteHost) return;
                device = Settings.ProviderDevices.SingleOrDefault(item => item.Host == config.RemoteHost);
                if (device is null) return;
                optionsProvider = provider with { Configuration = config with { RemoteWorkingDirectory = directory } };
            }
            var updated = await Task.Run(() => _providerSetup.ReadAcpModelOptionsAsync(optionsProvider, model, directory,
                _providerSecrets.Read(optionsProvider.InstanceId), request.Token, device), request.Token);
            if (request.IsCancellationRequested || updated is null || CurrentSelection() is not { } selection ||
                SelectedProvider != provider || selection.ModelId != model.Id || ComposerDirectory(ActiveThread) != directory ||
                device is not null && (CurrentProject?.Configuration.RemoteHost != device.Host ||
                    !Settings.ProviderDevices.Any(item => ReferenceEquals(item, device)))) return;
            _pickerModelOptions[(provider, model.Id, directory)] = updated;
            if (ActiveThread is { } thread && ResolveComposerPickerSelection(thread) is { } saved &&
                saved.Driver == selection.Driver && saved.InstanceId == selection.InstanceId && saved.ModelId == selection.ModelId)
                selection = saved;
            SetModel(provider, updated, selection.Effort, selection.ServiceTier, selection.Thinking, selection.Ultracode, restoreTier: true, contextWindow: selection.ContextWindow);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Trace.TraceInformation("Could not read model options: {0}", error.Message);
        }
        finally
        {
            if (_modelOptionsRequest == request)
            {
                _modelOptionsRequest = null;
                IsLoadingPickerModelOptions = false;
            }
        }
    }

    [RelayCommand]
    private void SelectEffort(PickerEffort effort)
    {
        if (SelectedProvider is null || !IsPickerProviderAllowed(SelectedProvider) || !PickerEfforts.Contains(effort)) return;
        if (SelectedModel is { EffortLevels.Count: 0, SupportsThinkingToggle: true }) _selectedThinking = effort.Value == "on";
        else if (SelectedModel?.EffortLevels.Contains(effort.Value) == true) SelectedEffort = effort.Value;
        else return;
        RefreshPicker();
        ApplyPickerSelection();
    }

    private void ApplyPickerSelection()
    {
        _pendingProjectModelSeed = null;
        if (ActiveThread is { } thread && CurrentSelection() is { } selection)
            QueuePickerSelection(thread, selection);
        RefreshPendingHandoffPresentation();
    }

    private bool AreModelOptionsUnknown(ProviderInstanceInfo provider, ModelDescriptor model) =>
        !IsStaticPreview && ComposerModelOptionPolicy.OptionsUnknown(provider.Driver,
            _pickerModelOptions.ContainsKey((provider, model.Id, ComposerDirectory(ActiveThread))));

    private bool AreSelectedModelOptionsUnknown => SelectedProvider is { } provider && SelectedModel is { } model &&
        AreModelOptionsUnknown(provider, model);

    private ModelSelection? CurrentSelection()
    {
        if (SelectedProvider is not { } provider || SelectedModel is not { } model ||
            !IsPickerProviderAllowed(provider) || !HasUsablePickerModels(provider) || IsProviderModelHidden(provider.InstanceId, model.Id)) return null;
        var selection = ComposerModelOptionPolicy.ValidateCatalogSelection(
            new(provider.InstanceId, provider.Driver, model.Id, SelectedEffort, _selectedServiceTier, _selectedThinking,
                SelectedUltracode, _selectedContextWindow), model, restore: false);
        return selection is null ? null : ComposerModelOptionPolicy.ForDispatch(selection, AreSelectedModelOptionsUnknown);
    }

    [RelayCommand]
    private void SelectRuntimeMode(string modeName)
    {
        if (Enum.TryParse<RuntimeMode>(modeName, out var mode))
        {
            if ((mode is RuntimeMode.ApprovalRequired or RuntimeMode.AutoAcceptEdits) && !CanSelectApprovalMode ||
                mode == RuntimeMode.Auto && !CanSelectAutoMode) return;
            if (ActiveThread is null) _draftRuntimeModeChosen = true;
            ActiveRuntimeMode = mode;
        }
    }

    public void PreviewRuntimeMode(string? modeName) =>
        HoveredRuntimeMode = IsPermissionsPopoverOpen && Enum.TryParse<RuntimeMode>(modeName, out var mode) ? mode : null;

    internal async Task AddComposerAttachmentAsync(string? context, ComposerAttachment attachment,
        CancellationToken cancellationToken = default)
    {
        var temporaryImport = attachment;
        var temporaryRetained = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var project = Projects.FirstOrDefault(project => !project.IsArchived && ProjectDraftKey(project.Id) == context);
            var snapshotFailed = false;
            if (context is not null && PersistentEngine is { } store &&
                (project is not null || Threads.Any(thread => thread.ThreadId == context)))
            {
                try
                {
                    var token = cancellationToken.CanBeCanceled ? cancellationToken : _hostLifetime.Token;
                    attachment = await Task.Run(() => attachment.SnapshotForQueueAsync(store.QueuedFiles, token), token);
                }
                catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // Keep a usable temporary attachment if durable storage is unavailable.
                    snapshotFailed = true;
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (_hostLifetime.IsCancellationRequested) return;

            if (context != ComposerContextId)
            {
                if (context is not null && (Threads.Any(thread => thread.ThreadId == context) ||
                    project is { IsArchived: false } && Projects.Contains(project)))
                {
                    var draft = _draftAttachments.GetValueOrDefault(context) ?? [];
                    if (draft.Length < ComposerAttachment.MaxCount && !draft.Any(attachment.Matches) && !ExceedsImageBudget(draft, attachment))
                    {
                        temporaryRetained = ReferenceEquals(temporaryImport, attachment);
                        _draftAttachments[context] = [.. draft, attachment];
                        SaveBackgroundDraftAttachment(context, project, attachment);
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
            temporaryRetained = ReferenceEquals(temporaryImport, attachment);
            Attachments.Add(attachment);
            if (snapshotFailed) AttachmentFeedback = UiText.T("附件仅保留在当前运行期间，未能保存到本机草稿。");
        }
        finally
        {
            if (!temporaryRetained) temporaryImport.DiscardTemporaryImport();
        }
    }

    private static bool ExceedsImageBudget(IEnumerable<ComposerAttachment> current, ComposerAttachment added) =>
        added.IsImage && current.Where(item => item.IsImage).Sum(item => item.SizeBytes) + added.SizeBytes > ComposerAttachment.MaxTotalImageBytes;

    [RelayCommand]
    private void RemoveAttachment(ComposerAttachment attachment)
    {
        Attachments.Remove(attachment);
        AttachmentFeedback = "";
    }

    private string? ValidateAttachments(IReadOnlyList<ComposerAttachment> files, ModelSelection selection, bool prepared = false)
    {
        if (!prepared && InspectAttachmentFeedback(files, forSend: true) is { } snapshotFeedback)
            return snapshotFeedback;
        if (files.Count == 0 || IsStaticPreview) return null;
        var provider = Providers.FirstOrDefault(item => item.InstanceId == selection.InstanceId && item.Driver == selection.Driver);
        var remote = provider?.Configuration?.RemoteHost is { Length: > 0 };
        var streamsImages = selection.Driver is ProviderDriverKind.Claude or ProviderDriverKind.Antigravity or ProviderDriverKind.AcpRegistry or ProviderDriverKind.OpenCode;
        if (remote && (!streamsImages || files.Any(file => !file.IsImage) ||
            selection.Driver == ProviderDriverKind.AcpRegistry && provider?.Configuration?.AcpV2Preview == true))
            return UiText.T("此 SSH 提供方无法接收这些本地附件。");
        if (!files.Any(file => file.IsImage)) return null;
        if (FindPickerModel(provider, selection.ModelId)?.SupportsImageInput == false)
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
        ? _parallelModels.Select(item => item.Provider.InstanceId == selection.InstanceId && item.Model.Id == selection.ModelId
            ? selection : ComposerModelOptionPolicy.ForDispatch(
                new ModelSelection(item.Provider.InstanceId, item.Provider.Driver, item.Model.Id, item.Model.DefaultEffort),
                AreModelOptionsUnknown(item.Provider, item.Model))).ToArray()
        : [selection];

    internal event Action? ComposerDispatchAccepted;

    internal bool CanSendPlainProjectDraftInBackground => !Settings.HasConfiguredComposerBackgroundRemap &&
        Settings.ReadComposerPreferences().SendShortcut == ComposerSendShortcut.ModifierAlways &&
        CanSendRemappedProjectDraftInBackground;

    internal bool CanSendRemappedProjectDraftInBackground =>
        !IsStaticPreview && !IsScheduledWorker && PersistentEngine is not null && ActiveThread is null &&
        DraftProject is { IsRemote: false, IsArchived: false } &&
        Attachments.Count == 0 && ReplyDraft is null && !HasFreshComposerContext &&
        !string.IsNullOrWhiteSpace(ComposerText) && !ComposerText.TrimStart().StartsWith('/') &&
        !ComposerTriggerDetection.TryParseSideChat(ComposerText, out _);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SendPrompt(string? action) => SendPromptCore(action);

    private async Task SendPromptCore(string? action, CitationCommentDraft? citation = null,
        Action? onCitationAccepted = null)
    {
        var queueOnly = action == ConfirmedQueueOnlyAction;
        var confirmedQueueOwner = queueOnly ? ConfirmedQueueOnlyOwner() : null;
        if (queueOnly && (confirmedQueueOwner is null || citation is not null)) return;
        if (citation is not null && !CanDispatchOwnedCitationDraft(citation, ownDispatch: false)) return;
        // Only the normal, explicit send route can lift a pending Stop's
        // queue hold. An explicit steer or alternate shortcut cannot.
        var stoppedOwner = action is null && CanQueueOrdinarySendWhileStopping && ActiveThread is { } stopping
            ? ComposerStopOwner(stopping.ThreadId) : null;
        if (!CanWriteMainConversation || ShouldSuppressComposerSendAfterStop ||
            IsActiveThreadStopping && stoppedOwner is null || _creatingThread ||
            IsSavingCurrentComposerQueue || ComposerImportInProgress()) return;
        if (HasProviderQuestion)
        {
            AttachmentFeedback = UiText.T("请在问题卡片中回答，普通草稿不会发送。");
            return;
        }
        var background = action is "background" or "background-remapped";
        var backgroundRemap = action == "background-remapped" ? Settings.CurrentComposerBackgroundRemap : null;
        if (background && (action == "background-remapped"
            ? backgroundRemap is null || !CanSendRemappedProjectDraftInBackground
            : !CanSendPlainProjectDraftInBackground)) return;
        var originalText = ComposerText;
        if (ComposerSlashCommands.TryParseLeading(originalText.TrimStart(), out var excluded) &&
            excluded.Name.Equals("feedback", StringComparison.OrdinalIgnoreCase))
        {
            AttachmentFeedback = UiText.T("此命令不可用，草稿已保留。");
            return;
        }
        if (ComposerTriggerDetection.TryParseSideChat(originalText, out var sidePrompt))
        {
            if (stoppedOwner is null)
            {
                // Static preview keeps its inert draft-only demonstration.
                if (PersistentEngine is null) TryPrepareSideChatComposer(originalText);
                else await SendLocalSideChatAsync(originalText, sidePrompt);
            }
            return; // An explicit side prompt must never fall through to the main thread.
        }
        var prompt = ComposerSlashCommands.TextForSubmission(originalText);
        if (PendingAction is { IsQuestion: true } question)
        {
            var owned = ActiveThread is { } owner && _pendingActions.TryGetValue(owner.ThreadId, out var activeQuestion) &&
                ReferenceEquals(question, activeQuestion);
            var answer = question.Answer ?? prompt;
            if (Attachments.Count != 0 || ReplyDraft is not null)
            {
                AttachmentFeedback = UiText.T("请单独回答当前问题，不带附件或引用。");
                return;
            }
            if (!ComposerSubmissionValidator.ValidateQuestion(owned, answer).CanDispatch) return;
            var usedDraftText = question.Answer is null;
            question.Answer = answer;
            question.SubmitAnswerCommand.Execute(null);
            ComposerDispatchAccepted?.Invoke();
            if (usedDraftText && ComposerText == originalText) ComposerText = "";
            DismissComposerSuggestions();
            return;
        }
        if (SelectedProvider is { Driver: ProviderDriverKind.AcpRegistry, Configuration.AcpV2Preview: true } &&
            prompt.AsSpan().Trim().SequenceEqual("/compact".AsSpan()))
        {
            await SendNativeAcpCompactAsync(action, originalText);
            return;
        }
        if (TryHandleFreshComposerCommand(prompt) || TryHandleUsageLimitsCommand(prompt)) return;
        if (stoppedOwner is null && Attachments.Count == 0 && ReplyDraft is null && prompt.Trim().Equals("/model", StringComparison.OrdinalIgnoreCase))
        {
            ComposerDispatchAccepted?.Invoke();
            ComposerText = "";
            DismissComposerSuggestions();
            IsModelPickerOpen = true;
            return;
        }
        if (prompt.Length == 0 && Attachments.Count == 0) return;
        if (ActiveThread is null && ComposerWorktreeOptions?.WorktreeBlocked == true) return;
        using var operation = TryBeginComposerQueueOperation();
        if (operation is null) return;
        // Keep the originating run's token even if teardown removes it from
        // the live map while we are awaiting local attachment preparation.
        var originatingContext = ComposerContextId;
        var originatingVisit = _composerDraftVisit;
        var originatingThread = ActiveThread?.ThreadId;
        var originatedDuringRun = IsActiveThreadRunning;
        var originatingRun = originatingThread is null ? null :
            _liveRuns.GetValueOrDefault(originatingThread) ?? _simulatedRuns.GetValueOrDefault(originatingThread);
        var followUpStop = originatingRun?.Token ?? CancellationToken.None;
        if (StoppedFollowUp()) return;
        if (_unavailablePickerModel is not null)
        {
            AttachmentFeedback = UiText.T(UnavailablePickerDraftFeedback);
            return;
        }
        if (CurrentProject is { } activeProject && SelectedProvider is { } requested &&
            IsProjectProviderDisabled(activeProject.Id, requested.InstanceId))
        {
            AttachmentFeedback = ProjectProviderDisabledFeedback(requested.InstanceId);
            return;
        }
        if (SelectedProvider is { } chosen && !IsPickerProviderAllowed(chosen))
        {
            ShowProviderLockFeedback();
            return;
        }
        if (CurrentSelection() is not { } selection) return;
        var validation = ComposerSubmissionValidator.ValidateProviderTurn(prompt, ReplyDraft);
        if (!validation.CanDispatch)
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo(UiText.IsEnglish ? "en-US" : "zh-CN");
            var limit = ComposerSubmissionValidator.ProviderTurnLimit.ToString("N0", culture);
            AttachmentFeedback = validation.ExcessCharacters == 1
                ? TimelineWorkText.Format("提示词超出 1 个字符（上限 {0}）。请缩短或分开发送。", limit)
                : TimelineWorkText.Format("提示词超出 {0} 个字符（上限 {1}）。请缩短或分开发送。",
                    validation.ExcessCharacters.ToString("N0", culture), limit);
            return;
        }
        var goal = selection.Driver == ProviderDriverKind.Codex ? CodexGoalCommand.Parse(prompt) : null;
        if (goal is not null && !CanUseCodexGoal)
        {
            AttachmentFeedback = UiText.T("请在空闲的本机 Codex 会话中单独使用 /goal。");
            return;
        }
        if (SnapshotComposer(prompt, selection) is not { } baseSubmission) return;
        // Citation modal, alternate action, first project draft and
        // originating live/Stop route keep their existing layout semantics.
        // Only this exact existing ordinary direct send may capture the
        // transient follow-up viewport origin (not dispatch authority).
        var submission = PrepareDirectComposerViewportSubmission(baseSubmission, goal,
            ordinaryDirect: action is null && citation is null && originatingThread is not null &&
                originatingRun is null && !originatedDuringRun && stoppedOwner is null);
        if (!ValidateExpandedTerminalDraftSubmission(prompt, submission)) return;
        var selections = IsActiveThreadRunning || stoppedOwner is not null ? [selection] : ComposerSelections(selection);
        if (citation is not null && (selections.Count != 1 || submission.Actions.Count != 0)) return;
        if (CurrentProject is { } policyProject &&
            selections.FirstOrDefault(target => IsProjectProviderDisabled(policyProject.Id, target.InstanceId)) is { } denied)
        {
            AttachmentFeedback = ProjectProviderDisabledFeedback(denied.InstanceId);
            return;
        }
        if (selections.Any(target => !IsPickerProviderAllowed(target.InstanceId, target.Driver)))
        {
            ShowProviderLockFeedback();
            return;
        }
        foreach (var target in selections)
            if (ValidateAttachments(submission.Attachments, target) is { } feedback)
            {
                AttachmentFeedback = feedback;
                return;
            }

        if (submission.Attachments.Any(file => file.QueueSnapshot is not null))
        {
            if (!await VerifyComposerAttachmentsBeforeSendAsync(submission, operation.Token) || StoppedFollowUp() || ComposerImportInProgress()) return;
            if (!DraftStillOwned() || CurrentSelection() != selection ||
                !(IsActiveThreadRunning || stoppedOwner is not null ? [selection] : ComposerSelections(selection)).SequenceEqual(selections))
            {
                if (ComposerContextId == originatingContext && _composerDraftVisit == originatingVisit)
                    AttachmentFeedback = UiText.T("验证附件时输入有改动，请再发送一次。");
                return;
            }
        }

        if (!ProjectStillAllowsSubmission(ActiveThread?.ProjectId ?? CurrentProject?.Id)) return;
        using var sidebarPromotion = ActiveThread is null ? new SidebarDraftPromotion(this) : null;
        ProjectComposerDraftSnapshot? starterDraft = null;
        if (ActiveThread is null)
        {
            if (DraftProject is not { IsArchived: false } project || !Projects.Contains(project))
            {
                OpenAddProject();
                return;
            }
            // The inline warning explains the unavailable worktree. Never promote
            // or silently send a draft in a different workspace.
            if (ComposerWorktreeOptions?.WorktreeBlocked == true) return;
            starterDraft = CaptureProjectComposerDraft(project);
            if (!CanDispatchCenteredDraftWorkspace(project)) return;
            if (background)
            {
                if (starterDraft is not { Revision: not null } captured || selections.Count != 1 ||
                    submission.Actions.Count != 0) return;
                await SendPlainProjectDraftInBackgroundAsync(project, captured, selection, submission, originatingVisit, backgroundRemap);
                return;
            }
            sidebarPromotion?.Begin(starterDraft);
            if (await CreateProjectThreadFromComposerAsync(project, selection, submission, starterDraft) is not { } result)
                return;
            var (created, prepared) = result;
            submission = prepared;
            if (!ProjectStillAllowsSubmission(created.ProjectId)) return;
            if (ActiveThread?.ThreadId != created.ThreadId)
            {
                SendPreviewTurn(submission, selections, target: created);
                ConsumeProjectComposerDraft(starterDraft, submission);
                return;
            }
        }

        if (StoppedFollowUp() || !ValidateComposerReplyForSend(ActiveThread?.ThreadId, submission.ReplyTo)) return;
        if (submission.FreshContextRequested != HasFreshComposerContext || HasFreshComposerContext && !CanArmFreshComposerContext)
        {
            AttachmentFeedback = UiText.T("新上下文等待当前轮次结束，请稍后发送或取消。");
            return;
        }
        var mode = action switch
        {
            "queue" or ConfirmedQueueOnlyAction => ComposerFollowUp.Queue,
            "steer" => ComposerFollowUp.Steer,
            _ => Settings.ReadComposerPreferences().FollowUp
        };
        if (stoppedOwner is null && originatingThread is not null && _nativeFollowUps.GetValueOrDefault(originatingThread) is { } liveOwner &&
            (liveOwner.AwaitingReceipt || liveOwner.UncertainText == submission.Text))
        {
            if (DraftStillOwned()) AttachmentFeedback = UiText.T(liveOwner.AwaitingReceipt
                ? "正在确认原生引导…" : "上次引导结果未知，未重复发送。");
            return;
        }
        var piLiveCompact = selection.Driver == ProviderDriverKind.Pi &&
            ProviderSetup.TryParsePiCompact(submission.Text, out _);
        if (!submission.FreshContextRequested && stoppedOwner is null && (originatedDuringRun || originatingRun is not null) &&
            (mode == ComposerFollowUp.Steer && prompt.Trim() != "/compact" || piLiveCompact))
        {
            if (CanSteer && await TryDispatchSteerAsync(submission, selection, DraftStillOwned)) return;
            if (DraftStillOwned())
                AttachmentFeedback = UiText.T(piLiveCompact ? "当前无法在原 Pi 轮次压缩上下文，草稿已保留。"
                    : "当前不能引导，草稿已保留。可选择排队。");
            return;
        }
        if (!DraftStillOwned() && originatingThread is not null) return;
        if (citation is not null && !CanDispatchOwnedCitationDraft(citation, ownDispatch: true)) return;

        var wasQueued = false;
        if (ActiveThread is { } running && (IsRunning(running) || stoppedOwner is not null))
        {
            var threadId = running.ThreadId;
            if (await SnapshotQueueSubmissionAsync(threadId, submission, operation.Token) is not { } saved || StoppedFollowUp()) return;
            if (!DraftStillOwned() || CurrentSelection() != selection || saved.FreshContextRequested != HasFreshComposerContext)
            {
                if (ComposerContextId == originatingContext && _composerDraftVisit == originatingVisit)
                    AttachmentFeedback = UiText.T("准备排队消息时输入有改动，请再发送一次。");
                return;
            }
            if (!TryEnqueueComposerPrompt(threadId, new QueuedPrompt(Guid.NewGuid(), selection, saved), promote: false)) return;
            if (saved.FreshContextRequested) ConsumeFreshComposerContext(threadId);
            wasQueued = true;
            if (stoppedOwner is not null && ReferenceEquals(ComposerStopOwner(threadId), stoppedOwner))
                _resumeQueueAfterStop[threadId] = stoppedOwner;
            // The original turn can finish while a large attachment is copied.
            if (ActiveThread is { } current && current.ThreadId == threadId && !IsRunning(current))
                TryRunNextQueuedPrompt(threadId);
        }
        else
        {
            if (queueOnly || !ProjectStillAllowsSubmission(ActiveThread?.ProjectId ?? CurrentProject?.Id) || !CommitSelection()) return;
            if (citation is not null && !TryConsumeOwnedCitationDraft(citation)) return;
            if (ActiveThread is { } thread && submission.FreshContextRequested)
                ConsumeFreshComposerContext(thread.ThreadId);
            if (action is null && selections.Count == 1 && selections[0].Driver == ProviderDriverKind.Claude &&
                ActiveThread is not null && !submission.FreshContextRequested)
                submission = submission with { AuthorizesClaudeTitleSync = true };
            if (action is null && selections.Count == 1 && selections[0].Driver == ProviderDriverKind.AcpRegistry &&
                originatingThread is not null && ActiveThread?.ThreadId == originatingThread && !originatedDuringRun &&
                originatingRun is null && !submission.FreshContextRequested && !IsScheduledWorker &&
                submission.Attachments.Count == 0 && submission.ReplyTo is null && submission.Actions.Count == 0 &&
                !submission.Text.TrimStart().StartsWith('/') &&
                SelectedProvider is { Configuration.AcpV2Preview: true, Configuration.RemoteHost.Length: 0 })
                submission = submission with { AcpBusyRetryIntent = new(originatingThread, originatingVisit, selections[0]) };
            SendPreviewTurn(submission, selections);
        }
        DismissComposerUsage();
        ComposerDispatchAccepted?.Invoke();
        ClearComposer(persistDraft: citation is null);
        if (citation is not null && ReferenceEquals(_citationComment, citation))
        {
            CancelCitationComment();
            onCitationAccepted?.Invoke();
        }
        if (wasQueued) AttachmentFeedback = UiText.T("本条已排队，未打断当前回复。");
        ConsumeProjectComposerDraft(starterDraft, submission);

        bool ProjectStillAllowsSubmission(string? projectId)
        {
            if (projectId is null || selections.FirstOrDefault(candidate =>
                IsProjectProviderDisabled(projectId, candidate.InstanceId)) is not { } deny) return true;
            if (DraftStillOwned()) AttachmentFeedback = ProjectProviderDisabledFeedback(deny.InstanceId);
            return false;
        }

        bool DraftStillOwned() => ComposerDraftOwnership.IsUnchanged(originatingContext, ComposerContextId,
            originatingVisit, _composerDraftVisit, originalText, ComposerText, submission.ReplyTo, ReplyDraft,
            submission.Attachments, Attachments);

        bool StoppedFollowUp()
        {
            if (confirmedQueueOwner is { } captured &&
                (ConfirmedQueueOnlyOwner() is not { } current || captured.ThreadId != current.ThreadId ||
                    !ReferenceEquals(captured.Run, current.Run) ||
                    !ReferenceEquals(captured.Execution, current.Execution) ||
                    !ReferenceEquals(captured.Compact, current.Compact)))
                return true;
            if (stoppedOwner is not null)
            {
                // The acknowledged Stop may finish while local files are
                // copied. We may still queue, but not across a newer run.
                var owner = originatingThread is null ? null : ComposerStopOwner(originatingThread);
                if (owner is null || ReferenceEquals(owner, stoppedOwner)) return false;
            }
            else if (!followUpStop.IsCancellationRequested) return false;
            if (ActiveThread?.ThreadId == originatingThread)
                AttachmentFeedback = UiText.T("本轮已停止；后续草稿已保留，没有发送。");
            return true;
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task EditQueuedPrompt(QueuedPrompt prompt)
    {
        var index = QueuedPrompts.IndexOf(prompt);
        if (IsSavingCurrentComposerQueue || index < 0 || IsGuideReserved(prompt) || !prompt.CanEdit || ActiveThread is not { } thread || ComposerImportInProgress())
            return;
        if (!prompt.NeedsReview && !prompt.NeedsContentReview)
        {
            OpenQueuedPromptEditor(thread.ThreadId, prompt);
            return;
        }
        if (prompt.Submission.RequiredLocalCheckout is not null)
        {
            AttachmentFeedback = UiText.T("组内首条消息的检出目录和权限已锁定，不能移回普通草稿。");
            return;
        }
        // Retrieving an uncertain delivery is not permission to enqueue
        // (and later auto-send) the unrelated text already in the composer.
        if (prompt.NeedsReview && (!string.IsNullOrEmpty(ComposerText) || Attachments.Count > 0 || ReplyDraft is not null))
        {
            AttachmentFeedback = UiText.T("此消息发送结果未知。请先处理当前草稿，再取回核对。");
            return;
        }
        using var operation = TryBeginComposerQueueOperation();
        if (operation is null) return;
        var visit = _composerDraftVisit;
        QueuedPrompt? replacement = null;
        if (!string.IsNullOrWhiteSpace(ComposerText) || Attachments.Count > 0 || ReplyDraft is not null)
        {
            if (CurrentSelection() is not { } selection)
            {
                AttachmentFeedback = UiText.T("未选模型，原草稿未替换。");
                return;
            }
            var original = ComposerSlashCommands.TextForSubmission(ComposerText);
            if (SnapshotComposer(original, selection) is not { } baseSubmission) return;
            var submission = baseSubmission with { FreshContextRequested = HasFreshComposerContext };
            if (!ValidateExpandedTerminalDraftSubmission(original, submission)) return;
            if (await SnapshotQueueSubmissionAsync(thread.ThreadId, submission, operation.Token) is not { } saved ||
                saved.FreshContextRequested != HasFreshComposerContext) return;
            replacement = new QueuedPrompt(Guid.NewGuid(), selection, saved);
        }
        // The queue can be reordered or drain while copying. Refresh the index, and
        // apply no UI change if the selected item was dispatched or removed.
        index = QueuedPrompts.IndexOf(prompt);
        if (index < 0 || ActiveThread?.ThreadId != thread.ThreadId || visit != _composerDraftVisit || ComposerImportInProgress()) return;
        StoredComposerPrompt? restored = null;
        var store = PersistentEngine;
        if (prompt.Submission.ComposerQueueId is not null && store is not null)
        {
            var focused = ToStoredPrompt(thread.ThreadId, prompt);
            var savedReplacement = replacement is null ? null : ToStoredPrompt(thread.ThreadId, replacement);
            if (!SaveComposerQueueChange(() => store.MoveComposerPromptToDraft(focused, savedReplacement, out restored))) return;
            if (replacement is not null) replacement = MarkPersisted(replacement);
        }
        if (replacement is not null) QueuedPrompts[index] = replacement;
        else QueuedPrompts.RemoveAt(index);
        if (restored is { } captured && store is not null)
        {
            // The transaction already parked the current input (if any) and
            // saved the recovered draft. Do not overwrite it from a stale view.
            if (_pendingComposerTextDraft is { IsProject: false } pending && pending.Id == thread.ThreadId)
            {
                _pendingComposerTextDraft = null;
                _composerTextDraftTimer?.Stop();
            }
            _composerTextDraftRetries.Remove(thread.ThreadId);
            var reply = RestoreComposerReplyReference(thread, captured.ReplyTurnId);
            var files = (captured.Attachments ?? []).Select(file => ComposerAttachment.FromQueue(store.QueuedFiles, file)).ToArray();
            SetComposerDraftFields(captured.Text, reply, persist: false, files: files);
        }
        else SetComposerDraftFields(prompt.Text, prompt.Submission.ReplyTo, files: prompt.Submission.Attachments);
        if (replacement?.Submission.FreshContextRequested == true) ConsumeFreshComposerContext(thread.ThreadId);
        if (prompt.Submission.FreshContextRequested) ArmFreshComposerContext(thread.ThreadId, ComposerText);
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
        NotifyQueue();
    }

    [RelayCommand]
    private void CancelQueuedPrompt(QueuedPrompt prompt)
    {
        if (!QueuedPrompts.Contains(prompt) || IsGuideReserved(prompt)) return;
        if (prompt.Submission.ComposerQueueId is { } id && PersistentEngine is { } store && ActiveThread is { } thread)
        {
            var expected = ToStoredPrompt(thread.ThreadId, prompt) with { Id = id };
            if (expected.ReplyTurnId is null && prompt.SavedQueueReplyKey is { } savedReply)
                expected = expected with { ReplyTurnId = savedReply };
            if (!SaveComposerQueueChange(() => store.TryRemoveComposerPrompt(expected))) return;
        }
        if (prompt.Submission.ThreadDelivery is { } delivery)
            _threadMailbox.CancelIfQueued(delivery.RunId);
        QueuedPrompts.Remove(prompt);
        NotifyQueue();
    }

    // The stopped-thread FIFO footer reflects the same admission as the
    // command; provider/review feedback remains inside the explicit action.
    private bool CanRunQueuedPrompt() =>
        !IsSavingCurrentComposerQueue && !IsActiveThreadRunning && !IsActiveThreadSettling && !IsEditingQueuedPrompt &&
        ActiveThread is not null && QueuedPrompts.Count != 0;

    [RelayCommand(CanExecute = nameof(CanRunQueuedPrompt), AllowConcurrentExecutions = true)]
    private async Task RunQueuedPrompt()
    {
        if (!CanRunQueuedPrompt() || ActiveThread is not { } thread ||
            QueuedPrompts.FirstOrDefault() is not { } prompt) return;
        var visit = _composerDraftVisit;
        if (prompt.NeedsReview || prompt.NeedsContentReview)
        {
            AttachmentFeedback = UiText.T(prompt.NeedsReview ? "上次发送结果未知，请先检查内容再发送。" : "发送前需检查内容");
            return;
        }
        if (IsProjectProviderDisabled(thread.ProjectId, prompt.Selection.InstanceId))
        {
            AttachmentFeedback = ProjectProviderDisabledFeedback(prompt.Selection.InstanceId);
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
        using var operation = TryBeginComposerQueueOperation();
        if (operation is null) return;
        try
        {
            foreach (var file in prompt.Submission.Attachments)
                if (AttachmentSnapshotFeedback(await file.VerifySnapshotAsync(operation.Token), forSend: true) is { } snapshotFeedback)
                {
                    if (!operation.Token.IsCancellationRequested && ActiveThread?.ThreadId == thread.ThreadId &&
                        visit == _composerDraftVisit)
                        AttachmentFeedback = snapshotFeedback;
                    return;
                }
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested) { return; }
        if (!operation.Token.IsCancellationRequested && ActiveThread?.ThreadId == thread.ThreadId &&
            visit == _composerDraftVisit && !IsActiveThreadRunning &&
            !IsActiveThreadSettling && !IsEditingQueuedPrompt && QueuedPrompts.FirstOrDefault() == prompt)
            TryRunNextQueuedPrompt(thread.ThreadId, manualStart: true);
    }

    private void NotifyQueue()
    {
        OnPropertyChanged(nameof(QueuedPrompts));
        OnPropertyChanged(nameof(HasQueuedPrompts));
        RefreshQueuedPromptEditor();
    }

    private void ClearComposer(bool persistDraft = true)
    {
        CancelComposerMedia();
        ClearComposerDraftFields(persistDraft);
        AttachmentFeedback = "";
        DismissComposerSuggestions();
        IsRecordingVoice = false;
        IsModelPickerOpen = false;
    }

    private async Task SendPlainProjectDraftInBackgroundAsync(ProjectOption project, ProjectComposerDraftSnapshot draft,
        ModelSelection selection, ComposerSubmission submission, long visit, string? remappedChord)
    {
        if (PersistentEngine is not { } store || project.Id == ScratchProjectId) return;
        var options = ComposerWorktreeOptions;
        var localCheckout = options?.WorkspaceOverride;
        var location = project.Location;
        var mode = ActiveRuntimeMode;
        var interaction = _draftInteractionMode;
        // Never reinterpret a worktree/repository request as an ordinary local checkout.
        if (localCheckout == true || options?.BaseBranchOverride is not null ||
            options?.SelectedRepositories is not null || !Directory.Exists(location)) return;

        ThreadRecord? created;
        var prompt = new QueuedPrompt(Guid.NewGuid(), selection, submission);
        try
        {
            if (localCheckout is null && await ResolveMovedDraftWorkspaceAsync(project)) return;
            if (_hostLifetime.IsCancellationRequested || !ReferenceEquals(PersistentEngine, store) ||
                (remappedChord is null ? !CanSendPlainProjectDraftInBackground :
                    remappedChord != Settings.CurrentComposerBackgroundRemap || !CanSendRemappedProjectDraftInBackground) ||
                !ReferenceEquals(DraftProject, project) ||
                !Projects.Contains(project) || project.Location != location || ActiveRuntimeMode != mode ||
                _draftInteractionMode != interaction || !Directory.Exists(location) ||
                _composerDraftVisit != visit || ProjectDraftId != draft.Context || ComposerText != draft.Text ||
                CurrentSelection() != selection || !IsSameProjectComposerRevision(draft) ||
                !ReferenceEquals(ComposerWorktreeOptions, options) || options?.WorkspaceOverride != localCheckout ||
                options?.BaseBranchOverride is not null || options?.SelectedRepositories is not null ||
                ComposerWorktreeOptions?.WorktreeBlocked == true || IsProjectProviderDisabled(project.Id, selection.InstanceId) ||
                !IsPickerProviderAllowed(selection.InstanceId, selection.Driver)) return;
            created = store.TryCreateThreadAndQueuePlainProjectDraft(ToStoredPrompt("", prompt), project.Id,
                project.Name, TitleFromPrompt(submission.Text), draft.Text, draft.Revision!, mode, interaction);
            if (created is null) return;
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (_composerDraftVisit == visit && ProjectDraftId == draft.Context)
                AttachmentFeedback = UiText.T("无法保存队列更改，原内容未清空。");
            return;
        }

        // Do not publish a visible thread until the draft and receipt transaction commits.
        _queues.Add(created.ThreadId, [MarkPersisted(prompt)]);
        _drafts.Remove(draft.Context);
        _draftAttachments.Remove(draft.Context);
        _replyDrafts.Remove(draft.Context);
        RememberProjectComposerRevision(draft.ProjectId, null);
        SetComposerDraftFields("", null, persist: false);
        DismissComposerSuggestions();
        Threads.Insert(0, created);
        PersistThreadOrder();
        UpdateThreadRows();
        NotifyQueue();
        ComposerDispatchAccepted?.Invoke();
        TryRunNextQueuedPrompt(created.ThreadId);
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
