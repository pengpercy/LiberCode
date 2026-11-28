using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class SettingsPage(string name, string label, string glyph, IBrush iconBrush, IReadOnlyList<SettingsCard> cards)
    : ViewModelBase
{
    public SettingsPage(string name, string label, string glyph, string color, IReadOnlyList<SettingsCard> cards)
        : this(name, label, glyph, Brush.Parse(color), cards) { }

    public string Name { get; } = name;
    public string Label { get; } = label;
    public string Glyph { get; } = glyph;
    public IBrush IconBrush { get; } = iconBrush;
    public IReadOnlyList<SettingsCard> Cards { get; } = cards;

    [ObservableProperty]
    private bool _isSelected;
}
public sealed record SettingsGroup(string Name, IReadOnlyList<SettingsPage> Pages);
public sealed record SettingsCard(string Title, IReadOnlyList<SettingRowViewModel> Rows);
public sealed record SettingsProvider(ProviderInstanceInfo Instance, string Glyph)
{
    public IBrush IconBrush => Brush.Parse(Instance.Driver switch
    {
        ProviderDriverKind.Codex => "#46699D",
        ProviderDriverKind.Claude => "#A75A42",
        ProviderDriverKind.Antigravity => "#884DB6",
        ProviderDriverKind.AcpRegistry => "#397D8C",
        ProviderDriverKind.Kiro => "#6958AB",
        _ => "#5D6C81"
    });

    public string Status => !Instance.IsAvailable ? "安装" : !Instance.IsAuthenticated ? "登录" : "就绪";
}

public sealed partial class SettingRowViewModel : ViewModelBase
{
    private readonly string _defaultValue;
    private readonly bool _defaultEnabled;

    public string Name { get; }
    public string Description { get; }
    public IReadOnlyList<string> Options { get; }
    public bool IsChoice => Options.Count > 0;
    public bool IsToggle { get; }
    public bool IsText => !IsChoice && !IsToggle;

    [ObservableProperty]
    private string _value;

    [ObservableProperty]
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
    private readonly Dictionary<string, IReadOnlyList<SettingsGroup>> _scopes;
    private readonly IReadOnlyList<SettingsProvider> _allProviders;
    private readonly Dictionary<(string Scope, string Instance), string> _providerPaths = [];
    private readonly Dictionary<string, bool> _workProviderEnabledByScope = [];

    public string[] Scopes { get; } = ["Device", "Environment", "Project", "Checkout"];
    public ObservableCollection<SettingsGroup> VisibleGroups { get; } = [];
    public ObservableCollection<SettingsCard> VisibleCards { get; } = [];
    public ObservableCollection<SettingsProvider> VisibleProviders { get; } = [];

    [ObservableProperty]
    private SettingsPage? _selectedPage;

    [ObservableProperty]
    private string _scope = "Device";

    [ObservableProperty]
    private string _search = "";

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
    private bool _isWorkProviderEnabled = true;

