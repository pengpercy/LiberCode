using LiberCode.Providers;
using System.Collections.ObjectModel;
using Avalonia.Data.Converters;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed record ProjectModelOption(string Label, ModelSelection? Selection);
public sealed record ProjectSettingChoice(string Label, string? Value);
public sealed record ProjectLayoutCommand(string Kind, string Command, bool Approved)
{
    public string Label => UiText.T(Kind == "create" ? "创建工作树布局" : "移除工作树布局");
    public string ButtonLabel => UiText.T(Approved ? "撤销批准" : "批准");
    public string Status => UiText.T(Approved ? "已批准" : "等待批准");
}

public sealed record ProjectFolderRow(ProjectFolder Folder, bool IncludedInWorktree)
{
    public string KindLabel => UiText.T(!Folder.Exists ? "路径不存在" : Folder.IsRepository ? "Git 仓库" : "普通文件夹");
    public bool CanTrack => Folder.Source == "workspace" && Folder.Exists;
    public bool CanUntrack => Folder.Source == "tracked";
    public bool CanConfigureWorktree => Folder is { Exists: true, IsRepository: true, Source: "detected" or "tracked" };
}

public static class ProjectActionIcon
{
    public static FuncValueConverter<string, ProjectIconAppearance> Badge { get; } = new(icon =>
        new ProjectIconAppearance(ProjectIconKind.Symbol, icon switch
        {
            "test" => "flask-conical",
            "lint" => "list-checks",
            "configure" => "wrench",
            "build" => "hammer",
            "debug" => "bug",
            _ => "play"
        }));
}

public sealed partial class SettingsViewModel
{
    private bool _loadingProject;
    private int _projectLoad;
    private ProjectFile? _projectFile;
    private string? _actionId;
    private ProjectActionRoute? _actionEditorRoute;
    private sealed class ProjectActionDeleteReview(ProjectOption? project, ProjectActionRoute? route, ProjectAction action)
    {
        public ProjectOption? Project { get; } = project;
        public ProjectActionRoute? Route { get; } = route;
        public ProjectAction Action { get; } = action;
    }

