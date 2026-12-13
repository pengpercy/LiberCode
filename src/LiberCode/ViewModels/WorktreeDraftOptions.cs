using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class DraftRepositoryChoice(string path, string name, bool included) : ObservableObject
{
    public string Path { get; } = path;
    public string Name { get; } = name;
    [ObservableProperty] private bool _included = included;
}

public sealed partial class WorktreeDraftOptions : ObservableObject
{
    private readonly ProjectOption _project;
    private string? _projectFileWorkspace;
    private string? _repositoryRoot;
    private bool _resolvedRepositoryRoot;
    private readonly Func<string?, string?> _checkoutWorkspace;
    private readonly Func<string?> _deviceWorkspace;
    private readonly Func<string?> _environmentWorkspace;
    private bool _repositoriesEdited;
    private IReadOnlySet<string>? _pendingRepositorySelection;
    internal bool RestoringRepositorySelection => _pendingRepositorySelection is not null;
    internal string[]? RepositoryOverride => _pendingRepositorySelection?.ToArray() ?? (_repositoriesEdited
        ? Repositories.Where(repository => repository.Included).Select(repository => repository.Path).ToArray() : null);
    internal void SetRestoredRepositories(IEnumerable<string> paths) =>
        _pendingRepositorySelection = paths.ToHashSet(_project.IsRemote ? StringComparer.Ordinal : ProjectWorkspace.PathComparer);
    private int _loadRevision;
    private GitWorkspaceService _baseRefGit = new(ProjectMachine.Local);
    private string? _selectedBaseReference;
    private bool _applyingBaseReference;


    public WorktreeDraftOptions(ProjectOption project, Func<string?> deviceWorkspace, Func<string?> environmentWorkspace,
        Func<string?, string?> checkoutWorkspace)
    {
        _project = project;
        _deviceWorkspace = deviceWorkspace;
        _environmentWorkspace = environmentWorkspace;
        _checkoutWorkspace = checkoutWorkspace;
        WorkspaceMode = WorkspaceModes[0];
    }

