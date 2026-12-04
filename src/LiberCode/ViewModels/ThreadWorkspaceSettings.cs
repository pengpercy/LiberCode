using System.Collections.Specialized;
using System.ComponentModel;
using System.Data.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string ThreadsPage = "Threads";
    private const string WorkspaceDefaultRow = "新会话默认工作区";
    private const string UseWorkspaceDefault = "使用默认设置";
    private const string UseLocalWorkspace = "当前检出";
    private const string UseWorktreeWorkspace = "独立工作树";
    private const string DeviceScope = "Device";
    private const string ProjectScopePrefix = "Project:";

    private ProjectOption? _scopedProject;
    private SettingsPage? _scopedThreadPage;
    private IReadOnlyList<SettingsGroup> ScopedGroups => _scopedThreadPage is not { } threadPage ? _deviceGroups :
        _deviceGroups.Select(group => group with
        {
            Pages = group.Pages.Select(page => page.Name == ThreadsPage ? threadPage : page).ToArray()
        }).ToArray();

    private SettingRowViewModel DeviceWorkspaceRow => FindDeviceRow(ThreadsPage, WorkspaceDefaultRow);
    private SettingRowViewModel? ProjectWorkspaceRow => _scopedThreadPage?.Cards[0].Rows[0];
    private Action<string?>? _writeDeviceWorkspace;
    private bool _loadingWorkspaceRows;
    internal string? DeviceThreadWorkspace { get; private set; }
    internal event Action? DeviceThreadWorkspaceChanged;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasThreadWorkspaceFeedback))]
    private string _threadWorkspaceFeedback = "";

    private bool IsThreadScopePage => SelectedPage?.Name == ThreadsPage;
    public bool HasThreadWorkspaceFeedback => IsThreadScopePage && ThreadWorkspaceFeedback.Length > 0;
    public bool IsCheckoutScopePage => SelectedPage?.UsesCheckoutScope == true;
    public double ScopeMenuWidth => IsCheckoutScopePage ? 270 : 300;
    public string ScopeMenuTitle => UiText.T(IsCheckoutScopePage ? "检出范围" : "设置范围");
    private ProjectOption? VisibleScopedProject => IsThreadScopePage ? _scopedProject : null;
    public bool ShowScopeSecondary => VisibleScopedProject is not null;
    public string ScopePrimaryLabel => VisibleScopedProject?.Name ?? UiText.T("此设备");
    public string ScopeSecondaryLabel => VisibleScopedProject is { } project ? ScopeDeviceLabel(project) : UiText.T("此设备");
    public string ScopePrimaryIcon => VisibleScopedProject is null ? "MonitorIcon" : "FolderIcon";
    public string ScopeSecondaryIcon => "MonitorIcon";

    public IReadOnlyList<SettingsMenuOption> ScopeMenuItems =>
        new[] { new SettingsMenuOption(UiText.T("此设备"), DeviceScope, "MonitorIcon", VisibleScopedProject is null) }
            .Concat(IsThreadScopePage
                ? ProjectOptions.Where(project => !project.IsArchived).Select(project =>
                    new SettingsMenuOption($"{project.Name} · {ScopeDeviceLabel(project)} · {project.Location}",
                        ProjectScopePrefix + project.Id, "FolderIcon", ReferenceEquals(project, _scopedProject)))
                : []).ToArray();

    private static string ScopeDeviceLabel(ProjectOption project) => project.IsRemote ? project.Device : UiText.T("此设备");

    private void InitializeThreadWorkspaceScope()
    {
        DeviceWorkspaceRow.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(SettingRowViewModel.Value) || _loadingWorkspaceRows ||
                !IsThreadScopePage || _scopedProject is not null) return;
            var mode = ParseWorkspaceOption(DeviceWorkspaceRow.Value);
            try
            {
                _writeDeviceWorkspace?.Invoke(mode);
                DeviceThreadWorkspace = mode;
                ThreadWorkspaceFeedback = "";
                DeviceThreadWorkspaceChanged?.Invoke();
            }
            catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException)
            {
                ThreadWorkspaceFeedback = ex.Message;
                LoadWorkspaceRows();
            }
        };
        if (ProjectOptions is INotifyCollectionChanged changes)
            changes.CollectionChanged += (_, _) => ValidateScopeProject();
    }

    internal void BindDeviceThreadWorkspace(string? mode, Action<string?> persist)
    {
        _writeDeviceWorkspace = persist;
        DeviceThreadWorkspace = ProjectConfiguration.ValidWorkspaceMode(mode);
        LoadWorkspaceRows();
    }

    [RelayCommand]
    private void SelectScope(string? value)
    {
        if (!IsThreadScopePage) return;
        if (value == DeviceScope) { SetWorkspaceProject(null); return; }
        var project = value is null ? null : ProjectOptions.FirstOrDefault(item =>
            !item.IsArchived && ProjectScopePrefix + item.Id == value);
        if (project is not null) SetWorkspaceProject(project);
    }

    private void SetWorkspaceProject(ProjectOption? project)
    {
        if (ReferenceEquals(project, _scopedProject)) return;
        if (_scopedProject is not null)
            _scopedProject.PropertyChanged -= ScopedProjectChanged;
        _scopedProject = project;
        _scopedThreadPage = null;
        if (project is not null)
        {
            var row = new SettingRowViewModel(WorkspaceDefaultRow, "仅用于此项目的新会话；默认值继承项目文件或此设备。",
                UseWorkspaceDefault, UseWorkspaceDefault, UseLocalWorkspace, UseWorktreeWorkspace);
            _scopedThreadPage = new SettingsPage(ThreadsPage, "线程", [new("会话生命周期", [row])]);
            _scopedThreadPage.ObserveRows();
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SettingRowViewModel.Value) && !_loadingWorkspaceRows &&
                    IsThreadScopePage && ReferenceEquals(row, ProjectWorkspaceRow) &&
                    ReferenceEquals(project, _scopedProject) && !project.IsArchived && ProjectOptions.Contains(project))
                    SaveWorkspaceProject(project, row);
            };
            project.PropertyChanged += ScopedProjectChanged;
        }
        ThreadWorkspaceFeedback = "";
        LoadWorkspaceRows();
        RefreshPages(SelectedPage?.Name, refreshDetail: true);
        RefreshScopeMenu();
    }

    private void SaveWorkspaceProject(ProjectOption project, SettingRowViewModel row)
    {
        try
        {
            ProjectConfigurationChanged?.Invoke(project, project.Configuration with { Workspace = ParseWorkspaceOption(row.Value) });
            if (ReferenceEquals(project, SelectedProject)) ReadProjectFields(project);
            ThreadWorkspaceFeedback = "";
        }
        catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException)
        {
            ThreadWorkspaceFeedback = ex.Message;
            LoadWorkspaceRows();
        }
    }

    private void ScopedProjectChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ProjectOption.Configuration))
        {
            ValidateScopeProject();
            LoadWorkspaceRows();
        }
    }

    private void ValidateScopeProject()
    {
        if (_scopedProject is { } project && (project.IsArchived || !ProjectOptions.Contains(project)))
            SetWorkspaceProject(null);
        RefreshScopeMenu();
    }

    private void LoadWorkspaceRows()
    {
        _loadingWorkspaceRows = true;
        try
        {
            DeviceWorkspaceRow.Value = DisplayWorkspaceOption(DeviceThreadWorkspace);
            if (ProjectWorkspaceRow is { } row)
                row.Value = DisplayWorkspaceOption(_scopedProject?.Configuration.Workspace);
        }
        finally { _loadingWorkspaceRows = false; }
    }

    internal void RefreshScopeMenu()
    {
        OnPropertyChanged(nameof(IsCheckoutScopePage));
        OnPropertyChanged(nameof(ScopeMenuWidth));
        OnPropertyChanged(nameof(ScopeMenuTitle));
        OnPropertyChanged(nameof(ShowScopeSecondary));
        OnPropertyChanged(nameof(ScopePrimaryLabel));
        OnPropertyChanged(nameof(ScopeSecondaryLabel));
        OnPropertyChanged(nameof(ScopePrimaryIcon));
        OnPropertyChanged(nameof(ScopeSecondaryIcon));
        OnPropertyChanged(nameof(ScopeMenuItems));
        OnPropertyChanged(nameof(HasThreadWorkspaceFeedback));
    }

    private static string? ParseWorkspaceOption(string label) => label switch
    {
        UseLocalWorkspace => "local",
        UseWorktreeWorkspace => "worktree",
        _ => null
    };

    private static string DisplayWorkspaceOption(string? mode) => mode switch
    {
        "local" => UseLocalWorkspace,
        "worktree" => UseWorktreeWorkspace,
        _ => UseWorkspaceDefault
    };
}
