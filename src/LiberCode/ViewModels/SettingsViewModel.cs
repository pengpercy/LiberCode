using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Diagnostics;
using LiberCode.Core.Updates;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class SettingsPage(string name, string label, IReadOnlyList<SettingsCard> cards)
    : ViewModelBase
{
    public string Name { get; } = name;
    public string Label { get; } = label;
    public string Icon => SettingsNavigationIcons.BySection[Name];
    public IBrush IconBackground => SettingsNavigationIcons.Backgrounds[Name];
    public IReadOnlyList<SettingsCard> Cards { get; } = cards;
    public string Heading => UiText.T(Label);
    public bool SupportsScope => Name == "Threads";
    public bool IsKeybindingsSection => Name == "Keybindings";
    public bool IsChatSection => Name == "Chat";
    public bool IsAppearanceSection => Name == "Appearance";
    public bool IsProviderSection => Name == "Providers";
    public bool IsProjectSection => Name == "Projects";
    public bool IsScheduledTasksSection => Name == "Scheduled Tasks";
    public bool IsAccountUsageSection => Name == "Usage";
    // The worktree page scopes to checkouts instead of projects and environments.
    public bool UsesCheckoutScope => Name is "Worktrees";
    public bool IsEmpty => Cards.Count == 0 && !IsProjectSection && !IsProviderSection && !IsScheduledTasksSection;

    internal void RefreshLanguage()
    {
        OnPropertyChanged(nameof(Heading));
        foreach (var row in Cards.SelectMany(card => card.Rows))
            row.RefreshLanguage();
    }
    public bool IsModified => Cards.SelectMany(card => card.Rows).Any(row => row.IsModified);


    internal void ObserveRows()
    {
        foreach (var row in Cards.SelectMany(card => card.Rows))
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SettingRowViewModel.IsModified))
                    RefreshModified();
            };
    }

    internal void RefreshModified() => OnPropertyChanged(nameof(IsModified));

    [ObservableProperty]
    private bool _isSelected;
}
public sealed record SettingsGroup(string Name, IReadOnlyList<SettingsPage> Pages)
{
    public string Heading => UiText.T(Name);
    public bool HasTitle => Name.Length > 0;
}
public sealed record SettingsCard(string Title, IReadOnlyList<SettingRowViewModel> Rows)
{
    public string Heading => UiText.T(Title);
    public bool HasTitle => Title.Length > 0;
}
public sealed record SettingsProvider(ProviderInstanceInfo Instance, ProviderHealth? Health = null, string Executable = "",
    string? Detail = null, string? Version = null, IReadOnlyList<string>? DetailValues = null)
{
    private static readonly IBrush ConnectedDotBrush = new SolidColorBrush(Color.Parse("#78D7A5"));
    private static readonly IBrush IdleDotBrush = new SolidColorBrush(Color.Parse("#80808A"));

    // The passive status indicator must not show a connection contradicted by
    // a newer detection result, even if cached instance metadata remains.
    public bool IsConnected => Instance.IsAvailable && Instance.IsAuthenticated &&
        Health is null or ProviderHealth.Ready;
    public string StatusText => Instance.Driver == ProviderDriverKind.Antigravity &&
        Health is ProviderHealth.Ready or ProviderHealth.SignedOut
            ? UiText.T(AntigravityStatus) + " · " + UiText.T(AntigravityLoginLabel)
            : UiText.T(Instance.Driver == ProviderDriverKind.Pi ? PiStatus :
                Instance.Driver == ProviderDriverKind.Antigravity ? AntigravityStatus :
                Instance.Driver == ProviderDriverKind.Muse ? MuseStatus : Health switch
    {
        ProviderHealth.Missing when Instance.Driver == ProviderDriverKind.Kiro => "未找到",
        ProviderHealth.SignedOut when Instance.Driver == ProviderDriverKind.Kiro => "未认证",
        ProviderHealth.Ready when Instance.Driver == ProviderDriverKind.Kiro => "已认证",
        ProviderHealth.Unverified when Instance.Driver == ProviderDriverKind.Kiro => "不可用",
        ProviderHealth.InstalledWithUncheckedLogin when Instance.Driver == ProviderDriverKind.Kiro => "需要注意",
        ProviderHealth.Missing => "未检测到 CLI",
        ProviderHealth.RemoteUnavailable => "SSH 设备不可用",
        ProviderHealth.SignedOut when Instance.Driver == ProviderDriverKind.Codex => "未认证",
        ProviderHealth.SignedOut => "未登录",
        ProviderHealth.Ready when Instance.Models.Count == 0 => "提供方未返回可用模型",
        ProviderHealth.Ready => "已连接",
        ProviderHealth.ModelCatalogUnavailable => "无法读取提供方模型目录",
        ProviderHealth.AcpProtocolIncompatible => "此智能体与所选 ACP 协议版本不兼容。",
        ProviderHealth.RuntimeIncompatible => "当前 Node.js 版本过低。请升级到 22.13 或更高版本后再试。",
        ProviderHealth.Unverified or ProviderHealth.ReadyWithUnknownLogin => "无法确认状态",
        ProviderHealth.Misconfigured => "需要配置",
        _ => IsConnected ? "已连接" : "未检测"
    });
    private string PiStatus => Health switch
    {
        ProviderHealth.Missing => "未找到",
        ProviderHealth.SignedOut => "未认证 · pi",
        ProviderHealth.Ready => "已认证 · pi",
        ProviderHealth.ReadyWithUnknownLogin => "可用",
        ProviderHealth.Unverified or ProviderHealth.Misconfigured => "不可用",
        ProviderHealth.RemoteUnavailable => "SSH 设备不可用",
        _ => IsConnected ? "已认证 · pi" : "未检测"
    };
    private string AntigravityLoginLabel => Instance.Configuration?.LoginMethod switch
    {
        "oauth-business" => "Gemini Enterprise",
        "gemini-api-key" => "Gemini API 密钥",
        "agent-platform" => "Agent Platform",
        _ => "Google 账号"
    };
    private string AntigravityStatus => Health switch
    {
        ProviderHealth.Missing => "未找到",
        ProviderHealth.InstalledWithUncheckedLogin => Instance.Configuration?.LoginMethod is "oauth-business" or "gemini-api-key" or "agent-platform"
            ? "需要注意" : "已安装 · 未检查登录",
        ProviderHealth.Ready => "已认证",
        ProviderHealth.SignedOut => "未认证",
        ProviderHealth.Unverified or ProviderHealth.Misconfigured or ProviderHealth.AntigravityRuntimeIncompatible or
            ProviderHealth.AcpProtocolIncompatible or ProviderHealth.ModelCatalogUnavailable => "不可用",
        ProviderHealth.RemoteUnavailable => "SSH 设备不可用",
        _ => IsConnected ? "已认证" : "未检测"
    };
    private string MuseStatus => Health switch
    {
        ProviderHealth.Missing => "未找到",
        ProviderHealth.ReadyWithUnknownLogin when Detail is not null => "需要注意",
        ProviderHealth.ReadyWithUnknownLogin => "可用",
        ProviderHealth.Unverified or ProviderHealth.ModelCatalogUnavailable => "不可用",
        ProviderHealth.RemoteUnavailable => "SSH 设备不可用",
        ProviderHealth.Misconfigured => "需要配置",
        _ => "未检测"
    };
    public string DetectionFeedback => string.Join('\n', new[] { StatusText, Version is null ? null : (Instance.Driver switch
        {
            ProviderDriverKind.Pi => "Pi",
            ProviderDriverKind.Antigravity => "Antigravity",
            ProviderDriverKind.Muse => "Muse Code",
            ProviderDriverKind.Fx => "fx",
            ProviderDriverKind.AcpRegistry => "ACP Registry",
            _ => Instance.Driver.ToString()
        }) + " " + Version,
        Detail is null ? null : DetailValues is { Count: > 0 } values
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T(Detail), values.Select(value => (object)UiText.T(value)).ToArray())
            : UiText.T(Detail), Executable }.Where(value => !string.IsNullOrEmpty(value)));
    public IBrush StatusDotBrush => IsConnected ? ConnectedDotBrush : IdleDotBrush;
}