    private ProjectActionDeleteReview? _projectActionDeleteReview;
    public object? ProjectActionDeleteClaim => _projectActionDeleteReview;
    public bool IsProjectActionDeleteReviewOpen => _projectActionDeleteReview is not null;
    public string ProjectActionDeleteReviewText => _projectActionDeleteReview is { } review
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("删除操作“{0}”？"), review.Action.Name)
        : "";

    private void SetProjectActionDeleteReview(ProjectActionDeleteReview? review)
    {
        if (_projectActionDeleteReview == review) return;
        _projectActionDeleteReview = review;
        OnPropertyChanged(nameof(ProjectActionDeleteClaim));
        OnPropertyChanged(nameof(IsProjectActionDeleteReviewOpen));
        OnPropertyChanged(nameof(ProjectActionDeleteReviewText));
    }

    private ProjectOption[] _projectsPendingRemoval = [];
    private ProjectOption? _singleLocalCheckoutRemoval;
    private int? _listedCheckoutRemovalCount;
    internal Func<ProjectOption, int?>? ReadLocalCheckoutRemovalCount { get; set; }
    private ProjectConfiguration _globalProjectActions = new();

    internal event Action<ProjectConfiguration>? GlobalProjectActionsChanged;
    internal event Action<ProjectConfiguration, ProjectConfiguration>? NewGlobalProjectActionSaved;
    internal event Action<ProjectOption, ProjectConfiguration, ProjectConfiguration?>? NewProjectActionSaved;
    internal Func<ProjectOption, CancellationToken, Task<IReadOnlyList<ManagedProjectWorktree>>>? ManagedWorktreeReader { get; set; }
    internal Func<ProjectOption, ManagedProjectWorktree, Task>? WorktreeCleanupRequested { get; set; }
    internal void InitializeGlobalProjectActions(ProjectConfiguration settings) => _globalProjectActions = settings;
    internal IReadOnlyList<ProjectAction> ActionsFor(ProjectOption? project) =>
        project?.Configuration is { } settings && (settings.OverridesActions || settings.Actions.Length > 0)
            ? settings.Actions : _globalProjectActions.Actions;


    internal event Action<ProjectOption, ProjectConfiguration>? ProjectConfigurationChanged;
    internal event Action<IReadOnlyList<ProjectOption>>? ProjectRemovalRequested;
    internal event Action<ProjectOption, ProjectAction>? ProjectActionRequested;

    [ObservableProperty] private IReadOnlyList<ManagedProjectWorktree> _managedWorktrees = [];
    [ObservableProperty] private ManagedProjectWorktree? _worktreePendingCleanup;
    [ObservableProperty] private bool _isCleaningWorktree;
    [ObservableProperty] private bool _cleanupDeletedWorktrees;
    [ObservableProperty] private bool _cleanupIntegratedWorktrees;
    [ObservableProperty] private bool _cleanupUnchangedWorktrees;
    [ObservableProperty] private ProjectSettingChoice? _worktreeIdleRetention;
    [ObservableProperty] private ProjectSettingChoice? _worktreeSettledRetention;

    public IReadOnlyList<ProjectSettingChoice> WorktreeRetentionChoices { get; } =
        new[] { 0, 1, 7, 14, 30, 60, 90 }.Select(days => new ProjectSettingChoice(
            days == 0 ? UiText.T("关闭") : string.Format(UiText.T("{0} 天"), days), days.ToString())).ToArray();

    private CancellationTokenSource? _worktreeQuery;

    internal void RefreshManagedWorktrees()
    {
        _worktreeQuery?.Cancel();
        if (SelectedProject is not { } project || ManagedWorktreeReader is not { } read)
        {
            ManagedWorktrees = [];
            return;
        }
        _ = ReadManagedWorktreesAsync(project, read);
    }

    private async Task ReadManagedWorktreesAsync(ProjectOption project,
        Func<ProjectOption, CancellationToken, Task<IReadOnlyList<ManagedProjectWorktree>>> read)
    {
        using var query = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        _worktreeQuery = query;
        try
        {
            var workspaces = await read(project, query.Token);
            if (SelectedProject == project && _worktreeQuery == query) ManagedWorktrees = workspaces;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or
            InvalidOperationException or System.ComponentModel.Win32Exception or System.Data.Common.DbException)
        {
            if (SelectedProject == project && _worktreeQuery == query && ex is not OperationCanceledException)
                ProjectSettingsFeedback = ex.Message;
        }
        finally { if (_worktreeQuery == query) _worktreeQuery = null; }
    }

    partial void OnCleanupDeletedWorktreesChanged(bool value) =>
        SaveProject(settings => settings with { CleanupDeletedWorktrees = value });

    partial void OnCleanupIntegratedWorktreesChanged(bool value) =>
        SaveProject(settings => settings with { CleanupIntegratedWorktrees = value });

    partial void OnCleanupUnchangedWorktreesChanged(bool value) =>
        SaveProject(settings => settings with { CleanupUnchangedWorktrees = value });

    partial void OnWorktreeIdleRetentionChanged(ProjectSettingChoice? value)
    {
        if (int.TryParse(value?.Value, out var days)) SaveProject(settings => settings with { WorktreeIdleDays = days });
    }

    partial void OnWorktreeSettledRetentionChanged(ProjectSettingChoice? value)
    {
        if (int.TryParse(value?.Value, out var days)) SaveProject(settings => settings with { WorktreeSettledDays = days });
    }

    [RelayCommand]
    private void RequestWorktreeCleanup(ManagedProjectWorktree workspace)
    {
        if (!IsCleaningWorktree) WorktreePendingCleanup = workspace;
    }

    [RelayCommand]
    private void CancelWorktreeCleanup() => WorktreePendingCleanup = null;

    [RelayCommand]
    private async Task ConfirmWorktreeCleanup()
    {
        if (IsCleaningWorktree || SelectedProject is not { } project || WorktreePendingCleanup is not { } workspace ||
            WorktreeCleanupRequested is not { } cleanup) return;
        WorktreePendingCleanup = null;
        IsCleaningWorktree = true;
        ProjectSettingsFeedback = "";
        try
        {
            await cleanup(project, workspace);
            if (SelectedProject == project) ProjectSettingsFeedback = UiText.T("工作树已回收。打开会话并发送消息即可恢复。");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or System.Data.Common.DbException or OperationCanceledException)
        {
            if (SelectedProject == project) ProjectSettingsFeedback = ex.Message;
        }
        finally
        {
            IsCleaningWorktree = false;
            RefreshManagedWorktrees();
        }
    }

    [ObservableProperty] private string _projectNameInput = "";
    [ObservableProperty] private bool _projectPinned;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProjectSettingsFeedback))] private string _projectSettingsFeedback = "";
    public bool HasProjectSettingsFeedback => !string.IsNullOrWhiteSpace(ProjectSettingsFeedback);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProjectFileError))] private string _projectFileError = "";
    public bool HasProjectFileError => !string.IsNullOrWhiteSpace(ProjectFileError);
    [ObservableProperty] private ProjectModelOption? _projectDefaultModel;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEditProjectProviderOverride))]
    private ProjectSettingChoice? _projectProviderOverrideChoice;
    [ObservableProperty] private bool _projectProviderOverrideDisabled;
    private bool _readingProjectProviderOverride;
    public bool CanEditProjectProviderOverride => HasLocalSelectedProject && ProjectProviderOverrideChoice?.Value is { Length: > 0 };
    public ObservableCollection<ProjectSettingChoice> ProjectProviderOverrideChoices { get; } = [];
    [ObservableProperty] private ProjectSettingChoice? _projectWorkspaceMode;
    [ObservableProperty] private ProjectSettingChoice? _projectCheckoutGrouping;
    [ObservableProperty] private string _projectFolderInput = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProjectRemovalDescription))]
    [NotifyPropertyChangedFor(nameof(CanConfirmProjectRemoval))]
    private bool _isProjectRemovalPending;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanDeleteEditedProjectAction))]
    private bool _isProjectActionEditorOpen;
    [ObservableProperty] private string _actionName = "";
    [ObservableProperty] private string _actionCommand = "";
    [ObservableProperty] private string _actionShortcut = "";
    [ObservableProperty] private string _actionIcon = "play";
    [ObservableProperty] private string _actionPreviewUrl = "";
    [ObservableProperty] private bool _actionAutoOpenPreview;
    [ObservableProperty] private bool _actionApproveAutomatic;
    public bool CanApproveProjectLifecycle => SelectedProject is { IsRemote: false } &&
        ProjectLifecycleProcess.IsSupported && (ActionOnWorktreeCreate || ActionOnSettle);
    public bool ShowUnavailableProjectLifecycle => (ActionOnWorktreeCreate || ActionOnSettle) && !CanApproveProjectLifecycle;

    partial void OnActionCommandChanged(string value) => ActionApproveAutomatic = false;
    partial void OnActionOnWorktreeCreateChanged(bool value) => ResetLifecycleApproval();
    partial void OnActionOnSettleChanged(bool value) => ResetLifecycleApproval();
    partial void OnActionStopOnSettleChanged(bool value) => ActionApproveAutomatic = false;
    partial void OnActionRunInBackgroundChanged(bool value) => ActionApproveAutomatic = false;
    partial void OnActionPreviewUrlChanged(string value) => ActionApproveAutomatic = false;
    partial void OnActionAutoOpenPreviewChanged(bool value) => ActionApproveAutomatic = false;
    private void ResetLifecycleApproval()
    {
        ActionApproveAutomatic = false;
        OnPropertyChanged(nameof(CanApproveProjectLifecycle));
        OnPropertyChanged(nameof(ShowUnavailableProjectLifecycle));
    }

    [ObservableProperty] private bool _actionOnWorktreeCreate;
    [ObservableProperty] private bool _actionOnSettle;
    [ObservableProperty] private bool _actionStopOnSettle;
    [ObservableProperty] private bool _actionRunInBackground = true;
    [ObservableProperty] private IReadOnlyList<GitWorktreeEntry> _projectCheckouts = [];
    [ObservableProperty] private IReadOnlyList<ProjectFolderRow> _projectFolders = [];
    [ObservableProperty] private IReadOnlyList<ProjectLayoutCommand> _projectLayoutCommands = [];
    [ObservableProperty] private IReadOnlyList<ProjectAction> _importableProjectActions = [];

    public ObservableCollection<ProjectModelOption> ProjectModelChoices { get; } = [];
    public string ProjectArchiveLabel => UiText.T(SelectedProject?.IsArchived == true ? "取消归档" : "归档项目");
    public IReadOnlyList<ProjectAction> ProjectActions => ActionsFor(SelectedProject);
    public IReadOnlyList<ScopedProjectAction> ProjectActionRows =>
        ProjectActions.Select(action => new ScopedProjectAction(SelectedProject, action, SettingsActionRoute(SelectedProject))).ToArray();
    public bool HasProjectActionOverride => SelectedProject?.Configuration is { } config && (config.OverridesActions || config.Actions.Length > 0);
    public bool CanRunProjectActions => SelectedProject is not null;
    public bool HasRemoteSelectedProject => SelectedProject?.IsRemote == true;
    public bool HasLocalSelectedProject => SelectedProject is { IsRemote: false };
    public string ProjectActionsDescription => UiText.T(SelectedProject is null
        ? "未覆盖操作的项目使用此列表。" : "在此项目的检出或工作树中运行命令。");
    public string ProjectActionsHeading => UiText.T(SelectedProject is null ? "全局操作" : "项目操作");
    public IReadOnlyList<ProjectOption> RegisteredProjectCheckouts => SelectedProject is { } selected
        ? ProjectOptions.Where(project => project.GroupKey == selected.GroupKey).ToArray() : [];
    public bool HasMultipleProjectCheckouts => RegisteredProjectCheckouts.Count > 1;
    public string RemoveProjectLabel => UiText.T(HasMultipleProjectCheckouts ? "移除全部检出" : "移除项目");
    public bool CanConfirmProjectRemoval => IsProjectRemovalPending &&
        (_singleLocalCheckoutRemoval is null || _listedCheckoutRemovalCount is not null);

    public string ProjectRemovalDescription
    {
        get
        {
            if (IsProjectRemovalPending && _singleLocalCheckoutRemoval is { } checkout)
            {
                if (_listedCheckoutRemovalCount is not { } count)
                    return UiText.T("无法核对该检出的会话范围。请取消后重试。");
                var headline = count == 1
                    ? string.Format(UiText.T("移除检出“{0}”并删除其 1 个主会话？"), checkout.Name)
                    : string.Format(UiText.T("移除检出“{0}”并删除其 {1} 个主会话？"), checkout.Name, count);
                return headline + "\n" + string.Format(UiText.T("本地检出路径：{0}"), checkout.Location) + "\n" +
                    UiText.T("归档会话和关联的子会话也会从 LiberCode 删除。其他检出和磁盘文件不受影响。此操作无法撤销。");
            }
            return IsProjectRemovalPending && _projectsPendingRemoval.Length == 1 && HasMultipleProjectCheckouts
                ? string.Format(UiText.T("移除 {0} 及其会话，保留磁盘上的文件。"), _projectsPendingRemoval[0].Location)
                : UiText.T("删除项目条目和会话，保留磁盘上的文件。");
        }
    }

    private void SetCheckoutRemovalCount(int? count)
    {
        _listedCheckoutRemovalCount = count;
        OnPropertyChanged(nameof(ProjectRemovalDescription));
        OnPropertyChanged(nameof(CanConfirmProjectRemoval));
    }

    private int? TryReadCheckoutRemovalCount(ProjectOption checkout)
    {
        if (checkout.IsRemote || !HasMultipleProjectCheckouts ||
            !RegisteredProjectCheckouts.Any(current => ReferenceEquals(current, checkout))) return null;
        try { return ReadLocalCheckoutRemovalCount?.Invoke(checkout); }
        catch (System.Data.Common.DbException) { return null; }
    }
    public bool HasProjectLayoutCommands => ProjectLayoutCommands.Count > 0;
    public bool HasImportableProjectActions => ImportableProjectActions.Count > 0;
    public string[] ProjectActionIcons { get; } = ["play", "test", "lint", "configure", "build", "debug"];
    public IReadOnlyList<ProjectSettingChoice> ProjectWorkspaceChoices =>
        [new(UiText.T("使用默认设置"), null), new(UiText.T("当前检出"), "local"), new(UiText.T("独立工作树"), "worktree")];
    public IReadOnlyList<ProjectSettingChoice> ProjectGroupingChoices =>
        [new(UiText.T("使用默认设置"), null), new(UiText.T("按仓库分组"), "repository"),
         new(UiText.T("按仓库与项目路径分组"), "repository_path"), new(UiText.T("保持独立"), "separate")];

    private static bool ProjectSettingsMatch(string term) =>
        new[] { "项目名称", "项目图标", "归档项目", "默认模型", "工作区", "项目操作", "跟踪文件夹", "检出与分组", "工作树布局", "工作树回收", "导入项目与会话" }
            .Any(label => label.Contains(term, StringComparison.OrdinalIgnoreCase) || UiText.T(label).Contains(term, StringComparison.OrdinalIgnoreCase));

    partial void OnProjectLayoutCommandsChanged(IReadOnlyList<ProjectLayoutCommand> value) => OnPropertyChanged(nameof(HasProjectLayoutCommands));
    partial void OnImportableProjectActionsChanged(IReadOnlyList<ProjectAction> value) => OnPropertyChanged(nameof(HasImportableProjectActions));

    private object? _pendingProjectRestore;

    private void LoadProjectSettings()
    {
        _pendingProjectRestore = null;
        ProjectSettingsFeedback = "";
        ProjectFileError = "";
        ProjectFolderInput = "";
        SetProjectActionDeleteReview(null);
        IsProjectActionEditorOpen = false;
        CancelProjectRemoval();
        _projectFile = null;
        WorktreePendingCleanup = null;
        ManagedWorktrees = [];
        RemoteFolderChoices = [];
        RefreshManagedWorktrees();
        ProjectCheckouts = [];
        ProjectFolders = [];
        var project = SelectedProject;
        ReadProjectFields(project);
        _ = ReadProjectFilesAsync(project, ++_projectLoad);
    }

    private void ReadProjectFields(ProjectOption? project, bool preserveNameEdit = false)
    {
        _loadingProject = true;
        try
        {
            var settings = project?.Configuration;
            if (!preserveNameEdit) ProjectNameInput = project?.Name ?? "";
            ProjectPinned = settings?.Pinned == true;
            CleanupDeletedWorktrees = settings?.CleanupDeletedWorktrees == true;
            CleanupIntegratedWorktrees = settings?.CleanupIntegratedWorktrees == true;
            CleanupUnchangedWorktrees = settings?.CleanupUnchangedWorktrees == true;
            WorktreeIdleRetention = WorktreeRetentionChoices.FirstOrDefault(choice => choice.Value == (settings?.WorktreeIdleDays ?? 0).ToString());
            WorktreeSettledRetention = WorktreeRetentionChoices.FirstOrDefault(choice => choice.Value == (settings?.WorktreeSettledDays ?? 0).ToString());
            ProjectModelChoices.Clear();
            ProjectModelChoices.Add(new(UiText.T("使用默认设置"), null));
            foreach (var provider in _allProviders.Select(entry => entry.Instance))
                foreach (var model in provider.Models)
                    foreach (var effort in model.EffortLevels.Prepend(model.DefaultEffort).Distinct(StringComparer.Ordinal))
                    {
                        var label = $"{provider.DisplayName} · {model.Label}";
                        if (effort.Length > 0) label += $" · {UiText.T(effort)}";
                        ProjectModelChoices.Add(new(label, new(provider.InstanceId, provider.Driver, model.Id, effort)));
                    }
            if (settings?.DefaultModel is { } saved && FindProjectModel(saved) is null)
                ProjectModelChoices.Add(new($"{saved.InstanceId} · {saved.ModelId} · {saved.Effort}", saved));
            ProjectDefaultModel = FindProjectModel(settings?.DefaultModel);
            var priorOverride = ProjectProviderOverrideChoice?.Value;
            ProjectProviderOverrideChoices.Clear();
            if (project is { IsRemote: false })
                foreach (var provider in _allProviders.Select(entry => entry.Instance)
                             .Where(item => string.IsNullOrEmpty(item.Configuration?.RemoteHost)))
                    ProjectProviderOverrideChoices.Add(new($"{provider.DisplayName} · {provider.InstanceId}", provider.InstanceId));
            ProjectProviderOverrideChoice = ProjectProviderOverrideChoices.FirstOrDefault(choice => choice.Value == priorOverride);
            LoadProjectProviderOverride();
            OnPropertyChanged(nameof(CanEditProjectProviderOverride));
            ProjectWorkspaceMode = ProjectWorkspaceChoices.FirstOrDefault(choice => choice.Value == settings?.Workspace) ?? ProjectWorkspaceChoices[0];
            ProjectCheckoutGrouping = ProjectGroupingChoices.FirstOrDefault(choice => choice.Value == settings?.CheckoutGrouping) ?? ProjectGroupingChoices[0];
        }
        finally { _loadingProject = false; }
        UpdateProjectDetails();
    }

    private ProjectModelOption? FindProjectModel(ModelSelection? selection) => ProjectModelChoices.FirstOrDefault(choice =>
        choice.Selection?.InstanceId == selection?.InstanceId && choice.Selection?.ModelId == selection?.ModelId &&
        choice.Selection?.Effort == selection?.Effort);

    internal void RefreshProjectModels()
    {
        if (SelectedProject is not null) ReadProjectFields(SelectedProject);
    }

    internal void RefreshProjectCheckouts()
    {
        OnPropertyChanged(nameof(RegisteredProjectCheckouts));
        OnPropertyChanged(nameof(HasMultipleProjectCheckouts));
        OnPropertyChanged(nameof(RemoveProjectLabel));
        OnPropertyChanged(nameof(ProjectRemovalDescription));
    }

    [RelayCommand]
    private void SelectGlobalProjectSettings() => SelectedProject = null;

    [RelayCommand]
    private void SelectProjectCheckout(ProjectOption project) => SelectedProject = project;

    private async Task ReadProjectFilesAsync(ProjectOption? project, int revision)
    {
        if (project is null) return;
        var machine = ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost);
        if (!machine.IsAbsolute(project.Location)) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var (file, folders) = await Task.Run(async () =>
            {
                var result = await ProjectFileResult.ReadAsync(machine, project.Location, timeout.Token);
                return (result, await ProjectWorkspace.ListFoldersAsync(machine, project.Location, project.Configuration, result.File, timeout.Token));
            });
            if (revision != _projectLoad) return;
            _projectFile = file.File;
            ProjectFileError = file.Error ?? "";
            ProjectFolders = folders.Select(folder => new ProjectFolderRow(folder,
                !project.Configuration.WorktreeExcludedRepositories.Contains(folder.Path, machine.PathComparer))).ToArray();
            UpdateProjectDetails();
            var visibleCheckouts = await Task.Run(
                () => new WorktreeManager(machine).ListForSettingsAsync(project.Location, timeout.Token), timeout.Token);
            if (revision == _projectLoad)
                ProjectCheckouts = visibleCheckouts.Count > 0 ? visibleCheckouts : [new(project.Location, null, null)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            if (revision == _projectLoad) ProjectSettingsFeedback = ex.Message;
        }
    }

    private void UpdateProjectDetails()
    {
        OnPropertyChanged(nameof(ProjectArchiveLabel));
        OnPropertyChanged(nameof(ProjectActions));
        OnPropertyChanged(nameof(ProjectActionRows));
        OnPropertyChanged(nameof(ProjectActionsHeading));
        OnPropertyChanged(nameof(ProjectActionsDescription));
        OnPropertyChanged(nameof(HasProjectActionOverride));
        OnPropertyChanged(nameof(CanRunProjectActions));
        OnPropertyChanged(nameof(CanApproveProjectLifecycle));
        OnPropertyChanged(nameof(ShowUnavailableProjectLifecycle));
        OnPropertyChanged(nameof(HasLocalSelectedProject));
        OnPropertyChanged(nameof(HasRemoteSelectedProject));
        RefreshProjectCheckouts();
        ImportableProjectActions = (_projectFile?.Scripts ?? [])
            .Where(imported => !ProjectActions.Any(existing => existing.HasSameImportIdentity(imported))).ToArray();
        var layout = _projectFile?.WorktreeLayout;
        ProjectLayoutCommands = layout is null || SelectedProject is not { } project ? [] :
            new[] { (Kind: "create", Command: layout.Create), (Kind: "remove", Command: layout.Remove) }
                .Where(item => item.Command is not null)
                .Select(item => new ProjectLayoutCommand(item.Kind, item.Command!,
                    project.Configuration.IsLayoutApproved(item.Kind, item.Command!))).ToArray();
    }

    private bool SaveProject(Func<ProjectConfiguration, ProjectConfiguration> update, bool addingAction = false)
    {
        if (_loadingProject || SelectedProject is not { } project || ProjectConfigurationChanged is not { } save)
            return false;
        var before = project.Configuration;
        var inheritedActionsBaseline = addingAction && !before.OverridesActions && before.Actions.Length == 0
            ? _globalProjectActions : null;
        _pendingProjectRestore = null;
        ProjectSettingsFeedback = "";
        try
        {
            var configuration = update(before);
            if (addingAction && NewProjectActionSaved is { } create)
                create(project, configuration, inheritedActionsBaseline);
            else
                save(project, configuration);
            UpdateProjectDetails();
            return true;
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or UnauthorizedAccessException)
        {
            if (ex is UnreadableProjectSettingsException && ReferenceEquals(SelectedProject, project))
            {
                // Restore only after the two-way binding has published the user's
                // edit. A later save or a newly loaded settings page supersedes it.
                var restore = _pendingProjectRestore = new object();
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (_pendingProjectRestore != restore) return;
                    _pendingProjectRestore = null;
                    if (ReferenceEquals(SelectedProject, project))
                        ReadProjectFields(project, preserveNameEdit: true);
                });
            }
            ProjectSettingsFeedback = ex.Message;
            return false;
        }
    }

    private bool SaveProjectActions(ProjectAction[] actions, ProjectAction? edited = null, bool addingAction = false)
    {
        if (SelectedProject is { } selected)
            return SaveProject(settings =>
            {
                var approvals = new Dictionary<string, string>(settings.ActionApprovals ?? [], StringComparer.Ordinal);
                foreach (var id in approvals.Keys.Where(id => actions.All(action => action.Id != id ||
                    !string.Equals(ProjectLifecycleConsent.Fingerprint(action, selected.Id, selected.Location),
                        approvals[id], StringComparison.Ordinal))).ToArray())
                    approvals.Remove(id);
                if (edited is not null)
                {
                    approvals.Remove(edited.Id);
                    if (CanApproveProjectLifecycle && ActionApproveAutomatic)
                        approvals[edited.Id] = ProjectLifecycleConsent.Fingerprint(edited, selected.Id, selected.Location);
                }
                return settings with { Actions = actions, OverridesActions = true, ActionApprovals = approvals };
            }, addingAction);

        try
        {
            var settings = _globalProjectActions with { Actions = actions };
            if (addingAction && NewGlobalProjectActionSaved is { } create)
                create(_globalProjectActions, settings);
            else
                GlobalProjectActionsChanged?.Invoke(settings);
            _globalProjectActions = settings;
            ProjectSettingsFeedback = "";
            UpdateProjectDetails();
            return true;
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or UnauthorizedAccessException)
        {
            ProjectSettingsFeedback = ex.Message;
            return false;
        }
    }

    [RelayCommand]
    private void ResetProjectActions() =>
        SaveProject(settings => settings with { Actions = [], OverridesActions = false });

    [RelayCommand]
    private void RenameProject()
    {
        var title = ProjectNameInput.Trim();
        if (title.Length == 0 || title.Length > 120)
        {
            ProjectSettingsFeedback = UiText.T("项目名称应为 1 到 120 个字符。");
            return;
        }
        if (title != SelectedProject?.Name && SaveProject(settings => settings with { Title = title }))
            ProjectNameInput = title;
    }

    partial void OnProjectPinnedChanged(bool value)
    {
        if (!_loadingProject && !SaveProject(settings => settings with { Pinned = value }) &&
            _pendingProjectRestore is null && SelectedProject is { } project && value != project.Configuration.Pinned)
        {
            _loadingProject = true;
            ProjectPinned = project.Configuration.Pinned;
            _loadingProject = false;
        }
    }

    partial void OnProjectProviderOverrideChoiceChanged(ProjectSettingChoice? value) => LoadProjectProviderOverride();

    private void LoadProjectProviderOverride()
    {
        _readingProjectProviderOverride = true;
        try
        {
            ProjectProviderOverrideDisabled = ProjectProviderOverrideChoice?.Value is { } id &&
                SelectedProject?.Configuration.IsProviderDisabled(id) == true;
        }
        finally { _readingProjectProviderOverride = false; }
    }

    partial void OnProjectProviderOverrideDisabledChanged(bool value)
    {
        if (_readingProjectProviderOverride || _loadingProject) return;
        if (SelectedProject is not { IsRemote: false } || ProjectProviderOverrideChoice?.Value is not { Length: > 0 } id ||
            !_allProviders.Any(entry => entry.Instance.InstanceId == id && string.IsNullOrEmpty(entry.Instance.Configuration?.RemoteHost)))
        {
            LoadProjectProviderOverride();
            return;
        }
        if (!SaveProject(settings =>
            {
                var denied = (settings.DisabledProviderInstances ?? []).ToHashSet(StringComparer.Ordinal);
                if (value) denied.Add(id);
                else denied.Remove(id);
                return settings with { DisabledProviderInstances = denied.OrderBy(item => item, StringComparer.Ordinal).ToArray() };
            }) && _pendingProjectRestore is null)
            LoadProjectProviderOverride();
    }

    partial void OnProjectDefaultModelChanged(ProjectModelOption? value)
    {
        if (value is not null) SaveProject(settings => settings with { DefaultModel = value.Selection });
    }

    partial void OnProjectWorkspaceModeChanged(ProjectSettingChoice? value)
    {
        if (value is not null) SaveProject(settings => settings with { Workspace = value.Value });
    }

    partial void OnProjectCheckoutGroupingChanged(ProjectSettingChoice? value)
    {
        if (value is not null) SaveProject(settings => settings with { CheckoutGrouping = value.Value });
    }

    [RelayCommand]
    private void ToggleProjectArchive() => SaveProject(settings => settings with { Archived = !settings.Archived });

    [RelayCommand]
    private void RequestProjectRemoval()
    {
        _singleLocalCheckoutRemoval = null;
        _projectsPendingRemoval = RegisteredProjectCheckouts.ToArray();
        IsProjectRemovalPending = _projectsPendingRemoval.Length > 0;
        SetCheckoutRemovalCount(null);
    }

    [RelayCommand]
    private void RequestCheckoutRemoval(ProjectOption project)
    {
        _projectsPendingRemoval = [project];
        _singleLocalCheckoutRemoval = project.IsRemote ? null : project;
        IsProjectRemovalPending = true;
        SetCheckoutRemovalCount(_singleLocalCheckoutRemoval is { } local ? TryReadCheckoutRemovalCount(local) : null);
    }

    [RelayCommand]
    private void CancelProjectRemoval()
    {
        IsProjectRemovalPending = false;
        _projectsPendingRemoval = [];
        _singleLocalCheckoutRemoval = null;
        SetCheckoutRemovalCount(null);
    }

    [RelayCommand]
    private void RemoveProject()
    {
        if (!CanConfirmProjectRemoval || ProjectRemovalRequested is not { } remove) return;
        if (_singleLocalCheckoutRemoval is { } checkout)
        {
            var count = TryReadCheckoutRemovalCount(checkout);
            if (count != _listedCheckoutRemovalCount)
            {
                // Do not confirm an estimate which changed while the preview was open.
                SetCheckoutRemovalCount(count);
                return;
            }
        }
        var projects = _projectsPendingRemoval;
        var selected = SelectedProject;
        CancelProjectRemoval();
        try
        {
            remove(projects);
            if (selected is null || projects.Contains(selected))
                SelectedProject = RegisteredProjectCheckouts.FirstOrDefault() ?? ProjectOptions.FirstOrDefault();
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or InvalidOperationException)
        {
            ProjectSettingsFeedback = ex.Message;
        }
    }

    [ObservableProperty] private IReadOnlyList<ProjectSettingChoice> _remoteFolderChoices = [];

    [RelayCommand]
    private Task AddProjectFolder() => TrackFolderAsync(ProjectFolderInput, null);

    [RelayCommand]
    private Task TrackWorkspaceFolder(ProjectFolderRow row) => TrackFolderAsync(row.Folder.Path, row.Folder.Name);

    [RelayCommand]
    private async Task BrowseRemoteProjectFolder()
    {
        if (SelectedProject is not { IsRemote: true } project) return;
        var machine = ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var input = string.IsNullOrWhiteSpace(ProjectFolderInput) ? project.Location : ProjectFolderInput;
            var path = await ProjectWorkspace.ResolveFolderAsync(machine, project.Location, input, timeout.Token)
                ?? throw new IOException(UiText.T("请选择一个现有的文件夹。"));
            var output = await machine.ShellAsync("""
                for folder in "$1"/* "$1"/.[!.]* "$1"/..?*; do
                    if [ -d "$folder" ]; then printf '%s\000' "$folder"; fi
                done
                """, [path], timeout.Token);
            if (SelectedProject != project) return;
            ProjectFolderInput = path;
            RemoteFolderChoices = new[] { new ProjectSettingChoice("..", machine.Parent(path)) }
                .Concat(output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Take(250)
                    .Select(folder => new ProjectSettingChoice(machine.Name(folder), folder)))
                .Where(choice => choice.Value is not null).ToArray();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if (SelectedProject == project) ProjectSettingsFeedback = ex.Message;
        }
    }

    [RelayCommand]
    private Task ChooseRemoteProjectFolder(ProjectSettingChoice choice)
    {
        ProjectFolderInput = choice.Value ?? "";
        return BrowseRemoteProjectFolder();
    }

    private async Task TrackFolderAsync(string input, string? label)
    {
        if (SelectedProject is not { } project) return;
        var machine = ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        string? path;
        string root;
        try
        {
            root = machine.IsRemote ? await ProjectWorkspace.ResolveFolderAsync(machine, project.Location, project.Location, timeout.Token)
                ?? throw new IOException(UiText.T("项目目录不可用。")) : project.Location;
            path = await ProjectWorkspace.ResolveFolderAsync(machine, root, input, timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if (SelectedProject == project) ProjectSettingsFeedback = ex.Message;
            return;
        }
        if (SelectedProject != project) return;
        if (path is null || machine.Contains(path, root))
        {
            ProjectSettingsFeedback = UiText.T("请选择一个现有的文件夹。");
            return;
        }
        if (project.Configuration.Folders.Length >= ProjectWorkspace.MaximumTrackedFolders)
        {
            ProjectSettingsFeedback = UiText.T("已达到跟踪文件夹数量上限。");
            return;
        }
        if (project.Configuration.Folders.Any(folder => machine.PathComparer.Equals(folder.Path, path)) ||
            ProjectFolders.Any(row => machine.PathComparer.Equals(row.Folder.Path, path) && row.Folder.Source != "workspace"))
            return;
        if (SaveProject(settings => settings with { Folders = [.. settings.Folders, new(path, label ?? machine.Name(path))] }))
        {
            ProjectFolderInput = "";
            RemoteFolderChoices = [];
            _ = ReadProjectFilesAsync(project, ++_projectLoad);
        }
    }

    [RelayCommand]
    private void ToggleRepositoryWorktree(ProjectFolderRow row)
    {
        if (!row.CanConfigureWorktree || SelectedProject is not { } project) return;
        var excluded = project.Configuration.WorktreeExcludedRepositories
            .ToHashSet(ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost).PathComparer);
        if (!excluded.Remove(row.Folder.Path)) excluded.Add(row.Folder.Path);
        if (SaveProject(settings => settings with { WorktreeExcludedRepositories = excluded.ToArray() }))
            ProjectFolders = ProjectFolders.Select(item => item with { IncludedInWorktree = !excluded.Contains(item.Folder.Path) }).ToArray();
    }

    [RelayCommand]
    private void UntrackProjectFolder(ProjectFolderRow row)
    {
        if (SelectedProject is { } project && SaveProject(settings => settings with { Folders = settings.Folders
            .Where(folder => !ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost).PathComparer.Equals(folder.Path, row.Folder.Path)).ToArray() }))
            _ = ReadProjectFilesAsync(project, ++_projectLoad);
    }

    [RelayCommand]
    private void ToggleLayoutApproval(ProjectLayoutCommand command) =>
        SaveProject(settings => settings.ApproveLayout(command.Kind, command.Command, !command.Approved));

    [RelayCommand]
    private void RefreshProjectFiles()
    {
        ProjectSettingsFeedback = "";
        _ = ReadProjectFilesAsync(SelectedProject, ++_projectLoad);
    }

    [RelayCommand]
    private void EditProjectAction(ProjectAction? action)
    {
        SetProjectActionDeleteReview(null);
        _actionId = action?.Id;
        _actionEditorRoute = SettingsActionRoute(SelectedProject);
        ActionName = action?.Name ?? "";
        ActionCommand = action?.Command ?? "";
        ActionShortcut = FormatStoredProjectGesture(action?.Shortcut);
        ActionIcon = action?.Icon ?? "play";
        ActionPreviewUrl = action?.PreviewUrl ?? "";
        ActionAutoOpenPreview = action?.AutoOpenPreview ?? false;
        ActionOnWorktreeCreate = action?.RunOnWorktreeCreate ?? false;
        ActionOnSettle = action?.RunOnSettle ?? false;
        ActionStopOnSettle = action?.StopOnSettle ?? false;
        ActionRunInBackground = action?.Async ?? true;
        ResetLifecycleApproval();
        IsProjectActionEditorOpen = true;
        OnPropertyChanged(nameof(CanDeleteEditedProjectAction));
    }

    [RelayCommand]
    private void CancelProjectAction()
    {
        SetProjectActionDeleteReview(null);
        IsProjectActionEditorOpen = false;
    }

    [RelayCommand]
    private void SaveProjectAction()
    {
        if (SettingsActionRoute(SelectedProject) is { } current
            ? _actionEditorRoute?.Matches(current) != true : _actionEditorRoute is not null) return;
        if (string.IsNullOrWhiteSpace(ActionName) || string.IsNullOrWhiteSpace(ActionCommand))
        {
            ProjectSettingsFeedback = UiText.T("请输入操作名称和命令。");
            return;
        }
        var shortcut = ActionShortcut.Trim();
        if (shortcut.Length > 0)
        {
            var gesture = ParseProjectGesture(shortcut);
            if (gesture is null || !ApplicationShortcutPolicy.IsProjectGesture(ProjectChord(gesture.Key, gesture.KeyModifiers)))
            {
                ProjectSettingsFeedback = UiText.T("快捷键格式无效，例如 Ctrl+Shift+R。");
                return;
            }
            var chord = ProjectChord(gesture.Key, gesture.KeyModifiers);
            if (IsReservedProjectChord(chord))
            {
                ProjectSettingsFeedback = UiText.T("此快捷键已保留给应用或文本编辑。");
                return;
            }
            shortcut = gesture.ToString();
            if (ProjectActions.Any(action => action.Id != _actionId && action.Shortcut is { } used &&
                ReadProjectChord(used) == chord))
            {
                ProjectSettingsFeedback = UiText.T("此快捷键已被另一个项目操作使用。");
                return;
            }
        }
        var url = ActionPreviewUrl.Trim();
        if (url.Length > 0 && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
        {
            ProjectSettingsFeedback = UiText.T("请输入有效的 HTTP 或 HTTPS 预览地址。");
            return;
        }
        var existing = ProjectActions;
        // Action dispatch uses the effective list for this exact project
        // route (or inherited global actions), never an unrelated checkout.
        var actionId = _actionId ?? ProjectActionIds.Next(ActionName, existing.Select(action => action.Id));
        if (actionId is null)
        {
            ProjectSettingsFeedback = UiText.T("无法为此项目操作分配唯一标识，请换一个名称。");
            return;
        }
        var item = new ProjectAction(actionId, ActionName.Trim(), ActionCommand.Trim(), ActionIcon,
            shortcut.Length == 0 ? null : shortcut, ActionOnWorktreeCreate, ActionOnSettle, ActionStopOnSettle,
            ActionRunInBackground, url.Length == 0 ? null : url, ActionAutoOpenPreview);
        // Each automatic role belongs to at most one action in the saved list.
        var actions = existing.Select(action => action.Id == item.Id ? item : ReleaseClaimedProjectRoles(action, item));
        var addingAction = _actionId is null;
        if (addingAction) actions = actions.Append(item);
        if (SaveProjectActions(actions.ToArray(), item, addingAction))
            IsProjectActionEditorOpen = false;
    }

    private static ProjectAction ReleaseClaimedProjectRoles(ProjectAction other, ProjectAction claimant)
    {
        if (!(other.RunOnWorktreeCreate && claimant.RunOnWorktreeCreate) &&
            !(other.RunOnSettle && claimant.RunOnSettle)) return other;
        return other with
        {
            RunOnWorktreeCreate = other.RunOnWorktreeCreate && !claimant.RunOnWorktreeCreate,
            RunOnSettle = other.RunOnSettle && !claimant.RunOnSettle
        };
    }

    [RelayCommand]
    private void DeleteProjectAction(ProjectAction action)
    {
        // Name and scope come from saved state, never the editor's ActionName.
        // A stale button from a different scope must not start a new review.
        var actions = ProjectActions;
        if (!actions.Any(item => ReferenceEquals(item, action))) return;
        if (!HasUniqueProjectActionIdentity(actions, action.Id))
        {
            SetProjectActionDeleteReview(null);
            ProjectSettingsFeedback = UiText.T("无法删除：多个操作使用同一标识。");
            return;
        }
        SetProjectActionDeleteReview(new(SelectedProject, SettingsActionRoute(SelectedProject), action));
    }

    [RelayCommand]
    private void ReviewEditedProjectActionDeletion()
    {
        if (!IsProjectActionEditorOpen || _actionId is null || CurrentEditorAction() is not { } saved) return;
        DeleteProjectAction(saved);
    }

    public bool CanDeleteEditedProjectAction => IsProjectActionEditorOpen && _actionId is not null;

    private ProjectAction? CurrentEditorAction()
    {
        var route = SettingsActionRoute(SelectedProject);
        if (route is null ? _actionEditorRoute is not null : _actionEditorRoute?.Matches(route) != true) return null;
        var actions = ProjectActions;
        if (_actionId is null || !HasUniqueProjectActionIdentity(actions, _actionId)) return null;
        return actions.Single(item => item.Id == _actionId);
    }

    private static bool HasUniqueProjectActionIdentity(IReadOnlyList<ProjectAction> actions, string id) =>
        !string.IsNullOrWhiteSpace(id) && actions.Count(item => item.Id == id) == 1;

    [RelayCommand]
    private void CancelProjectActionDeletion(object? claim)
    {
        if (claim is not null && ReferenceEquals(claim, _projectActionDeleteReview))
            SetProjectActionDeleteReview(null);
    }

    [RelayCommand]
    private void ConfirmProjectActionDeletion(object? claim)
    {
        if (_projectActionDeleteReview is not { } review || !ReferenceEquals(review, claim)) return;
        SetProjectActionDeleteReview(null);
        if (!ReferenceEquals(SelectedProject, review.Project)) return;
        var route = SettingsActionRoute(SelectedProject);
        if (route is null ? review.Route is not null : review.Route?.Matches(route) != true) return;
        var actions = ProjectActions;
        if (!HasUniqueProjectActionIdentity(actions, review.Action.Id) ||
            !actions.Any(item => ReferenceEquals(item, review.Action))) return;
        if (SaveProjectActions(actions.Where(item => !ReferenceEquals(item, review.Action)).ToArray()) &&
            IsProjectActionEditorOpen && _actionId == review.Action.Id)
            IsProjectActionEditorOpen = false;
    }

    [RelayCommand]
    private void ImportProjectAction(ProjectAction action)
    {
        // Check the active project's source list, not just visible candidates:
        // a still-pending click can arrive after a local action filters its row out.
        if (SelectedProject is null || _projectFile?.Scripts?.Any(item => ReferenceEquals(item, action)) != true) return;
        var currentActions = ProjectActions;
        if (currentActions.Any(item => item.HasSameImportIdentity(action)))
        {
            ProjectSettingsFeedback = UiText.T("未导入：已有同名或使用相同命令的操作。现有操作未更改。");
            return;
        }
        if (SaveProjectActions([..currentActions, action.AsManualImport(Guid.NewGuid().ToString("N"))]))
            ProjectSettingsFeedback = UiText.T("已导入为手动操作。请在编辑中检查命令并启用需要的自动触发。");
    }

    private static ProjectActionRoute? SettingsActionRoute(ProjectOption? project) => project is null ? null
        : new(project.Id, null, project.Location, project.Configuration.RemoteHost);

    [RelayCommand]
    private void RunProjectAction(ScopedProjectAction? request)
    {
        if (request?.Project is not { IsArchived: false } project || !ReferenceEquals(SelectedProject, project) ||
            request.Route is not { } expected || SettingsActionRoute(project) is not { } current ||
            !expected.Matches(current)) return;
        ProjectActionRequested?.Invoke(project, request.Action);
    }
}
