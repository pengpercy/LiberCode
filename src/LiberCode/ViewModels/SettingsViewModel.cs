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
    public bool SupportsScope => Name is "Providers" or "Threads" or "Voice" or "Browser" or "Devices" or "Source Control" or "Worktrees" or "Maintenance" or "Labs" or "Secrets" or "Archived" or "Diagnostics";
    public bool IsKeybindingsSection => Name == "Keybindings";
    public bool IsProviderSection => Name == "Providers";
    public bool IsProjectSection => Name == "Projects";
    public bool IsScheduledTasksSection => Name == "Scheduled Tasks";
    // The worktree page scopes to checkouts instead of projects and environments.
    public bool UsesCheckoutScope => Name is "Worktrees";
    public bool IsEmpty => Cards.Count == 0 && !IsProjectSection && !IsProviderSection && !IsScheduledTasksSection;

    internal void RefreshLanguage() => OnPropertyChanged(nameof(Heading));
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

    public bool IsConnected => Instance.IsAvailable && Instance.IsAuthenticated;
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
public sealed record SettingsMenuOption(string Label, string Value, string Icon, bool IsSelected, SettingRowViewModel? Owner = null);

public sealed partial class SettingRowViewModel : ViewModelBase
{
    private readonly string _defaultValue;
    private readonly bool _defaultEnabled;

    public string Name { get; }
    public string Description { get; }
    public IReadOnlyList<string> Options { get; }
    public bool IsChoice => Options.Count > 0;
    public bool IsComboBox => IsChoice && !IsMenu;
    public bool IsToggle { get; }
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

    internal static SettingRowViewModel Informational(string name, string description) =>
        new(name, description) { IsInformational = true };

    internal void SetInformationalHelp(string format, params object[] arguments)
    {
        _informationalHelp = (format, arguments);
        OnPropertyChanged(nameof(Help));
    }

    [ObservableProperty]
    private bool _isSearchMatch;
    public bool IsModified => IsToggle ? IsEnabled != _defaultEnabled : Value != _defaultValue;
    public IReadOnlyList<string> DisplayOptions => Options.Select(UiText.T).ToArray();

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

    partial void OnValueChanged(string value) => OnPropertyChanged(nameof(MenuOptions));