// One entry in the language, theme or scope menus that the settings overlays render.
public sealed record SettingsMenuOption(string Label, string Value, string Icon, bool IsSelected, SettingRowViewModel? Owner = null)
{
    internal ProjectOption? ScopeProjectOwner { get; init; }
    internal string? ScopeProjectHost { get; init; }
    internal long ScopeGeneration { get; init; }
}

public sealed partial class SettingRowViewModel : ViewModelBase
{
    private readonly string _defaultValue;
    private readonly bool _defaultEnabled;

    public string Name { get; }
    public string Description { get; }
    public IReadOnlyList<string> Options { get; }
    public bool IsChoice => Options.Count > 0;
    public bool CanRecordPickerShortcut { get; init; }
    public bool IsAutoSettleConfig { get; private init; }
    public bool IsComboBox => IsChoice && !IsMenu;
    public bool IsToggle { get; }

    [ObservableProperty]
    private bool _canChangeToggle = true;

    internal void RefreshToggleState() => OnPropertyChanged(nameof(IsEnabled));
    public bool IsText => !IsChoice && !IsToggle && !IsInformational;
    private bool IsInformational { get; init; }
    public string? LocalDiagnosticLogDirectory { get; private init; }
    public bool HasLocalDiagnosticLogDirectory => LocalDiagnosticLogDirectory is not null;

    internal static SettingRowViewModel DiagnosticLogLocation() =>
        new("本机诊断日志", "这些日志只保存在运行此桌面应用的设备上。")
        {
            IsInformational = true,
            LocalDiagnosticLogDirectory = LocalDiagnosticLog.DefaultDirectory()
        };

    internal static SettingRowViewModel DiagnosticDesktopVersion()
    {
        var row = Informational("正在运行的桌面版本", "");
        row.SetInformationalHelp("版本 {0} · 此版本来自当前进程，不是下载包。", AppVersionProvider.GetCurrentVersion(typeof(MainWindowViewModel).Assembly));
        return row;
    }