    public SettingsProvider? CodexProvider => _allProviders.FirstOrDefault(item => item.Instance.Driver == ProviderDriverKind.Codex);
    public bool ShowConfiguredInstances => string.IsNullOrWhiteSpace(Search) || "Codex Personal Work".Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase);
    public bool IsProvidersPage => SelectedPage?.Name == "Providers";
    public bool HasSelectedProvider => SelectedProvider is not null;
    public bool IsDeviceScope => Scope == "Device";
    public bool IsEnvironmentScope => Scope == "Environment";
    public bool IsProjectScope => Scope == "Project";
    public bool IsCheckoutScope => Scope == "Checkout";

    public SettingsViewModel(IReadOnlyList<ProviderInstanceInfo> providers)
    {
        _allProviders = providers.Select(provider => new SettingsProvider(provider, ProviderPresentation.Glyph(provider.Driver))).ToArray();
        var groups = BuildGroups();
        _scopes = Scopes.ToDictionary(scope => scope, _ => CopyGroups(groups));
        FindDeviceRow("Appearance", "外观模式").PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingRowViewModel.Value))
                DeviceTheme = FindDeviceRow("Appearance", "外观模式").Value;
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

    private SettingRowViewModel FindDeviceRow(string page, string row) => _scopes["Device"].SelectMany(group => group.Pages)
        .First(item => item.Name == page).Cards.SelectMany(card => card.Rows).First(item => item.Name == row);

    private static IReadOnlyList<SettingsGroup> CopyGroups(IReadOnlyList<SettingsGroup> groups) => groups.Select(group =>
        group with
        {
            Pages = group.Pages.Select(page => new SettingsPage(page.Name, page.Label, page.Glyph, page.IconBrush,
                page.Cards.Select(card => card with { Rows = card.Rows.Select(row => row.Copy()).ToArray() }).ToArray())).ToArray()
        }).ToArray();

    partial void OnSelectedPageChanged(SettingsPage? oldValue, SettingsPage? newValue)
    {
        if (oldValue is not null)
            oldValue.IsSelected = false;
        if (newValue is not null)
            newValue.IsSelected = true;
        OnPropertyChanged(nameof(IsProvidersPage));
        SelectedProvider = null;
        RefreshCards();
    }

    partial void OnSelectedProviderChanged(SettingsProvider? value)
    {
        OnPropertyChanged(nameof(HasSelectedProvider));
        ProviderPath = value is null ? "" : _providerPaths.GetValueOrDefault((Scope, value.Instance.InstanceId),
            value.Instance.Driver == ProviderDriverKind.Codex ? "/opt/homebrew/bin/codex" : "");
        ProviderFeedback = "";
    }

    partial void OnScopeChanged(string value)
    {
        OnPropertyChanged(nameof(IsDeviceScope));
        OnPropertyChanged(nameof(IsEnvironmentScope));
        OnPropertyChanged(nameof(IsProjectScope));
        OnPropertyChanged(nameof(IsCheckoutScope));
        IsWorkProviderEnabled = _workProviderEnabledByScope.GetValueOrDefault(Scope, true);
        RefreshPages(SelectedPage?.Name);
    }

    partial void OnIsWorkProviderEnabledChanged(bool value) => _workProviderEnabledByScope[Scope] = value;

    partial void OnSearchChanged(string value)
    {
        OnPropertyChanged(nameof(ShowConfiguredInstances));
        RefreshPages(SelectedPage?.Name);
    }

    public void OpenPage(string name)
    {
        Search = "";
        RefreshPages(name);
    }

    [RelayCommand]
    private void SelectPage(SettingsPage page) => SelectedPage = page;

    [RelayCommand]
    private void SelectScope(string scope) => Scope = scope;

    [RelayCommand]
    private void RestoreDefaults()
    {
        if (SelectedPage is not null)
        {
            foreach (var row in SelectedPage.Cards.SelectMany(card => card.Rows))
                row.Reset();
            if (IsProvidersPage)
            {
                foreach (var key in _providerPaths.Keys.Where(key => key.Scope == Scope).ToArray())
                    _providerPaths.Remove(key);
                IsWorkProviderEnabled = true;
            }
            SelectedProvider = null;
        }
    }

    [RelayCommand]
    private void ConfigureProvider(SettingsProvider? provider) => SelectedProvider = provider;

    [RelayCommand]
    private void RefreshDetection() => ProviderFeedback = "已刷新当前环境的提供方目录。";

    [RelayCommand]
    private void SaveProvider()
    {
        if (SelectedProvider is not { } provider)
            return;
        _providerPaths[(Scope, provider.Instance.InstanceId)] = ProviderPath.Trim();
        ProviderFeedback = "已保存当前作用域中的配置预览。";
    }

    private void RefreshPages(string? preferredPage)
    {
        var term = Search.Trim();
        VisibleGroups.Clear();
        foreach (var group in _scopes[Scope])
        {
            var pages = group.Pages.Where(page => PageMatches(page, term) ||
                page.Cards.SelectMany(card => card.Rows).Any(row => row.Matches(term)) ||
                page.Name == "Providers" && _allProviders.Any(provider => ProviderMatches(provider, term))).ToArray();
            if (pages.Length > 0)
                VisibleGroups.Add(group with { Pages = pages });
        }
        var available = VisibleGroups.SelectMany(group => group.Pages).ToArray();
        HasMatches = available.Length > 0;
        SelectedPage = available.FirstOrDefault(page => page.Name == preferredPage) ?? available.FirstOrDefault();
        RefreshCards();
    }

    private void RefreshCards()
    {
        VisibleCards.Clear();
        VisibleProviders.Clear();
        if (SelectedPage is not { } page)
            return;

        var term = Search.Trim();
        var showPage = PageMatches(page, term);
        foreach (var card in page.Cards)
        {
            var rows = showPage ? card.Rows : card.Rows.Where(row => row.Matches(term)).ToArray();
            if (rows.Count > 0)
                VisibleCards.Add(card with { Rows = rows });
        }
        if (page.Name == "Providers")
        {
            foreach (var provider in _allProviders.Where(item => showPage || ProviderMatches(item, term)))
                VisibleProviders.Add(provider);
        }
    }

    private static bool PageMatches(SettingsPage page, string term) => page.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
        || page.Label.Contains(term, StringComparison.OrdinalIgnoreCase);

    private static bool ProviderMatches(SettingsProvider provider, string term) =>
        provider.Instance.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
        || provider.Instance.Subtitle.Contains(term, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<SettingsGroup> BuildGroups()
    {
        const string Blue = "#3D72BA";
        const string Gray = "#5D6C81";
        const string Violet = "#7659AE";
        const string Green = "#428365";
        const string Rust = "#A76043";
        const string Teal = "#3A7F88";

        return
        [
            new("通用与外观",
            [
                new("General", "通用", "⚙", Gray,
                [
                    new("通知",
                    [
                        new("会话通知", "会话完成、失败或需要审批时发送系统通知。", "关闭", "关闭", "需要审批时", "所有会话"),
                        new("应用内通知", "应用在前台时显示其他会话的状态提示。", false)
                    ]),
                    new("侧边栏",
                    [
                        new("项目分组", "合并显示不同环境中的同一仓库。", true),
                        new("项目排序", "按最近一条用户消息对项目排序。", "最近消息", "最近消息", "项目名称"),
                        new("运行中分组", "运行中的会话收起到独立分组。", true)
                    ]),
                    new("确认操作",
                    [
                        new("取消置顶确认", "取消置顶前询问。", false),
                        new("归档确认", "需要确认后再归档会话。", false),
                        new("删除确认", "删除会话及聊天记录前询问。", true),
                        new("终端关闭确认", "关闭终端前检查是否还有运行中的进程。", true),
                        new("退出快捷键", "选择触发退出的方式。", "长按", "长按", "单按")
                    ]),
                    new("应用",
                    [
                        new("语言", "设置界面显示语言。", "简体中文", "简体中文", "English", "跟随系统"),
                        new("默认编辑器", "从会话详情打开工作区时使用。", "VS Code", "VS Code", "Rider", "Finder"),
                        new("启动行为", "打开应用时恢复工作区。", "恢复上次会话", "恢复上次会话", "打开空工作区"),
                        new("更新通道", "选择应用更新来源。", "稳定版", "稳定版", "预览版")
                    ])
                ]),
                new("Appearance", "外观", "◐", Blue,
                [
                    new("主题",
                    [
                        new("外观模式", "设置浅色或深色主题。", "跟随系统", "跟随系统", "浅色", "深色"),
                        new("强调色", "用于选中状态和主要操作。", "系统蓝", "系统蓝", "青色", "紫色"),
                        new("界面密度", "设置控件和行之间的间距。", "紧凑", "紧凑", "标准", "舒适"),
                        new("字体族", "自定义界面字体。", "系统默认"),
                        new("主题导入", "填写主题文件路径。", "")
                    ])
                ]),
                new("Keybindings", "快捷键", "⌘", Violet,
                [
                    new("全局与局部映射",
                    [
                        new("搜索会话", "全局查找会话。", "⌘K"),
                        new("新建会话", "打开新建会话面板。", "⌘N"),
                        new("冲突检测", "编辑快捷键时检查重复绑定。", true)
                    ])
                ])
            ]),
            new("智能体与对话",
            [
                new("Providers", "智能体提供方", "⇄", Blue,
                [
                    new("提供方设置",
                    [
                        new("自动探测", "启动时检测本机 CLI 与认证状态。", true),
                        new("用量限额监控", "显示已连接提供方的使用情况。", true),
                        new("ACP Registry", "配置兼容 ACP 的智能体。", "默认", "默认", "自定义")
                    ])
                ]),
                new("Chat", "对话", "▤", Green,
                [
                    new("Composer",
                    [
                        new("默认提供方", "新会话默认使用的智能体。", "Codex", "Codex", "Claude", "Antigravity"),
                        new("默认模型", "为新会话预选模型。", "GPT-6.2 Sol"),
                        new("默认推理强度", "应用于支持推理强度的模型。", "High", "Low", "Medium", "High"),
                        new("发送快捷键", "选择发送消息的键盘操作。", "⌘Enter", "Enter", "⌘Enter"),
                        new("折叠代码块", "自动折叠较长的 Markdown 代码。", false)
                    ])
                ]),
                new("Threads", "线程", "▦", Blue,
                [
                    new("会话生命周期",
                    [
                        new("自动命名", "用首条用户消息生成会话名称。", true),
                        new("自动收尾", "归档长时间未活动的会话。", false),
                        new("空闲压缩", "空闲时压缩对话上下文。", false),
                        new("后台活动档位", "控制后台会话活动。", "标准", "受限", "标准", "持续")
                    ])
                ]),
                new("Voice", "语音", "♩", Rust,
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
                new("Projects", "项目", "▱", Blue,
                [
                    new("项目设置",
                    [
                        new("跟踪文件夹", "监视路径下的工作区。", ""),
                        new("项目图标与颜色", "管理侧边栏项目标识。", "自动", "自动", "自定义"),
                        new("项目脚本", "开发、测试或检查项目时执行。", "")
                    ])
                ]),
                new("Diffs", "差异视图", "◈", Green,
                [
                    new("差异显示",
                    [
                        new("差异布局", "选择统一或并排视图。", "Unified", "Unified", "Split"),
                        new("忽略空白", "比较内容时忽略仅有空白变化的行。", false),
                        new("行内评论", "在改动旁展示审查评论。", true)
                    ])
                ]),
                new("Worktrees", "工作树", "⑂", Violet,
                [
                    new("创建和清理",
                    [
                        new("工作树根目录", "新建工作树的父目录。", ""),
                        new("从远程分支创建", "默认使用远程分支的最新提交。", true),
                        new("创建后脚本", "工作树创建完成后执行。", ""),
                        new("清理策略", "控制何时删除闲置工作树。", "手动", "手动", "会话归档时")
                    ])
                ]),
                new("Source Control", "源码托管", "⌘", Blue,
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
                new("Browser", "内嵌预览", "◎", Blue,
                [
                    new("预览设置",
                    [
                        new("默认预览端口", "用于本地网页预览。", "5173"),
                        new("浏览器 Profile", "选用浏览器数据配置。", "默认"),
                        new("设备预设", "用于预览的视口尺寸。", "桌面", "桌面", "手机", "平板")
                    ])
                ]),
                new("Devices", "移动设备", "▯", Gray,
                [
                    new("模拟器",
                    [
                        new("探测 iOS Simulator", "发现当前宿主机上的 iOS Simulator。", true),
                        new("探测 Android Emulator", "发现当前宿主机上的 Android Emulator。", true),
                        new("agent-device 路径", "设备工具可执行文件的位置。", "")
                    ])
                ]),
                new("Scheduled Tasks", "定时任务", "◷", Rust,
                [
                    new("计划与触发",
                    [
                        new("任务触发方式", "为新任务预选运行时间类型。", "Interval", "Interval", "Fixed Time", "Once", "Webhook"),
                        new("验证 Webhook 签名", "检查 HMAC 签名后接受任务。", true),
                        new("过滤规则", "限制可触发任务的事件。", "")
                    ])
                ]),
                new("SnapShot", "屏幕捕获", "▣", Violet,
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
                new("Connections", "远程环境", "↔", Teal,
                [
                    new("远程宿主机",
                    [
                        new("连接方式", "用于配对远程环境。", "SSH", "SSH", "Tailscale", "Linked Environments"),
                        new("主机地址", "填写主机名或网络地址。", "")
                    ])
                ]),
                new("Access", "访问与权限", "♢", Gray,
                [
                    new("运行权限",
                    [
                        new("默认权限模式", "应用于新会话。", "智能自动", "需审批", "自动接受编辑", "智能自动", "完全访问"),
                        new("命令策略", "指定允许或拒绝执行的命令。", ""),
                        new("Guest Share", "允许访客访问共享会话。", false)
                    ])
                ]),
                new("Secrets", "密钥管理", "⚿", Rust,
                [
                    new("凭据存储",
                    [
                        new("密钥提供方", "选择系统凭据存储或 1Password。", "系统凭据存储", "系统凭据存储", "1Password")
                    ])
                ])
            ]),
            new("维护",
            [
                new("Archived", "归档", "▣", Gray,
                [
                    new("归档会话",
                    [
                        new("归档搜索", "按项目或会话名称匹配。", ""),
                        new("显示已归档项目", "在检索结果中包含已归档项目。", true)
                    ])
                ]),
                new("Maintenance", "维护与诊断", "✦", Teal,
                [
                    new("存储与日志",
                    [
                        new("日志级别", "控制诊断日志详细程度。", "Info", "Info", "Debug", "Error"),
                        new("日志导出目录", "保存 Diagnostics 日志的位置。", ""),
                        new("启动时清理缓存", "移除过期的临时文件。", true)
                    ])
                ]),
                new("Labs", "实验室", "⚗", Violet,
                [
                    new("实验性功能",
                    [
                        new("Linked Environments", "启用远程配对预览。", false),
                        new("HTML Render", "启用内联 HTML 预览。", false),
                        new("高级编排", "显示额外的智能体编排控件。", false)
                    ])
                ]),
                new("About", "关于", "ⓘ", Blue,
                [
                    new("LiberCode",
                    [
                        new("更新通道", "当前版本 0.1.0 · 本地开发构建。", "稳定版", "稳定版", "预览版"),
                        new("开源许可证", "查看随构建发布的第三方许可信息。", "Open Source Licenses")
                    ])
                ])
            ])
        ];
    }
}