    public IReadOnlyList<ProjectSettingChoice> WorkspaceModes { get; } =
        [new(UiText.T("使用项目默认值"), null), new(UiText.T("当前检出"), "local"), new(UiText.T("独立工作树"), "worktree")];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesWorktree))]
    private ProjectSettingChoice? _workspaceMode;

    [ObservableProperty] private IReadOnlyList<DraftRepositoryChoice> _repositories = [];
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _baseBranch = "";

    public bool CanBrowseBaseReferences => !_project.IsRemote && Path.IsPathFullyQualified(_project.Location);
    public string? SelectedBaseReference => CanBrowseBaseReferences ? _selectedBaseReference : null;

    internal Task<IReadOnlyList<GitDiffBaseReference>> ReadBaseReferencesAsync(CancellationToken token) =>
        CanBrowseBaseReferences ? _baseRefGit.ListDiffBaseReferencesAsync(_project.Location, token) :
            Task.FromResult<IReadOnlyList<GitDiffBaseReference>>([]);

    partial void OnBaseBranchChanged(string value)
    {
        if (!_applyingBaseReference) _selectedBaseReference = null;
        OnPropertyChanged(nameof(SelectedBaseReference));
    }

    internal void RestoreBaseBranch(string? label, string? fullRef)
    {
        var display = label ?? "";
        var prefix = fullRef?.StartsWith("refs/heads/", StringComparison.Ordinal) == true ? "refs/heads/" :
            fullRef?.StartsWith("refs/remotes/", StringComparison.Ordinal) == true ? "refs/remotes/" : null;
        var nextRef = CanBrowseBaseReferences && fullRef is not null && prefix is not null && display.Length > 0 &&
            fullRef[prefix.Length..] == display && NewThreadDraftPreferences.IsSafeBaseBranch(fullRef) ? fullRef : null;
        if (BaseBranch == display && _selectedBaseReference == nextRef) return;

        _applyingBaseReference = true;
        try
        {
            _selectedBaseReference = nextRef;
            // Keep the exact ref available when the BaseBranch notification
            // persists the draft. Editing the display field revokes it.
            if (BaseBranch != display) BaseBranch = display;
            else
            {
                OnPropertyChanged(nameof(SelectedBaseReference));
                OnPropertyChanged(nameof(BaseBranch));
            }
        }
        finally { _applyingBaseReference = false; }
    }

    public bool UsesWorktree => (WorkspaceMode?.Value ?? ResolveDefaultWorkspace()) == "worktree";

    private string ResolveDefaultWorkspace()
    {
        var checkout = _checkoutWorkspace(_resolvedRepositoryRoot ? _repositoryRoot : _project.CheckoutIdentity?.CheckoutRoot);
        return _project.IsRemote
            ? ProjectConfiguration.ResolveThreadWorkspace(_project.Configuration.Workspace, _projectFileWorkspace,
                _deviceWorkspace(), _environmentWorkspace(), checkout)
            : ProjectConfiguration.ResolveLocalThreadWorkspace(_project.Configuration.Workspace, _projectFileWorkspace,
                _deviceWorkspace(), checkout);
    }

    internal void RefreshWorkspaceDefault() => OnPropertyChanged(nameof(UsesWorktree));
    internal bool? WorkspaceOverride => WorkspaceMode?.Value is { } mode ? mode == "worktree" : null;
    internal string? BaseBranchOverride => UsesWorktree && BaseBranch.Trim() is { Length: > 0 } branch
        ? SelectedBaseReference ?? branch : null;
    internal IReadOnlySet<string>? SelectedRepositories => !UsesWorktree ? null : _pendingRepositorySelection ??
        (_repositoriesEdited ? Repositories.Where(repository => repository.Included).Select(repository => repository.Path)
            .ToHashSet(_project.IsRemote ? StringComparer.Ordinal : ProjectWorkspace.PathComparer) : null);

    internal async Task LoadAsync(CancellationToken token)
    {
        var revision = ++_loadRevision;
        var settings = _project.Configuration;
        var machine = ProviderSetup.ProjectMachineFor(settings.RemoteHost);
        if (!machine.IsAbsolute(_project.Location)) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var (file, folders, repositoryRoot) = await Task.Run(async () =>
            {
                var file = await ProjectFileResult.ReadAsync(machine, _project.Location, timeout.Token);
                var folders = await ProjectWorkspace.ListFoldersAsync(machine, _project.Location, settings, file.File, timeout.Token);
                var repo = await new GitWorkspaceService(machine).GetRepositoryRootAsync(_project.Location, timeout.Token);
                return (file, folders, repo);
            }, timeout.Token);
            if (revision != _loadRevision || token.IsCancellationRequested) return;
            _projectFileWorkspace = file.File?.DefaultThreadEnvMode;
            _repositoryRoot = repositoryRoot;
            _resolvedRepositoryRoot = true;
            RefreshWorkspaceDefault();
            var eligible = folders.Where(folder => folder is { IsRepository: true, Exists: true, Source: "tracked" or "detected" } &&
                (repositoryRoot is null || !machine.SamePath(folder.Path, repositoryRoot))).ToArray();
            var configured = settings.WorktreeExcludedRepositories;
            var exceedsDefault = eligible.Count(folder => !configured.Contains(folder.Path, machine.PathComparer)) >
                ManagedProjectWorktrees.DefaultRepositoryLimit && file.File?.WorktreeLayout is null;
            var explicitSelection = _pendingRepositorySelection ?? (_repositoriesEdited
                ? Repositories.Where(choice => choice.Included).Select(choice => choice.Path).ToHashSet(machine.PathComparer)
                : null);
            var missingRestored = explicitSelection is not null && WorktreeRepositorySelection.HasMissingRepository(
                explicitSelection, eligible.Select(folder => folder.Path), machine.PathComparer);
            if (explicitSelection is not null)
            {
                _pendingRepositorySelection = file.Error is not null || missingRestored ? explicitSelection : null;
                _repositoriesEdited = true;
            }
            var choices = eligible.Select(folder => new DraftRepositoryChoice(folder.Path, folder.Name,
                explicitSelection?.Contains(folder.Path) ?? (!exceedsDefault && !configured.Contains(folder.Path, machine.PathComparer))))
                .ToArray();
            foreach (var choice in choices)
                choice.PropertyChanged += (_, _) =>
                {
                    if (!Repositories.Contains(choice)) return;
                    _pendingRepositorySelection = null;
                    _repositoriesEdited = true;
                    OnPropertyChanged(nameof(RepositoryOverride));
                    if ((exceedsDefault || missingRestored) && file.Error is null) Status = "";
                };
            Repositories = choices;
            Status = file.Error ?? (missingRestored
                ? UiText.T("已保存的仓库不再可用，请重新选择仓库。")
                : exceedsDefault && !_repositoriesEdited ? UiText.T("请选择这个会话要使用的仓库。") : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if (revision == _loadRevision && !token.IsCancellationRequested) Status = ex.Message;
        }
    }
}

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<string, WorktreeDraftOptions> _projectDraftWorktrees = [];
    [ObservableProperty] private WorktreeDraftOptions? _composerWorktreeOptions;
    [ObservableProperty] private WorktreeDraftOptions? _newThreadWorktreeOptions;

    partial void OnDraftProjectChanged(ProjectOption? value)
    {
        RefreshConversationStart();
        NotifyDetailsEditorScopeChanged();
        RefreshWorkspaceTextCreationScope();
        RefreshDetailsGitFeedbackScope();
        ShowComposerWorktreeOptions(value);
        RefreshGitLabScope();
    }

    private WorktreeDraftOptions? CreateWorktreeOptions(ProjectOption? project, string[]? restoredRepositories = null)
    {
        if (project?.Location is not { Length: > 0 }) return null;
        var options = new WorktreeDraftOptions(project, () => Settings.DeviceThreadWorkspace,
            () => Settings.EnvironmentThreadWorkspace(project.Configuration.RemoteHost),
            root => Settings.CheckoutThreadWorkspace(root, project.Configuration.RemoteHost));
        if (restoredRepositories is not null) options.SetRestoredRepositories(restoredRepositories);
        _ = options.LoadAsync(_hostLifetime.Token);
        return options;
    }

    private void RefreshWorkspaceDefaultChoices()
    {
        foreach (var options in _projectDraftWorktrees.Values) options.RefreshWorkspaceDefault();
        NewThreadWorktreeOptions?.RefreshWorkspaceDefault();
    }

    private void ShowComposerWorktreeOptions(ProjectOption? project)
    {
        if (project is null || project.Id == ScratchProjectId)
        {
            ComposerWorktreeOptions = null;
            return;
        }
        if (!_projectDraftWorktrees.TryGetValue(project.Id, out var options))
        {
            options = CreateWorktreeOptions(project);
            if (options is not null) _projectDraftWorktrees.Add(project.Id, options);
        }
        ComposerWorktreeOptions = options;
    }
}