    public string Heading => UiText.T(Name);
    private (string Format, object[] Arguments)? _informationalHelp;
    public string Help => _informationalHelp is { } info
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T(info.Format), info.Arguments)
        : UiText.T(Description);

    internal static SettingRowViewModel AutoSettleConfig() =>
        new("自动收尾", "仅此设备，应用运行时生效。只处理启用后新建且空闲超过所选天数的普通本机会话；不处理历史、当前打开、忙碌、置顶、休眠、定时任务、工作树或配置了项目动作的会话。")
        { IsInformational = true, IsAutoSettleConfig = true };

    internal static SettingRowViewModel Informational(string name, string description) =>
        new(name, description) { IsInformational = true };

    internal void SetInformationalHelp(string format, params object[] arguments)
    {
        _informationalHelp = (format, arguments);
        OnPropertyChanged(nameof(Help));
    }

    internal void SetInformationalHelpIfChanged(string format, params object[] arguments)
    {
        if (_informationalHelp is { } previous &&
            string.Equals(previous.Format, format, StringComparison.Ordinal) &&
            previous.Arguments.SequenceEqual(arguments))
            return;

        SetInformationalHelp(format, arguments);
    }

    [ObservableProperty]
    private bool _isSearchMatch;
    public bool IsModified => IsToggle ? IsEnabled != _defaultEnabled : Value != _defaultValue;
    public IReadOnlyList<string> DisplayOptions => Options.Select(UiText.T).ToArray();

    internal void RefreshLanguage()
    {
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(Help));
        OnPropertyChanged(nameof(DisplayValue));
        if (IsMenu)
            OnPropertyChanged(nameof(MenuOptions));
        else if (IsChoice)
            OnPropertyChanged(nameof(DisplayOptions));
    }

    // Language and theme use a pop-up menu so their options can display symbols.
    public bool IsMenu => Name is "语言" or "主题";

    public IReadOnlyList<SettingsMenuOption> MenuOptions => !IsMenu
        ? []
        : Options.Select(option => new SettingsMenuOption(
            UiText.T(option),
            option,
            MenuIcon(option),
            option == Value,
            this)).ToArray();

    [RelayCommand]
    private void ChooseOption(string? option)
    {
        if (!string.IsNullOrEmpty(option))
            Value = option;
    }

    private string MenuIcon(string option)
    {
        if (Name == "主题")
            return option switch
            {
                "深色" => "SettingsMoonIcon",
                "浅色" => "SettingsSunIcon",
                _ => "MonitorIcon"
            };
        return "SettingsLanguageIcon";
    }

    public string DisplayValue
    {
        get => UiText.T(Value);
        set
        {
            if (value is not null)
                Value = Options.FirstOrDefault(option => UiText.T(option) == value) ?? value;
        }
    }

    private string _value;

    public string Value
    {
        get => _value;
        set
        {
            // The device appearance preference only selects a built-in palette.
            // The menu command and the persisted settings both enter here.
            if (Name == "主题" && !Options.Contains(value, StringComparer.Ordinal)) return;
            if (string.Equals(_value, value, StringComparison.Ordinal)) return;
            OnPropertyChanging(nameof(Value));
            OnPropertyChanging(nameof(IsModified));
            OnPropertyChanging(nameof(DisplayValue));
            _value = value;
            OnPropertyChanged(nameof(MenuOptions));
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(IsModified));
            OnPropertyChanged(nameof(DisplayValue));
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModified))]
    private bool _isEnabled;

    public SettingRowViewModel(string name, string description, string defaultValue = "", params string[] options)
    {
        Name = name;
        Description = description;
        Options = options;
        _defaultValue = _value = defaultValue;
    }

    public SettingRowViewModel(string name, string description, bool enabled)
        : this(name, description)
    {
        IsToggle = true;
        _defaultEnabled = _isEnabled = enabled;
    }

    public SettingRowViewModel Copy() => IsToggle
        ? new SettingRowViewModel(Name, Description, _defaultEnabled)
        : new SettingRowViewModel(Name, Description, _defaultValue, [.. Options]);

    public void Reset()
    {
        Value = _defaultValue;
        IsEnabled = _defaultEnabled;
    }

    public bool Matches(string term) => Name.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Description.Contains(term, StringComparison.OrdinalIgnoreCase);
}

public sealed partial class SettingsViewModel : ViewModelBase
{
    public ScheduledTasksPageViewModel? ScheduledTasks { get; internal set; }
    private const string ChatPage = "Chat";
    private const string PermissionPage = "Access";
    private const string PermissionRow = "默认权限模式";
    private const string DefaultPermissionKey = "client.threads.defaultPermission";
    private const string SendSetting = "发送消息";
    private const string FollowUpSetting = "跟进消息";
    private const string ContinueMarkdownListsSetting = "自动续写 Markdown 列表";
    private const string ParagraphResponseStreamingSetting = "按段展示流式回复";
    private const string SlashSkillsSetting = "在斜杠菜单中显示技能";
    private const string EffortSetting = "显示推理强度";
    private const string HideToolsSetting = "隐藏成功的工具调用";
    private const string DetailsSetting = "工具调用详情";
    private const string HoldLocalDictationSetting = "按住快捷键进行本机听写";
    private bool _retainedHoldLocalDictation;
    private const string VoiceLanguageSetting = "本机听写语言";
    private const string SendWithModifier = "⌘Enter";
    private const string SendMultilineWithModifier = "多行时使用修饰键 + Enter";

    private readonly IReadOnlyList<SettingsGroup> _deviceGroups;
    private readonly List<SettingsProvider> _allProviders;
    private readonly List<string> _pageHistory = [];
    private int _pageHistoryIndex = -1;
    private string? _pageBeforeSearch;