    public string DisplayValue
    {
        get => UiText.T(Value);
        set
        {
            if (value is not null)
                Value = Options.FirstOrDefault(option => UiText.T(option) == value) ?? value;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModified), nameof(DisplayValue))]
    private string _value;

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
    private const string SendSetting = "发送消息";
    private const string FollowUpSetting = "跟进消息";
    private const string EffortSetting = "显示推理强度";
    private const string DetailsSetting = "工具调用详情";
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
    internal ComposerPreferences ReadComposerPreferences() => new(
        FindDeviceRow(ChatPage, SendSetting).Value switch
        {
            SendWithModifier => ComposerSendShortcut.ModifierAlways,
            SendMultilineWithModifier => ComposerSendShortcut.ModifierForMultiline,
            _ => ComposerSendShortcut.Enter
        },
        FindDeviceRow(ChatPage, FollowUpSetting).Value == "中途引导" ? ComposerFollowUp.Steer : ComposerFollowUp.Queue,
        ShowEffort,
        ExpandToolDetails);

    internal void BindComposerPreferences(ComposerPreferences saved, Action<ComposerPreferences> save)
    {
        var send = FindDeviceRow(ChatPage, SendSetting);
        var followUp = FindDeviceRow(ChatPage, FollowUpSetting);
        var effort = FindDeviceRow(ChatPage, EffortSetting);
        var details = FindDeviceRow(ChatPage, DetailsSetting);
        send.Value = saved.SendShortcut switch
        {
            ComposerSendShortcut.ModifierAlways => SendWithModifier,
            ComposerSendShortcut.ModifierForMultiline => SendMultilineWithModifier,
            _ => "Enter"
        };
        followUp.Value = saved.FollowUp == ComposerFollowUp.Steer ? "中途引导" : "排队";
        effort.IsEnabled = saved.ShowEffort;
        details.Value = saved.ExpandToolDetails ? "展开" : "折叠";

        // Initialize all four rows before subscribing so restoring a saved value
        // cannot replace the remaining settings with their defaults on startup.
        foreach (var row in new[] { send, followUp, effort, details })
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == (row.IsToggle ? nameof(SettingRowViewModel.IsEnabled) : nameof(SettingRowViewModel.Value)))
                    save(ReadComposerPreferences());
            };
    }

    internal bool RequiresComposerSendModifier(string? prompt) => ReadComposerPreferences().RequiresSendModifier(prompt);
    public bool ShowEffort => FindDeviceRow(ChatPage, EffortSetting).IsEnabled;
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
            RefreshPages(SelectedPage?.Name, refreshDetail: true);
            LanguageChanged?.Invoke();
        };

        FindDeviceRow("Appearance", "主题").PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingRowViewModel.Value))
                DeviceTheme = FindDeviceRow("Appearance", "主题").Value;
        };
        FindDeviceRow(ChatPage, EffortSetting).PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingRowViewModel.IsEnabled))
                OnPropertyChanged(nameof(ShowEffort));
        };
        FindDeviceRow("Access", "默认权限模式").PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingRowViewModel.Value))
                DefaultPermission = FindDeviceRow("Access", "默认权限模式").Value switch
                {
                    "需审批" => RuntimeMode.ApprovalRequired,
                    "自动接受编辑" => RuntimeMode.AutoAcceptEdits,
                    "完全访问" => RuntimeMode.FullAccess,
                    _ => RuntimeMode.Auto
                };
        };
        OpenPage("General");
    }

    private SettingRowViewModel FindDeviceRow(string page, string row) => _deviceGroups.SelectMany(group => group.Pages)
        .First(item => item.Name == page).Cards.SelectMany(card => card.Rows).First(item => item.Name == row);

    partial void OnSelectedPageChanged(SettingsPage? oldValue, SettingsPage? newValue)
    {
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
        if (newValue?.IsScheduledTasksSection == true && ScheduledTasks is { } scheduled)
            _ = scheduled.RefreshAsync();
        if (newValue?.Name == UsagePage)
            _ = RefreshLocalUsageAsync();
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
        SelectedPage = page;
        NavigateRequested?.Invoke(page);
    }

    public void RestoreDefaults(SettingsPage page)
    {
        // Each anchor resets its own section in the current scope.
        foreach (var row in page.Cards.SelectMany(card => card.Rows))
            row.Reset();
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
        foreach (var row in CurrentPages.SelectMany(page => page.Cards).SelectMany(card => card.Rows))
            row.IsSearchMatch = searching && (row.Matches(term) ||
                row.Heading.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                row.Help.Contains(term, StringComparison.OrdinalIgnoreCase));

        VisibleGroups.Clear();
        foreach (var group in ScopedGroups)
        {
            var pages = group.Pages.Where(page => !searching || PageMatches(page, term) ||
                page.Cards.SelectMany(card => card.Rows).Any(row => row.IsSearchMatch) ||
                page.IsProviderSection && _allProviders.Any(provider => ProviderMatches(provider, term)) ||
                page.IsProjectSection && ProjectSettingsMatch(term)).ToArray();
            if (pages.Length > 0)
                VisibleGroups.Add(group with { Pages = pages });
        }

        var available = VisibleGroups.SelectMany(group => group.Pages).ToArray();
        HasMatches = available.Length > 0;
        var preferred = available.FirstOrDefault(page => page.Name == preferredPage) ?? available.FirstOrDefault();
        if (preferred is null)
            SelectedPage = null;
        else if (SelectedPage != preferred || refreshDetail)
            NavigateToPage(preferred);
    }

    private static bool PageMatches(SettingsPage page, string term) =>
        page.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        page.Label.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        page.Heading.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        page.Cards.Any(card => card.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                              card.Heading.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static bool ProviderMatches(SettingsProvider provider, string term) =>
        provider.Instance.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
        || provider.Instance.Subtitle.Contains(term, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<SettingsGroup> BuildGroups()
    {

        SettingsGroup[] source =
        [
            new("通用与外观",
            [
                new("General", "通用",
                [
                    new("",
                    [
                        new("语言", "选择此设备的界面语言。", "简体中文", "简体中文", "English", "跟随系统"),
                        new("默认编辑器", "用此编辑器打开文件和项目。", "Rider", "VS Code", "Rider", "Finder"),
                        new("通知", "在任务完成或受阻时显示桌面通知。", false),
                        new("更新通道", "选择接收哪些桌面版本。", "稳定版", "稳定版", "预览版")
                    ]),
                    new(UsageLimitSettingsGroup,
                    [
                        new(AutoResumeLimitedThreadsRow, "用量重置后自动继续原会话，可在各会话中取消。", false),
                        new(SnoozeLimitedThreadsRow, "将会话休眠至用量重置。若要在重置后继续，还需开启自动继续。", false)
                    ])
                ]),
                new("Appearance", "外观",
                [
                    new("",
                    [
                        new("主题", "选择配色主题，也可以跟随系统。", "跟随系统", "跟随系统", "浅色", "深色"),
                        new("对话宽度", "设置消息区域的最大宽度。", "舒适", "紧凑", "标准", "舒适"),
                        new("界面字号", "调整标签和控件的字号。", "默认", "紧凑", "默认", "舒适"),
                        new("代码字体", "选择代码块和差异视图的字体。", "系统等宽字体", "系统等宽字体", "Menlo", "Cascadia Mono")
                    ])
                ]),
                new("Keybindings", "快捷键",
                [
                    new("全局与局部映射",
                    [
                        new("搜索会话", "全局查找会话。", "⌘K"),
                        new("新建会话", "打开新建会话面板。", "⌘N"),
                        new("冲突检测", "编辑快捷键时检查重复绑定。", true)
                    ]),
                    BuildPickerShortcutCard()
                ])
            ]),
            new("智能体与对话",
            [
                new("Providers", "智能体提供方",
                [
                    new("提供方设置",
                    [
                        new("自动探测", "启动时检测本机 CLI 与认证状态。", true),
                        new("用量限额监控", "显示已连接提供方的使用情况。", true),
                        new("ACP Registry", "配置兼容 ACP 的智能体。", "默认", "默认", "自定义")
                    ])
                ]),
                new(ChatPage, "对话",
                [
                    new("",
                    [
                        new(SendSetting, "选择发送草稿的按键。", "Enter", "Enter", SendWithModifier, SendMultilineWithModifier),
                        new(FollowUpSetting, "选择运行期间新消息的处理方式。", "中途引导", "中途引导", "排队"),
                        new(EffortSetting, "在模型按钮上显示推理强度。", true),
                        new(DetailsSetting, "选择工作记录的显示方式。", "折叠", "折叠", "展开")
                    ])
                ]),
                new("Threads", "线程",
                [
                    new("会话生命周期",
                    [
                        new(WorkspaceDefaultRow, "用于新会话；会话手动选择和项目配置优先。", UseWorkspaceDefault, UseWorkspaceDefault, UseLocalWorkspace, UseWorktreeWorkspace),
                        new("自动命名", "用首条用户消息生成会话名称。", true),
                        new("自动收尾", "归档长时间未活动的会话。", false),
                        new("空闲压缩", "空闲时压缩对话上下文。", false),
                        new("后台活动档位", "控制后台会话活动。", "标准", "受限", "标准", "持续")
                    ])
                ]),
                new("Voice", "语音",
                [
                    new("语音输入",
                    [
                        new("语音听写", "在 Composer 中启用语音入口。", true),
                        new("语音引擎", "选择系统语音识别或本地模型。", "系统语音", "系统语音", "Whisper"),
                        new("触发快捷键", "启动和暂停语音输入。", "")
                    ])
                ])
            ]),
            new("代码与工作区",
            [
                new("Projects", "项目", []),
                new("Diffs", "差异与拉取请求",
                [
                    new("差异显示",
                    [
                        new("差异布局", "选择统一或并排视图。", "Unified", "Unified", "Split"),
                        new("忽略空白", "比较内容时忽略仅有空白变化的行。", false),
                        new("行内评论", "在改动旁展示审查评论。", true)
                    ])
                ]),
                new("Worktrees", "工作树",
                [
                    new("创建和清理",
                    [
                        new("工作树根目录", "新建工作树的父目录。", ""),
                        new("从远程分支创建", "默认使用远程分支的最新提交。", true),
                        new("创建后脚本", "工作树创建完成后执行。", ""),
                        new("清理策略", "控制何时删除闲置工作树。", "手动", "手动", "会话归档时")
                    ])
                ]),
                new("Source Control", "源码托管与议题",
                [
                    new("仓库与审查",
                    [
                        new("源码托管服务", "选择默认的账号接入服务。", "GitHub", "GitHub", "GitLab", "Bitbucket", "Azure DevOps", "Forgejo"),
                        new("提交风格", "应用于生成的提交描述。", "Conventional Commits", "Conventional Commits", "自由格式"),
                        new("Pull Request 模板", "填写模板或审查指南的路径。", "")
                    ])
                ])
            ]),
            new("工具与自动化",
            [
                new("Browser", "浏览器",
                [
                    new("预览设置",
                    [
                        new("默认预览端口", "用于本地网页预览。", "5173"),
                        new("浏览器 Profile", "选用浏览器数据配置。", "默认"),
                        new("设备预设", "用于预览的视口尺寸。", "桌面", "桌面", "手机", "平板")
                    ])
                ]),
                new("Devices", "设备",
                [
                    new("模拟器",
                    [
                        new("探测 iOS Simulator", "发现当前宿主机上的 iOS Simulator。", true),
                        new("探测 Android Emulator", "发现当前宿主机上的 Android Emulator。", true),
                        new("agent-device 路径", "设备工具可执行文件的位置。", "")
                    ])
                ]),
                new("Scheduled Tasks", "定时任务", []),
                new("SnapShot", "截图",
                [
                    new("捕获",
                    [
                        new("捕获范围", "选择窗口或屏幕区域。", "窗口", "窗口", "区域"),
                        new("附加到 Composer", "将捕获结果添加到正在编辑的消息。", true)
                    ])
                ])
            ]),
            new("连接与安全",
            [
                new("Connections", "环境",
                [
                    new("远程宿主机",
                    [
                        new("连接方式", "用于配对远程环境。", "SSH", "SSH", "Tailscale", "Linked Environments"),
                        new("主机地址", "填写主机名或网络地址。", "")
                    ])
                ]),
                new("Access", "共享与访问权限",
                [
                    new("运行权限",
                    [
                        new("默认权限模式", "应用于新会话。", "智能自动", "需审批", "自动接受编辑", "智能自动", "完全访问"),
                        new("命令策略", "指定允许或拒绝执行的命令。", ""),
                        new("Guest Share", "允许访客访问共享会话。", false)
                    ])
                ]),
                new("Secrets", "密钥",
                [
                    new("凭据存储",
                    [
                        new("密钥提供方", "选择系统凭据存储或 1Password。", "系统凭据存储", "系统凭据存储", "1Password")
                    ])
                ])
            ]),
            new("维护",
            [
                new("Archived", "归档",
                [
                    new("归档会话",
                    [
                        new("归档搜索", "按项目或会话名称匹配。", ""),
                        new("显示已归档项目", "在检索结果中包含已归档项目。", true)
                    ])
                ]),
                new("Maintenance", "维护",
                [
                    new("更新",
                    [
                        new("检查提供方更新", "联网刷新模型目录，并检查已验证的 CLI 安装渠道。关闭后仍可使用本地目录和缓存。", true)
                    ]),
                    new("存储与日志",
                    [
                        new("日志级别", "控制诊断日志详细程度。", "Info", "Info", "Debug", "Error"),
                        new("日志导出目录", "保存诊断日志的位置。", ""),
                        new("启动时清理缓存", "移除过期的临时文件。", true)
                    ])
                ]),
                new("Labs", "实验室",
                [
                    new("实验性功能",
                    [
                        new("Linked Environments", "启用远程配对预览。", false),
                        new("HTML Render", "启用内联 HTML 预览。", false),
                        new("高级编排", "显示额外的智能体编排控件。", false)
                    ])
                ]),
                new("About", "关于",
                [
                    new("LiberCode",
                    [
                        new("更新通道", "选择接收哪些桌面版本。", "稳定版", "稳定版", "预览版"),
                        new("开源许可证", "查看随构建发布的第三方许可信息。", "Open Source Licenses")
                    ])
                ])
            ])
        ];
        var pages = source.SelectMany(group => group.Pages).ToDictionary(page => page.Name);
        pages.Add("Diagnostics", new SettingsPage("Diagnostics", "诊断",
            [
                new("", [SettingRowViewModel.DiagnosticDesktopVersion(), new("环境", "连接状态和提供方可用性。", "station")]),
                new("", [SettingRowViewModel.DiagnosticLogLocation(),
                    SettingRowViewModel.Informational("如何解读退出记录",
                        "没有关闭记录不等于崩溃。请按时间和进程 ID 对照系统报告。")])
            ]));
        pages.Add("Open source licenses", new SettingsPage("Open source licenses", "开源许可证",
            [new("", [new("T3 Code", "上游参考源码和供应商图标。", "MIT"), new("Lucide", "界面控件图标。", "ISC / MIT")])]));
        pages.Add("Pull requests", new SettingsPage("Pull requests", "拉取请求",
            [new("", [new("Improve model picker navigation", "LiberCode · #24 · Open", "#24"), new("Validate desktop packaging", "KeeDesk · #118 · Checks passed", "#118")])]));
        pages.Add("Issues", new SettingsPage("Issues", "议题",
            [new("", [new("Restore keyboard focus after selection", "LiberCode · #18 · Open", "#18"), new("Review worktree defaults", "LiberCode · #21 · Open", "#21")])]));
        pages.Add(UsagePage, BuildUsagePage());

        return
        [
            new("通用与外观", [pages["General"], pages["Appearance"], pages["Chat"], pages["Diffs"], pages["Keybindings"], pages["Voice"], pages["SnapShot"]]),
            new("智能体", [pages["Providers"], pages["Threads"], pages["Browser"], pages["Devices"], pages["Scheduled Tasks"]]),
            new("代码", [pages["Projects"], pages["Source Control"], pages["Worktrees"]]),
            new("连接", [pages["Connections"], pages["Access"], pages["Secrets"]]),
            new("维护", [pages["Maintenance"], pages["Labs"], pages["About"], pages["Archived"]]),
            new("信息", [pages["Diagnostics"], pages["Open source licenses"], pages["Pull requests"], pages["Issues"], pages["Usage"]])
        ];
    }
}
