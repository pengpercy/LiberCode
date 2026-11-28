using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

internal static class ProviderPresentation
{
    public static string Glyph(ProviderDriverKind driver) => driver switch
    {
        ProviderDriverKind.Codex => "‹/›",
        ProviderDriverKind.Claude => "✳",
        ProviderDriverKind.Antigravity => "Λ",
        ProviderDriverKind.AcpRegistry => "R",
        _ => driver.ToString()[..1]
    };
}

public sealed record PickerProvider(ProviderInstanceInfo? Provider, string Label, string Glyph, bool IsSelected);
public sealed record PickerModel(ProviderInstanceInfo Provider, ModelDescriptor Model, string Shortcut, bool IsSelected);
public sealed record PickerEffort(string Label, bool IsSelected);
public sealed record QueuedPrompt(Guid Id, string Text, ModelSelection Selection, IReadOnlyList<string> Attachments);

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<string, ObservableCollection<QueuedPrompt>> _queues = [];
    private readonly List<PickerModel> _parallelModels = [];
    private readonly ObservableCollection<QueuedPrompt> _emptyQueue = [];

    public ObservableCollection<PickerProvider> PickerProviders { get; } = [];
    public ObservableCollection<PickerModel> PickerModels { get; } = [];
    public ObservableCollection<PickerEffort> PickerEfforts { get; } = [];
    public ObservableCollection<string> Attachments { get; } = [];
    public ObservableCollection<QueuedPrompt> QueuedPrompts => ActiveThread is null || !_queues.TryGetValue(ActiveThread.ThreadId, out var queue)
        ? _emptyQueue : queue;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveModelTriggerLabel), nameof(ActiveProviderGlyph))]
    private ProviderInstanceInfo? _selectedProvider;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveModelTriggerLabel), nameof(SupportsFastMode))]
    private ModelDescriptor? _selectedModel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveModelTriggerLabel))]
    private string _selectedEffort = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveRuntimeModeLabel), nameof(ActiveRuntimeModeDescription),
        nameof(IsApprovalMode), nameof(IsAutoAcceptMode), nameof(IsAutoMode), nameof(IsFullAccessMode),
        nameof(ShowPermissionsChip))]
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
    private bool _isFastMode;

    [ObservableProperty]
    private bool _isMultiModel;

    [ObservableProperty]
    private bool _hasPickerModels;

    [ObservableProperty]
    private string _modelSearch = "";

    [ObservableProperty]
    private PickerProvider? _browsingProvider;

    [ObservableProperty]
    private string _permissionDescription = "";

    public RuntimeMode DefaultRuntimeMode => Settings.DefaultPermission;
    public string ActiveModelTriggerLabel => SelectedModel is null ? "选择模型" : $"{SelectedModel.Label} · {SelectedEffort}";
    public string ActiveProviderGlyph => SelectedProvider is null ? "‹/›" : ProviderPresentation.Glyph(SelectedProvider.Driver);
    public string ActiveRuntimeModeLabel => ModeLabel(ActiveRuntimeMode);
    public string ActiveRuntimeModeDescription => ModeDescription(ActiveRuntimeMode);
    public bool IsApprovalMode => ActiveRuntimeMode == RuntimeMode.ApprovalRequired;
    public bool IsAutoAcceptMode => ActiveRuntimeMode == RuntimeMode.AutoAcceptEdits;
    public bool IsAutoMode => ActiveRuntimeMode == RuntimeMode.Auto;
    public bool IsFullAccessMode => ActiveRuntimeMode == RuntimeMode.FullAccess;
    public bool ShowPermissionsChip => ActiveRuntimeMode != DefaultRuntimeMode;
    public bool SupportsFastMode => SelectedModel?.SupportsFastMode == true;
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
        RuntimeMode.FullAccess => "允许直接执行命令与文件修改，无需逐次审批。",
        _ => ""
    };

    private void InitializePicker()
    {
        var provider = Providers.FirstOrDefault(item => item.Driver == ProviderDriverKind.Codex && item.Models.Count > 0)
            ?? Providers.FirstOrDefault(item => item.Models.Count > 0);
        if (provider?.Models.FirstOrDefault() is { } model)
            SetModel(provider, model, model.DefaultEffort);
        PermissionDescription = ActiveRuntimeModeDescription;
        Settings.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsViewModel.DefaultPermission))
                OnPropertyChanged(nameof(ShowPermissionsChip));
        };
    }

    private void SetModel(ProviderInstanceInfo provider, ModelDescriptor model, string effort)
    {
        SelectedProvider = provider;
        if (SelectedModel != model)
            IsFastMode = false;
        SelectedModel = model;
        SelectedEffort = model.EffortLevels.Contains(effort) ? effort : model.DefaultEffort;
        RefreshPicker();
    }

    partial void OnIsModelPickerOpenChanged(bool value)
    {
        if (value)
        {
            BrowsingProvider = PickerProviders.FirstOrDefault(item => item.Provider == SelectedProvider);
            ModelSearch = "";
            RefreshPicker();
        }
        else
        {
            IsPermissionsPopoverOpen = false;
        }
    }

    partial void OnIsPermissionsPopoverOpenChanged(bool value)
    {
        if (value)
            PermissionDescription = ActiveRuntimeModeDescription;
    }

    partial void OnModelSearchChanged(string value) => RefreshPicker();
    partial void OnBrowsingProviderChanged(PickerProvider? value) => RefreshPicker();

    partial void OnIsMultiModelChanged(bool value)
    {
        _parallelModels.Clear();
        RefreshPicker();
    }

    partial void OnActiveRuntimeModeChanged(RuntimeMode value)
    {
        PermissionDescription = ActiveRuntimeModeDescription;
        if (!_syncingThread && ActiveThread is not null)
            UpdateThread(_engine.SetRuntimeMode(ActiveThread.ThreadId, value), preserveTimeline: true);
    }

    private void RefreshPicker()
    {
        var browsing = BrowsingProvider?.Provider ?? (BrowsingProvider is null ? SelectedProvider : null);

        PickerProviders.Clear();
        PickerProviders.Add(new PickerProvider(null, "收藏", "★", browsing is null));
        foreach (var provider in Providers.OrderBy(item => item.Driver))
            PickerProviders.Add(new PickerProvider(provider, provider.DisplayName, ProviderPresentation.Glyph(provider.Driver), provider == browsing));

        var candidates = browsing is null
            ? Providers.Where(item => item.Models.Count > 0).Select(item => (Provider: item, Model: item.Models[0]))
            : browsing.Models.Select(item => (Provider: browsing, Model: item));
        var term = ModelSearch.Trim();
        PickerModels.Clear();
        foreach (var (provider, model) in candidates.Where(item => item.Model.Label.Contains(term, StringComparison.OrdinalIgnoreCase)
                     || item.Model.Id.Contains(term, StringComparison.OrdinalIgnoreCase)))
        {
            var selected = IsMultiModel ? _parallelModels.Any(item => item.Model == model) : SelectedModel == model;
            PickerModels.Add(new PickerModel(provider, model, PickerModels.Count < 9 ? $"{ShortcutModifier}{PickerModels.Count + 1}" : "", selected));
        }
        HasPickerModels = PickerModels.Count > 0;

        PickerEfforts.Clear();
        if (SelectedModel is not null)
        {
            foreach (var effort in SelectedModel.EffortLevels)
                PickerEfforts.Add(new PickerEffort(effort, effort == SelectedEffort));
        }
    }

    [RelayCommand]
    private void ToggleModelPicker() => IsModelPickerOpen = !IsModelPickerOpen;

    [RelayCommand]
    private void TogglePermissionsPopover() => IsPermissionsPopoverOpen = !IsPermissionsPopoverOpen;

    [RelayCommand]
    private void SelectProvider(PickerProvider provider)
    {
        BrowsingProvider = provider;
        ModelSearch = "";
    }

    [RelayCommand]
    private void SelectModel(PickerModel item)
    {
        if (IsMultiModel)
        {
            var index = _parallelModels.FindIndex(model => item.Model == model.Model);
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
            ActiveRuntimeMode = mode;
    }

    public void PreviewRuntimeMode(string? modeName)
    {
        PermissionDescription = Enum.TryParse<RuntimeMode>(modeName, out var mode)
            ? $"{ModeLabel(mode)} · {ModeDescription(mode)}" : ActiveRuntimeModeDescription;
    }

    [RelayCommand]
    private void ToggleVoice() => IsRecordingVoice = !IsRecordingVoice;

    [RelayCommand]
    private void RemoveAttachment(string attachment) => Attachments.Remove(attachment);

    [RelayCommand]
    private void SendPrompt()
    {
        var prompt = ComposerText.Trim();
        if (prompt.Length == 0 || CurrentSelection() is not { } selection)
            return;

        if (ActiveThread is null)
        {
            var project = Projects.First();
            var created = _engine.CreateThread(project.Id, project.Name, "新会话", selection, DefaultRuntimeMode);
            Threads.Insert(0, created);
            ActiveThread = created;
        }

        if (IsActiveThreadRunning)
        {
            if (!_queues.TryGetValue(ActiveThread.ThreadId, out var queue))
                _queues.Add(ActiveThread.ThreadId, queue = []);
            queue.Add(new QueuedPrompt(Guid.NewGuid(), prompt, selection, Attachments.ToArray()));
            NotifyQueue();
        }
        else
        {
            SendPreviewTurn(prompt, selection);
        }
        ClearComposer();
    }

    [RelayCommand]
    private void Steer()
    {
        if (CanSteer && !string.IsNullOrWhiteSpace(ComposerText) && CurrentSelection() is { } selection)
        {
            SendPreviewTurn(ComposerText.Trim(), selection, steering: true);
            ClearComposer();
        }
    }

    [RelayCommand]
    private void EditQueuedPrompt(QueuedPrompt prompt)
    {
        var index = QueuedPrompts.IndexOf(prompt);
        if (index < 0)
            return;
        if (!string.IsNullOrWhiteSpace(ComposerText) && CurrentSelection() is { } selection)
            QueuedPrompts[index] = new QueuedPrompt(Guid.NewGuid(), ComposerText.Trim(), selection, Attachments.ToArray());
        else
            QueuedPrompts.RemoveAt(index);
        ComposerText = prompt.Text;
        Attachments.Clear();
        foreach (var attachment in prompt.Attachments)
            Attachments.Add(attachment);
        NotifyQueue();
    }

    [RelayCommand]
    private void PromoteQueuedPrompt(QueuedPrompt prompt)
    {
        var index = QueuedPrompts.IndexOf(prompt);
        if (index > 0)
            QueuedPrompts.Move(index, index - 1);
    }

    [RelayCommand]
    private void CancelQueuedPrompt(QueuedPrompt prompt)
    {
        QueuedPrompts.Remove(prompt);
        NotifyQueue();
    }

    [RelayCommand]
    private void RunQueuedPrompt()
    {
        if (IsActiveThreadRunning || QueuedPrompts.FirstOrDefault() is not { } prompt)
            return;
        SendPreviewTurn(prompt.Text, prompt.Selection, queuedAttachments: prompt.Attachments);
        QueuedPrompts.RemoveAt(0);
        NotifyQueue();
    }

    private void NotifyQueue()
    {
        OnPropertyChanged(nameof(QueuedPrompts));
        OnPropertyChanged(nameof(HasQueuedPrompts));
    }

    private void ClearComposer()
    {
        ComposerText = "";
        Attachments.Clear();
        IsRecordingVoice = false;
        IsModelPickerOpen = false;
    }

    private void SendPreviewTurn(string prompt, ModelSelection selection, bool steering = false,
        IReadOnlyList<string>? queuedAttachments = null)
    {
        if (ActiveThread is not { } thread)
            return;

        var selections = queuedAttachments is null && IsMultiModel && _parallelModels.Count > 0
            ? _parallelModels.Select(item => new ModelSelection(item.Provider.InstanceId, item.Provider.Driver,
                item.Model.Id, item.Model == SelectedModel ? SelectedEffort : item.Model.DefaultEffort)).ToArray()
            : [selection];

        var turns = thread.Turns.ToList();
        IReadOnlyList<string> attachments = queuedAttachments ?? Attachments;
        foreach (var target in selections)
        {
            var action = steering ? "中途引导" : "会话消息";
            var attachmentText = attachments.Count > 0 ? $"\n\n附件：{string.Join("、", attachments)}" : "";
            var turn = _engine.AppendTurn(thread.ThreadId, prompt,
                $"已添加{action}。静态预览 · **{target.Driver}** · `{target.ModelId}` · {target.Effort}。{attachmentText}",
                target);
            turns.Add(turn);
            AddTurnModel(turn);
        }

        if (_engine.GetThread(thread.ThreadId) is { } updated)
            UpdateThread(updated with { Turns = turns });

        // Kick off real CLI/ACP streaming probe execution when a streaming driver is configured
        _ = RunRealProviderTurnIfAvailableAsync(thread.ThreadId, prompt, selections[0]);
    }

    private readonly ProviderRouter _providerRouter = new();

    private async Task RunRealProviderTurnIfAvailableAsync(string threadId, string prompt, ModelSelection selection)
    {
        var driver = _providerRouter.Resolve(selection.Driver);
        if (driver is null)
            return;

        // Only execute when explicitly enabled via environment flag or local CLI availability check
        if (Environment.GetEnvironmentVariable("LIBERCODE_LIVE_CLI") != "1")
            return;

        var request = new ProviderTurnRequest(
            WorkingDirectory: Environment.CurrentDirectory,
            Prompt: prompt,
            Selection: selection,
            RuntimeMode: ActiveRuntimeMode,
            InteractionMode: InteractionMode.Default);

        var sb = new System.Text.StringBuilder();
        var activities = new List<TurnActivityItem>();
        try
        {
            await foreach (var evt in driver.ExecuteTurnAsync(request))
            {
                if (evt.Kind == ProviderStreamEventKind.TextDelta)
                    sb.Append(evt.Text);
                else if (evt.Kind is ProviderStreamEventKind.ToolCallStarted or ProviderStreamEventKind.ToolCallCompleted)
                    activities.Add(new TurnActivityItem(Guid.NewGuid().ToString("N"), ActivityKind.Command, evt.ToolName ?? "tool", evt.Text, DateTime.Now.ToString("HH:mm")));
            }
        }
        catch (Exception ex)
        {
            sb.Append($"\n\n[Provider Error] {ex.Message}");
        }

        var finalReply = sb.ToString().Trim();
        if (finalReply.Length > 0)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var turn = _engine.AppendTurn(threadId, prompt, finalReply, selection, activities);
                if (ActiveThread?.ThreadId == threadId)
                    AddTurnModel(turn);
            });
        }
    }
}