    public ObservableCollection<SettingsGroup> VisibleGroups { get; } = [];
    internal IReadOnlyList<SettingsPage> CurrentPages => ScopedGroups.SelectMany(group => group.Pages).ToArray();
    public event Action<SettingsPage>? NavigateRequested;
    public event Action? LanguageChanged;
    public event Action<IReadOnlyList<ProviderInstanceInfo>>? ProvidersChanged;
    internal event Action<ProjectOption, ProjectIconAppearance?>? ProjectIconChanged;
    public IReadOnlyList<ProjectOption> ProjectOptions { get; }
    public bool HasSelectedProject => SelectedProject is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedProject))]
    private ProjectOption? _selectedProject;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProjectIconFeedback))]
    private string _projectIconFeedback = "";

    public bool HasProjectIconFeedback => !string.IsNullOrWhiteSpace(ProjectIconFeedback);

    partial void OnSelectedProjectChanged(ProjectOption? value)
    {
        IsProjectActionEditorOpen = false;
        ResetLifecycleApproval();
        ProjectIconFeedback = "";
        LoadProjectSettings();
    }

    internal bool ApplyProjectIcon(ProjectOption project, ProjectIconAppearance? icon)
    {
        if (!ReferenceEquals(project, SelectedProject) || !ProjectOptions.Contains(project) || ProjectIconChanged is not { } save)
            return false;
        ProjectIconFeedback = "";
        try
        {
            save(project, icon);
            return true;
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            System.Diagnostics.Trace.TraceError("LiberCode project icon save failed: {0}", ex.Message);
            ProjectIconFeedback = UiText.T("无法保存项目图标。");
            return false;
        }
    }
    internal bool HoldLocalDictation => OperatingSystem.IsLinux() && FindDeviceRow(ChatPage, HoldLocalDictationSetting).IsEnabled;

    internal ComposerPreferences ReadComposerPreferences() => new(
        FindDeviceRow(ChatPage, SendSetting).Value switch
        {
            SendWithModifier => ComposerSendShortcut.ModifierAlways,
            SendMultilineWithModifier => ComposerSendShortcut.ModifierForMultiline,
            _ => ComposerSendShortcut.Enter
        },
        FindDeviceRow(ChatPage, FollowUpSetting).Value == "中途引导" ? ComposerFollowUp.Steer : ComposerFollowUp.Queue,
        ShowEffort,
        ExpandToolDetails,
        FindDeviceRow(ChatPage, VoiceLanguageSetting).Value, ShowSkillsInSlashMenu, HideSuccessfulTools,
        OperatingSystem.IsLinux() ? HoldLocalDictation : _retainedHoldLocalDictation,
        ContinueMarkdownLists, ParagraphResponseStreaming);

    internal void BindComposerPreferences(ComposerPreferences saved, Action<ComposerPreferences> save)
    {
        var send = FindDeviceRow(ChatPage, SendSetting);
        var followUp = FindDeviceRow(ChatPage, FollowUpSetting);
        var effort = FindDeviceRow(ChatPage, EffortSetting);
        var skills = FindDeviceRow(ChatPage, SlashSkillsSetting);
        var lists = FindDeviceRow(ChatPage, ContinueMarkdownListsSetting);
        var paragraphs = FindDeviceRow(ChatPage, ParagraphResponseStreamingSetting);
        var details = FindDeviceRow(ChatPage, DetailsSetting);
        var hideTools = FindDeviceRow(ChatPage, HideToolsSetting);
        var voiceLanguage = FindDeviceRow(ChatPage, VoiceLanguageSetting);
        send.Value = saved.SendShortcut switch
        {
            ComposerSendShortcut.ModifierAlways => SendWithModifier,
            ComposerSendShortcut.ModifierForMultiline => SendMultilineWithModifier,
            _ => "Enter"
        };
        followUp.Value = saved.FollowUp == ComposerFollowUp.Steer ? "中途引导" : "排队";
        effort.IsEnabled = saved.ShowEffort;
        skills.IsEnabled = saved.ShowSkillsInSlashMenu;
        lists.IsEnabled = saved.ContinueMarkdownLists;
        paragraphs.IsEnabled = saved.ParagraphResponseStreaming;
        hideTools.IsEnabled = saved.HideSuccessfulTools;
        details.Value = saved.ExpandToolDetails ? "展开" : "折叠";
        voiceLanguage.Value = LiberCode.Core.Composer.LocalDictationLanguage.Normalize(saved.VoiceLanguage);
        _retainedHoldLocalDictation = saved.HoldLocalDictation;
        if (OperatingSystem.IsLinux())
        {
            var hold = FindDeviceRow(ChatPage, HoldLocalDictationSetting);
            hold.IsEnabled = saved.HoldLocalDictation;
            hold.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SettingRowViewModel.IsEnabled))
                {
                    save(ReadComposerPreferences());
                    OnPropertyChanged(nameof(HoldLocalDictation));
                }
            };
        }

        // Initialize every row before subscribing so restoring a saved value
        // cannot replace the remaining settings with their defaults on startup.
        foreach (var row in new[] { send, followUp, effort, skills, details, hideTools, voiceLanguage, lists, paragraphs })
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == (row.IsToggle ? nameof(SettingRowViewModel.IsEnabled) : nameof(SettingRowViewModel.Value)))
                    save(ReadComposerPreferences());
            };
    }

    internal bool RequiresComposerSendModifier(string? prompt) => ReadComposerPreferences().RequiresSendModifier(prompt);
    internal bool ParagraphResponseStreaming => FindDeviceRow(ChatPage, ParagraphResponseStreamingSetting).IsEnabled;
    internal bool ContinueMarkdownLists => FindDeviceRow(ChatPage, ContinueMarkdownListsSetting).IsEnabled;
    internal bool ShowSkillsInSlashMenu => FindDeviceRow(ChatPage, SlashSkillsSetting).IsEnabled;
    public bool ShowEffort => FindDeviceRow(ChatPage, EffortSetting).IsEnabled;
    internal bool HideSuccessfulTools => FindDeviceRow(ChatPage, HideToolsSetting).IsEnabled;
    public bool ExpandToolDetails => FindDeviceRow(ChatPage, DetailsSetting).Value == "展开";
    public ObservableCollection<SettingsProvider> VisibleProviders { get; } = [];
    public IReadOnlyList<SettingsProvider> CatalogProviders { get; }
    public bool HasVisibleProviders => VisibleProviders.Count > 0;

    [ObservableProperty]
    private SettingsPage? _selectedPage;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSearch))]
    private string _search = "";

    public bool HasSearch => Search.Length != 0;

    [ObservableProperty]
    private bool _hasMatches = true;

    [ObservableProperty]
    private SettingsProvider? _selectedProvider;

    [ObservableProperty]
    private string _providerPath = "";

    [ObservableProperty]
    private string _providerFeedback = "";

    [ObservableProperty]
    private string _deviceTheme = "跟随系统";

    [ObservableProperty]
    private RuntimeMode _defaultPermission = RuntimeMode.Auto;

    [ObservableProperty]
    private bool _isAddProviderOpen;

    [ObservableProperty]
    private bool _isProviderInstanceOpen;

    [ObservableProperty]
    private bool _isAddEnvironmentOpen;

    [ObservableProperty]
    private bool _isResetConfirmOpen;

    [ObservableProperty]
    private string _providerDisplayName = "";

    [ObservableProperty]
    private string _environmentConnection = "";

    [ObservableProperty]
    private string _environmentName = "";

    [ObservableProperty]
    private string _resetConfirmTitle = "";

    [ObservableProperty]
    private string _resetConfirmHint = "";

    private SettingsPage? _resetPage;

    public SettingsViewModel(IReadOnlyList<ProviderInstanceInfo> providers, IReadOnlyList<ProviderInstanceInfo> catalogProviders,
        ProviderSetup providerSetup, ProviderSecrets providerSecrets, IReadOnlyList<ProjectOption> projects)
    {
        ProjectOptions = projects;
        _providerSetup = providerSetup;
        _providerSecrets = providerSecrets;
        _allProviders = providers.Select(provider => new SettingsProvider(provider)).ToList();
        CatalogProviders = catalogProviders.Select(provider => new SettingsProvider(provider)).ToArray();
        _deviceGroups = BuildGroups();
        InitializeUsageLimitRecoveryRows();
        InitializeProviderDevices([]);
        foreach (var page in _deviceGroups.SelectMany(group => group.Pages))
            page.ObserveRows();
        InitializeThreadWorkspaceScope();
        var language = FindDeviceRow("General", "语言");
        language.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(SettingRowViewModel.Value))
                return;
            UiText.SetLanguage(language.Value);
            RefreshScopeMenu();
            SelectedPage?.RefreshLanguage();
            RefreshPickerShortcutFileProperties();
            OnPropertyChanged(nameof(AutoSettlePolicyFeedback));
            RefreshPages(SelectedPage?.Name, refreshDetail: true);
            NotifyLocalProviderLastChecked();
            LanguageChanged?.Invoke();
        };

        FindDeviceRow("Appearance", "主题").PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingRowViewModel.Value))
                DeviceTheme = FindDeviceRow("Appearance", "主题").Value;
        };
        FindDeviceRow(ChatPage, HideToolsSetting).PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingRowViewModel.IsEnabled))
                OnPropertyChanged(nameof(HideSuccessfulTools));
        };
        FindDeviceRow(ChatPage, EffortSetting).PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingRowViewModel.IsEnabled))
                OnPropertyChanged(nameof(ShowEffort));
        };
        DevicePermissionRow.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingRowViewModel.Value))
                DefaultPermission = DevicePermissionRow.Value switch
                {
                    "需审批" => RuntimeMode.ApprovalRequired,
                    "自动接受编辑" => RuntimeMode.AutoAcceptEdits,
                    "完全访问" => RuntimeMode.FullAccess,
                    _ => RuntimeMode.Auto
                };
        };
        OpenPage("General");
    }

    private SettingRowViewModel DevicePermissionRow => FindDeviceRow(PermissionPage, PermissionRow);

    internal void BindDefaultPermission(Func<string, string?> read, Action<string, string> write)
    {
        var row = DevicePermissionRow;
        row.Value = read(DefaultPermissionKey) switch
        {
            nameof(RuntimeMode.ApprovalRequired) => "需审批",
            nameof(RuntimeMode.AutoAcceptEdits) => "自动接受编辑",
            nameof(RuntimeMode.FullAccess) => "完全访问",
            _ => "智能自动"
        };
        row.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingRowViewModel.Value)) write(DefaultPermissionKey, DefaultPermission.ToString());
        };
    }

    private SettingRowViewModel FindDeviceRow(string page, string row) => _deviceGroups.SelectMany(group => group.Pages)
        .First(item => item.Name == page).Cards.SelectMany(card => card.Rows).First(item => item.Name == row);

    private long _providerPageRevision;

    partial void OnSelectedPageChanged(SettingsPage? oldValue, SettingsPage? newValue)
    {
        ++_providerPageRevision;
        if (!ReferenceEquals(oldValue, newValue) && (oldValue?.Name == ThreadsPage || newValue?.Name == ThreadsPage))
            RetireProjectScopeMenu();
        if (oldValue is not null)
        {
            if (!ReferenceEquals(oldValue, newValue)) CancelCheckoutEdit();
            oldValue.IsSelected = false;
        }
        if (newValue is not null)
            newValue.IsSelected = true;
        RefreshScopeMenu();
        if (oldValue?.IsKeybindingsSection == true && newValue?.IsKeybindingsSection != true)
            CancelPickerShortcutFilePreview();
        if (oldValue?.IsProviderSection == true && newValue?.IsProviderSection != true)
            DevicePairing.Leave();
        if (newValue?.IsScheduledTasksSection == true && ScheduledTasks is { } scheduled)
            _ = scheduled.RefreshAsync();
        if (newValue?.Name == UsagePage)
        {
            RefreshAccountUsageProviders();
            if (oldValue?.Name != UsagePage)
            {
                ResetAccountUsage();
                LoadLocalModelRates();
            }
            _ = RefreshLocalUsageAsync();
        }
        else if (oldValue?.Name == UsagePage)
        {
            CancelLocalUsageRead();
            ResetAccountUsage();
            RetireLocalModelRates();
        }
        if (newValue?.Name == "Maintenance")
            RefreshProviderManifestHelp();
    }

    partial void OnSearchChanged(string? oldValue, string newValue)
    {
        if (string.IsNullOrWhiteSpace(oldValue) && !string.IsNullOrWhiteSpace(newValue))
            _pageBeforeSearch = SelectedPage?.Name;

        var clearing = string.IsNullOrWhiteSpace(newValue);
        var preferred = clearing ? _pageBeforeSearch ?? SelectedPage?.Name : SelectedPage?.Name;
        if (clearing)
            _pageBeforeSearch = null;
        RefreshPages(preferred, refreshDetail: true);
    }

    public void OpenPage(string name)
    {
        if (VisibleGroups.Count == 0 && string.IsNullOrWhiteSpace(Search))
            RefreshPages(name);

        var page = CurrentPages.FirstOrDefault(item => item.Name == name);
        if (page is not null)
        {
            _pageBeforeSearch = name;
            Search = "";
            _pageBeforeSearch = null;
            SelectPage(page);
        }
        else if (SelectedPage is { } selected)
            SelectPage(selected);
    }

    public void PreviewSearchResult(int offset)
    {
        var pages = VisibleGroups.SelectMany(group => group.Pages).ToArray();
        if (pages.Length == 0)
            return;

        var index = Array.IndexOf(pages, SelectedPage);
        NavigateToPage(pages[Math.Clamp(index + offset, 0, pages.Length - 1)]);
    }

    public void SelectPage(SettingsPage page)
    {
        if (!string.IsNullOrWhiteSpace(Search))
            _pageBeforeSearch = page.Name;

        if (_pageHistoryIndex < 0 || _pageHistory[_pageHistoryIndex] != page.Name)
        {
            var nextIndex = _pageHistoryIndex + 1;
            _pageHistory.RemoveRange(nextIndex, _pageHistory.Count - nextIndex);
            _pageHistory.Add(page.Name);
            _pageHistoryIndex = nextIndex;
            RefreshHistoryCommands();
        }

        // Keep the current result highlighted until the search is explicitly cleared.
        // Committing a search result changes where clearing the search returns.
        NavigateToPage(page);
    }

    private bool CanGoBack() => _pageHistoryIndex > 0;
    private bool CanGoForward() => _pageHistoryIndex + 1 < _pageHistory.Count;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack() => NavigateHistory(_pageHistoryIndex - 1);

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void GoForward() => NavigateHistory(_pageHistoryIndex + 1);

    private void NavigateHistory(int index)
    {
        if (index < 0 || index >= _pageHistory.Count)
            return;

        var page = CurrentPages.First(section => section.Name == _pageHistory[index]);
        _pageHistoryIndex = index;
        if (!string.IsNullOrWhiteSpace(Search))
        {
            _pageBeforeSearch = page.Name;
            Search = "";
        }
        NavigateToPage(page);
        RefreshHistoryCommands();
    }

    private void RefreshHistoryCommands()
    {
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
    }

    private void NavigateToPage(SettingsPage page)
    {
        if (page.Name == ThreadsPage) page = _scopedThreadPage ?? DeviceThreadsPage;
        SelectedPage = page;
        NavigateRequested?.Invoke(page);
    }

    public void RestoreDefaults(SettingsPage page)
    {
        // Each anchor resets its own section in the current scope.
        if (page.IsAppearanceSection) ResetInterfaceFont();
        if (page.IsKeybindingsSection && _pickerShortcutStore is { } store)
        {
            ResetLocalShortcuts(store);
            return;
        }
        foreach (var row in page.Cards.SelectMany(card => card.Rows))
            row.Reset();
        if (ReferenceEquals(page, DeviceThreadsPage))
        {
            AutoSettlePolicyEnabled = false;
            RefreshAutoSettlePolicy();
        }
    }

    [RelayCommand]
    private void OpenAddEnvironment()
    {
        CloseOverlays();
        EnvironmentName = "";
        EnvironmentConnection = "";
        EnvironmentFeedback = "";
        IsAddEnvironmentOpen = true;
    }

    [RelayCommand]
    private void CloseOverlays()
    {
        CancelCheckoutEdit();
        DisconnectProviderAccountCancelCommand.Execute(null);
        ContinueAddEnvironmentCancelCommand.Execute(null);
        InstallCursorSdkCancelCommand.Execute(null);
        ProviderAuthorizationUrl = null;
        RefreshAcpRegistryCancelCommand.Execute(null);
        InstallAcpRegistryAgentCancelCommand.Execute(null);
        SignInToProviderCancelCommand.Execute(null);
        CancelProviderDetection();
        ProviderSecret = "";
        IsAddProviderOpen = IsProviderInstanceOpen = IsAddEnvironmentOpen = IsResetConfirmOpen = false;
    }

    [RelayCommand]
    private void RequestReset(SettingsPage? page)
    {
        if (page is null)
            return;
        _resetPage = page;
        ResetConfirmTitle = string.Format(UiText.T("恢复{0}默认设置？"), page.Heading);
        ResetConfirmHint = string.Format(UiText.T("仅恢复「{0}」分类中的设置。"), page.Heading);
        IsResetConfirmOpen = true;
    }

    [RelayCommand]
    private void ConfirmReset()
    {
        if (_resetPage is { } page)
            RestoreDefaults(page);
        _resetPage = null;
        IsResetConfirmOpen = false;
    }

    [RelayCommand]
    private void CancelReset()
    {
        _resetPage = null;
        IsResetConfirmOpen = false;
    }

    private void RefreshPages(string? preferredPage, bool refreshDetail = false)
    {
        var term = Search.Trim();
        var searching = term.Length > 0;
        var isMac = OperatingSystem.IsMacOS();
        var parsedShortcut = searching && PickerShortcut.TryParse(term, isMac, out var shortcut) ? shortcut : null;
        var ranking = new SettingsSearchRanking(term);
        var groups = new List<(SettingsGroup Group, int Rank)>();
        foreach (var group in ScopedGroups)
        {
            var pages = new List<(SettingsPage Page, int Rank)>();
            foreach (var page in group.Pages)
            {
                var pageTerms = new[] { page.Name, page.Label, page.Heading, group.Name, group.Heading };
                var rank = searching ? ranking.Rank(pageTerms, []) : 0;
                foreach (var card in page.Cards)
                foreach (var row in card.Rows)
                {
                    var details = new List<string>(pageTerms) { card.Title, card.Heading, row.Description, row.Help };
                    var shortcutMatch = false;
                    if (searching && page.IsKeybindingsSection && row.IsText)
                    {
                        details.Add(row.Value);
                        var picker = Array.IndexOf(PickerShortcutRows, row.Name);
                        if (picker >= 0)
                        {
                            var binding = ModelPickerShortcuts.LocalBindings[picker];
                            details.Add(binding.Command);
                            details.Add(binding.Default);
                        }
                        shortcutMatch = parsedShortcut is { } chord &&
                            PickerShortcut.TryParse(row.Value, isMac, out var rowChord) && rowChord == chord;
                    }
                    var rowRank = searching ? ranking.Rank([row.Name, row.Heading], details) : -1;
                    if (shortcutMatch) rowRank = Math.Max(rowRank, 1);
                    row.IsSearchMatch = rowRank >= 0;
                    rank = Math.Max(rank, rowRank);
                }
                if (searching && page.IsProviderSection)
                {
                    foreach (var provider in _allProviders)
                        rank = Math.Max(rank, ranking.Rank([provider.Instance.DisplayName], [provider.Instance.Subtitle, .. pageTerms]));
                }
                if (searching && page.IsProjectSection && ProjectSettingsMatch(term)) rank = Math.Max(rank, 1);
                if (rank >= 0) pages.Add((page, rank));
            }
            if (pages.Count > 0)
                groups.Add((group with { Pages = pages.OrderByDescending(item => item.Rank).Select(item => item.Page).ToArray() },
                    pages.Max(item => item.Rank)));
        }

        VisibleGroups.Clear();
        foreach (var entry in groups.OrderByDescending(item => item.Rank))
            VisibleGroups.Add(entry.Group);

        var available = VisibleGroups.SelectMany(group => group.Pages).ToArray();
        HasMatches = available.Length > 0;
        var preferred = available.FirstOrDefault(page => page.Name == preferredPage) ?? available.FirstOrDefault();
        if (preferred is null)
            SelectedPage = null;
        else if (SelectedPage != preferred || refreshDetail)
            NavigateToPage(preferred);
    }

    // Only rows backed by a runtime consumer (or explicitly read-only facts)
    // belong here. Placeholder editors never wrote device/project preferences.
    private static IReadOnlyList<SettingsGroup> BuildGroups() =>
    [
        new("通用与外观",
        [
            new("General", "通用",
            [
                new("", [new("语言", "选择此设备的界面语言。", "简体中文", "简体中文", "English", "跟随系统")]),
                new(UsageLimitSettingsGroup,
                [
                    new(AutoResumeLimitedThreadsRow, "用量重置后自动继续原会话，可在各会话中取消。", false),
                    new(SnoozeLimitedThreadsRow, "将会话休眠至用量重置。若要在重置后继续，还需开启自动继续。", false)
                ])
            ]),
            new("Appearance", "外观", [new("", [new("主题", "选择配色主题，也可以跟随系统。", "跟随系统", "跟随系统", "浅色", "深色")])]),
            new(ChatPage, "对话",
            [
                new("", [
                    new(SendSetting, "选择发送草稿的按键。", "Enter", "Enter", SendWithModifier, SendMultilineWithModifier),
                    new(FollowUpSetting, "选择运行期间新消息的处理方式。", "中途引导", "中途引导", "排队"),
                    new(SlashSkillsSetting, "关闭后仍可用 $ 搜索技能。", true),
                    new(ContinueMarkdownListsSetting, "关闭后，换行不会自动添加列表标记。", true),
                    new(ParagraphResponseStreamingSetting, "后续本机会话回复按完整段落展示；短暂停顿后显示余下文字。", false),
                    new(EffortSetting, "在模型按钮上显示推理强度。", true),
                    new(DetailsSetting, "选择工作记录的显示方式。", "折叠", "折叠", "展开"),
                    new(HideToolsSetting, "仅隐藏工作记录中已成功完成的工具调用，不删除历史。", false),
                    new(HideAllSettledToolsRow, HideAllSettledToolsHelp, false) { CanChangeToggle = false },
                    ..(OperatingSystem.IsLinux()
                        ? new SettingRowViewModel[] { new(HoldLocalDictationSetting,
                            "在对话输入框内，按住 Ctrl+Shift+D 录音，松开后在本机转写。", false) }
                        : []),
                    new(VoiceLanguageSetting, "开始录音时锁定本机转写语言。", "auto", "auto",
                        "en", "zh", "fr", "de", "es", "it", "ja", "ko", "pt")
                ])
            ]),
            new("Keybindings", "快捷键",
            [
                new("全局与局部映射", [
                    SettingRowViewModel.Informational("命令面板", OperatingSystem.IsMacOS() ? "⌘⇧P" : "Ctrl+Shift+P"),
                    SettingRowViewModel.Informational("搜索会话", OperatingSystem.IsMacOS() ? "⌘K" : "Ctrl+K"),
                    SettingRowViewModel.Informational("新建会话", OperatingSystem.IsMacOS() ? "⌘N" : "Ctrl+N"),
                    new(SidebarToggleShortcutLabel, OperatingSystem.IsMacOS()
                        ? "使用 ⌘B 展开或收起侧边栏。关闭后仍可使用工具栏按钮。"
                        : "使用 Ctrl+B 展开或收起侧边栏。关闭后仍可使用工具栏按钮。", true),
                    new(ThreadPanelShortcutLabel, OperatingSystem.IsMacOS()
                        ? "将 ⌘⇧B 改为 ⌘⌥⇧B。已有快捷键优先。"
                        : "将 Ctrl+Shift+B 改为 Ctrl+Alt+Shift+B。已有快捷键优先。", false),
                    new("本机终端快捷键", OperatingSystem.IsMacOS()
                        ? @"本机终端面板已打开且焦点在面板外时，⌘\ 左右分屏，⌘⇧N 新建终端。已有快捷键优先。"
                        : @"本机终端面板已打开且焦点在面板外时，Ctrl+\ 左右分屏，Ctrl+Shift+N 新建终端。已有快捷键优先。", false)
                ]),
                BuildPickerShortcutCard()
            ])
        ]),
        new("智能体",
        [
            new("Providers", "智能体提供方", []),
            new("Threads", "线程", [new("会话生命周期", [
                new(WorkspaceDefaultRow, "用于新会话；会话手动选择和项目配置优先。", UseWorkspaceDefault, UseWorkspaceDefault, UseLocalWorkspace, UseWorktreeWorkspace),
                SettingRowViewModel.AutoSettleConfig()
            ])]),
            new("Scheduled Tasks", "定时任务", [])
        ]),
        new("代码", [new("Projects", "项目", [])]),
        new("连接", [
            new(PermissionPage, "共享与访问权限", [new("运行权限", [
                new(PermissionRow, "应用于新会话。", "智能自动", "需审批", "自动接受编辑", "智能自动", "完全访问")
            ])])
        ]),
        new("维护",
        [
            new("Maintenance", "维护", [new("更新", [
                new("检查提供方更新", "联网刷新模型目录，并检查已验证的 CLI 安装渠道。关闭后仍可使用本地目录和缓存。", true)
            ])]),
            new("About", "关于", [
                new("LiberCode", [
                    SettingRowViewModel.DiagnosticDesktopVersion(),
                    SettingRowViewModel.Informational("设置可用性", "仅显示已接入的设置。尚未接入的选项不会改变应用行为，因此不显示编辑控件。")
                ])
            ])
        ]),
        new("信息",
        [
            new("Diagnostics", "诊断",
            [
                new("", [SettingRowViewModel.DiagnosticDesktopVersion()]),
                new("", [SettingRowViewModel.DiagnosticLogLocation(),
                    SettingRowViewModel.Informational("如何解读退出记录",
                        "没有关闭记录不等于崩溃。请按时间和进程 ID 对照系统报告。")])
            ]),
            new("Open source licenses", "开源许可证", [new("", [
                SettingRowViewModel.Informational("T3 Code", "MIT"),
                SettingRowViewModel.Informational("Lucide", "ISC / MIT")
            ])]),
            new("Issues", "议题", [new("", [
                SettingRowViewModel.Informational("议题", "设置中不显示示例议题。请在项目的源码托管页面查看真实议题。")
            ])]),
            BuildUsagePage()
        ])
    ];
}
