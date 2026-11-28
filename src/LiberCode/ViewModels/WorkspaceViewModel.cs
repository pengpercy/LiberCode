using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed record ProjectOption(string Id, string Name, string Device, string Location);
public sealed record ThreadRow(ThreadRecord Thread, bool IsSelected, string Status, bool IsRunning)
{
    public string ProviderGlyphs => string.Join("  ", Thread.ParticipatingDrivers.Select(ProviderPresentation.Glyph));
}

public enum WorkspaceOverlay
{
    None, Search, AddProject, NewThread, Tool
}

public sealed partial class MainWindowViewModel
{
    private readonly HashSet<string> _demoThreads = [];
    private string? _exampleThreadId;
    private string? _exampleTurnId;

    public ObservableCollection<ThreadRecord> Threads { get; } = [];
    public ObservableCollection<ProjectOption> Projects { get; } = [];
    public ObservableCollection<ThreadRow> RecentThreads { get; } = [];
    public ObservableCollection<ThreadRow> RunningThreads { get; } = [];
    public ObservableCollection<ThreadRow> SettledThreads { get; } = [];
    public ObservableCollection<ThreadRow> SearchResults { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverlayOpen), nameof(IsSearchOpen), nameof(IsAddProjectOpen),
        nameof(IsNewThreadOpen), nameof(IsToolOpen), nameof(OverlayTitle))]
    private WorkspaceOverlay _overlay;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverlayTitle))]
    private string _toolName = "";

    [ObservableProperty]
    private string _toolDescription = "";

    [ObservableProperty]
    private string _searchQuery = "";

    [ObservableProperty]
    private bool _hasSearchResults;

    [ObservableProperty]
    private bool _isRunningSectionOpen = true;

    [ObservableProperty]
    private bool _isSettledSectionOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCreateThread))]
    private ProjectOption? _newThreadProject;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCreateThread))]
    private ProviderInstanceInfo? _newThreadProvider;

    [ObservableProperty]
    private string _newThreadPrompt = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProjectFormOpen))]
    private string _projectAction = "";

    [ObservableProperty]
    private string _projectLocation = "";

    [ObservableProperty]
    private string _projectFeedback = "";

    public bool CanCreateThread => NewThreadProject is not null && NewThreadProvider?.Models.Count > 0;
    public IEnumerable<ProviderInstanceInfo> SessionProviders => Providers.Where(provider => provider.Models.Count > 0);
    public bool IsOverlayOpen => Overlay != WorkspaceOverlay.None;
    public bool IsSearchOpen => Overlay == WorkspaceOverlay.Search;
    public bool IsAddProjectOpen => Overlay == WorkspaceOverlay.AddProject;
    public bool IsNewThreadOpen => Overlay == WorkspaceOverlay.NewThread;
    public bool IsToolOpen => Overlay == WorkspaceOverlay.Tool;
    public bool IsProjectFormOpen => ProjectAction.Length > 0;
    public string OverlayTitle => Overlay switch
    {
        WorkspaceOverlay.Search => "搜索会话",
        WorkspaceOverlay.AddProject => "添加项目",
        WorkspaceOverlay.NewThread => "新建会话",
        WorkspaceOverlay.Tool => ToolName,
        _ => ""
    };

    partial void OnSearchQueryChanged(string value) => UpdateSearchResults();

    [RelayCommand]
    private void OpenSearch()
    {
        SearchQuery = "";
        UpdateSearchResults();
        Overlay = WorkspaceOverlay.Search;
    }

    [RelayCommand]
    private void OpenAddProject()
    {
        ProjectAction = "";
        ProjectLocation = "";
        ProjectFeedback = "";
        Overlay = WorkspaceOverlay.AddProject;
    }

    [RelayCommand]
    private void OpenNewThread()
    {
        NewThreadProject = Projects.FirstOrDefault(item => item.Id == ActiveThread?.ProjectId) ?? Projects.FirstOrDefault();
        NewThreadProvider = SelectedProvider ?? SessionProviders.FirstOrDefault();
        NewThreadPrompt = "";
        Overlay = WorkspaceOverlay.NewThread;
    }

    [RelayCommand]
    private void CloseOverlay() => Overlay = WorkspaceOverlay.None;

    [RelayCommand]
    private void ShowTool(string tool)
    {
        ToolName = tool;
        ToolDescription = tool switch
        {
            "Pull requests" => "当前项目尚未关联 Pull Request。",
            "Issues" => "当前项目尚未关联 Issue。",
            "定时任务" => "当前项目没有定时任务。",
            "用量" => "Codex · 当前会话尚无用量记录。",
            "检查更新" => "LiberCode 0.1.0 · 当前为本地开发构建。",
            _ => ""
        };
        Overlay = WorkspaceOverlay.Tool;
    }

    [RelayCommand]
    private void ChooseProjectAction(string action)
    {
        ProjectAction = action;
        ProjectLocation = "";
        ProjectFeedback = "";
    }

    [RelayCommand]
    private void AddProject()
    {
        var location = ProjectLocation.Trim().TrimEnd('/', '\\');
        if (location.Length == 0)
        {
            ProjectFeedback = "请输入项目位置。";
            return;
        }

        if (ProjectAction == "克隆远程仓库" && !Uri.TryCreate(location, UriKind.Absolute, out _) && !location.Contains(':'))
        {
            ProjectFeedback = "请输入仓库 URL 或 Git SSH 地址。";
            return;
        }

        var name = location.Split('/', '\\', ':')[^1];
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) && name.Length > 4)
            name = name[..^4];

        var existing = Projects.FirstOrDefault(item => item.Location == location);
        if (existing is null)
        {
            existing = new ProjectOption(Guid.NewGuid().ToString("N"), name, "local", location);
            Projects.Add(existing);
        }
        OpenNewThread();
        NewThreadProject = existing;
    }

    [RelayCommand]
    private void SelectThread(ThreadRecord thread)
    {
        ActiveThread = thread;
        CloseOverlay();
    }

    [RelayCommand]
    private void NewThread()
    {
        var project = NewThreadProject;
        var provider = NewThreadProvider ?? SelectedProvider;
        var model = provider == SelectedProvider ? SelectedModel : provider?.Models.FirstOrDefault();
        if (project is null || provider is null || model is null)
            return;

        var effort = model == SelectedModel ? SelectedEffort : model.DefaultEffort;
        var selection = new ModelSelection(provider.InstanceId, provider.Driver, model.Id, effort);
        var prompt = NewThreadPrompt.Trim();
        var title = prompt.Length == 0 ? "新会话" : prompt.Split('\n', 2)[0];
        if (title.Length > 48)
            title = title[..48] + "…";

        var created = _engine.CreateThread(project.Id, project.Name, title, selection, DefaultRuntimeMode);
        Threads.Insert(0, created);
        ActiveThread = created;
        ComposerText = prompt;
        CloseOverlay();
    }

    private ThreadRow ToThreadRow(ThreadRecord thread)
    {
        var label = thread.Status switch
        {
            ThreadStatus.Waiting => "等待审批",
            ThreadStatus.Running => "运行中",
            ThreadStatus.Queued => "排队中",
            _ => thread.UpdatedRelative
        };
        return new ThreadRow(thread, thread.ThreadId == ActiveThread?.ThreadId, label, IsRunning(thread));
    }

    private void UpdateThreadRows()
    {
        RecentThreads.Clear();
        RunningThreads.Clear();
        SettledThreads.Clear();
        foreach (var thread in Threads.OrderByDescending(item => item.IsPinned))
        {
            var group = thread.IsSettled ? SettledThreads : IsRunning(thread) ? RunningThreads : RecentThreads;
            group.Add(ToThreadRow(thread));
        }
        UpdateSearchResults();
    }

    private void UpdateSearchResults()
    {
        var term = SearchQuery.Trim();
        SearchResults.Clear();
        if (term.Length > 0 && _engine is LiberCode.Core.Persistence.SqliteOrchestrationEngine sqlite)
        {
            var matchedIds = sqlite.SearchThreads(term).Select(t => t.ThreadId).ToHashSet(StringComparer.Ordinal);
            foreach (var thread in Threads.Where(t => matchedIds.Contains(t.ThreadId)))
                SearchResults.Add(ToThreadRow(thread));
            HasSearchResults = SearchResults.Count > 0;
            return;
        }

        foreach (var thread in Threads)
        {
            if (term.Length == 0 || thread.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                thread.ProjectName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                thread.Turns.Any(turn => turn.UserMessage.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    turn.AssistantMarkdown.Contains(term, StringComparison.OrdinalIgnoreCase)))
                SearchResults.Add(ToThreadRow(thread));
        }
        HasSearchResults = SearchResults.Count > 0;
    }

    private void LoadWorkspace()
    {
        var threads = _engine.ListThreads();
        if (threads.Count == 0)
            threads = CreateDemoThreads();

        foreach (var thread in threads)
            Threads.Add(thread);
        foreach (var group in threads.DistinctBy(thread => thread.ProjectId))
            Projects.Add(new ProjectOption(group.ProjectId, group.ProjectName, group.DeviceLabel, ""));
        if (Projects.Count == 0)
            Projects.Add(new ProjectOption("libercode", "LiberCode", "local", ""));

        ActiveThread = Threads.FirstOrDefault(thread => thread.ThreadId == _exampleThreadId) ?? Threads.FirstOrDefault();
        UpdateThreadRows();
    }

    private IReadOnlyList<ThreadRecord> CreateDemoThreads()
    {
        var codex = new ModelSelection("codex", ProviderDriverKind.Codex, "gpt-6.2-sol", "High");
        var agy = new ModelSelection("antigravity", ProviderDriverKind.Antigravity, "gemini-4-neon", "Medium");
        var claude = new ModelSelection("claude", ProviderDriverKind.Claude, "claude-sonnet-4-6", "Medium");

        ThreadRecord Example(string project, string title, ModelSelection model, string updated,
            ThreadStatus status = ThreadStatus.Completed, bool settled = false, bool pinned = false)
        {
            var thread = _engine.CreateThread(project.ToLowerInvariant().Replace(' ', '-'), project, title, model);
            _demoThreads.Add(thread.ThreadId);
            return thread with { DeviceLabel = project == "Local Tools" ? "local" : "station", Status = status,
                UpdatedRelative = updated, IsSettled = settled, IsPinned = pinned };
        }

        var history = Example("LiberCode", "会话记录原子写入", codex, "15 分钟", ThreadStatus.Waiting);
        _exampleThreadId = history.ThreadId;
        var first = _engine.AppendTurn(history.ThreadId, "取消时会保留上一次会话记录吗？",
            "会。取消发生在事务提交前时，读取仍返回上一次提交的会话记录。", codex);
        var latest = _engine.AppendTurn(history.ThreadId, "先完成会话记录原子写入，再跑回归测试。",
            DemoConversation.Markdown, codex, DemoConversation.Activities, DemoConversation.Files);
        _exampleTurnId = latest.TurnId;
        history = history with
        {
            Turns = [first with { Timestamp = "10:44" }, latest with { Timestamp = "10:46", WorkedDurationLabel = "工作了 1 分 24 秒" }]
        };

        var packaging = Example("KeeDesk", "验证 macOS 打包", agy, "3 小时", pinned: true);
        var packagingTurn = _engine.AppendTurn(packaging.ThreadId, "核对 arm64 和 x64 的打包流程。",
            "已核对 `package.osx-app.sh` 中的架构检查和签名步骤。", agy);

        return
        [
            Example("LiberCode", "检查模型选择器", codex, "7 小时", pinned: true),
            packaging with { Turns = [packagingTurn] },
            Example("Local Tools", "整理命令输出", claude, "5 小时"),
            Example("LiberCode", "改善文件引用预览", agy, "7 小时"),
            Example("KeeDesk", "检查 ARM64 构建", codex, "1 天"),
            Example("Release Tools", "整理发布说明", claude, "3 天"),
            Example("Local Tools", "依赖检查", claude, "3 分钟", ThreadStatus.Running),
            history,
            Example("LiberCode", "整理测试摘要", codex, "2 天", settled: true),
            Example("KeeDesk", "更新打包说明", agy, "4 天", settled: true)
        ];
    }
}
