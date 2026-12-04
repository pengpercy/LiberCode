using System.Collections.Specialized;
using System.ComponentModel;
using System.Data.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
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
    private const string EnvironmentScopePrefix = "SshEnvironment:";

    private ProjectOption? _scopedProject;
    private string? _scopedSshHost;
    private SettingsPage? _scopedThreadPage;
    private IReadOnlyList<SettingsGroup> ScopedGroups => _scopedThreadPage is not { } threadPage ? _deviceGroups :
        _deviceGroups.Select(group => group with
        {
            Pages = group.Pages.Select(page => page.Name == ThreadsPage ? threadPage : page).ToArray()
        }).ToArray();

    private SettingsPage DeviceThreadsPage => _deviceGroups.SelectMany(group => group.Pages).First(page => page.Name == ThreadsPage);
    private SettingRowViewModel DeviceWorkspaceRow => FindDeviceRow(ThreadsPage, WorkspaceDefaultRow);
    private SettingRowViewModel? ScopedWorkspaceRow => _scopedThreadPage?.Cards[0].Rows[0];
    private readonly Dictionary<string, string> _sshWorkspaceDefaults = new(StringComparer.Ordinal);
    private Func<string, string?>? _readWorkspaceSetting;
    private Action<string, string?>? _writeWorkspaceSetting;
    private bool _loadingWorkspaceRows;
    internal string? DeviceThreadWorkspace { get; private set; }
    internal event Action? ThreadWorkspaceDefaultsChanged;

    internal string? EnvironmentThreadWorkspace(string? host) =>
        host is null ? null : _sshWorkspaceDefaults.GetValueOrDefault(host);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasThreadWorkspaceFeedback))]
    private string _threadWorkspaceFeedback = "";

    private bool IsThreadScopePage => SelectedPage?.Name == ThreadsPage;
    public bool HasThreadWorkspaceFeedback => IsThreadScopePage && ThreadWorkspaceFeedback.Length > 0;
    public bool IsCheckoutScopePage => SelectedPage?.UsesCheckoutScope == true;
    public double ScopeMenuWidth => IsCheckoutScopePage ? 270 : 300;
    public string ScopeMenuTitle => UiText.T(IsCheckoutScopePage ? "检出范围" : "设置范围");
    private ProjectOption? VisibleScopedProject => IsThreadScopePage ? _scopedProject : null;
    private ProviderDevice? VisibleScopedSshDevice => IsThreadScopePage ? FindSshEnvironment(_scopedSshHost) : null;
    public bool ShowScopeSecondary => VisibleScopedProject is not null || VisibleScopedSshDevice is not null;
    public string ScopePrimaryLabel => VisibleScopedProject?.Name ?? VisibleScopedSshDevice?.Label ?? UiText.T("此设备");
    public string ScopeSecondaryLabel => VisibleScopedProject is { } project
        ? ScopeDeviceLabel(project) : VisibleScopedSshDevice?.Host ?? UiText.T("此设备");
    public string ScopePrimaryIcon => VisibleScopedProject is null ? "MonitorIcon" : "FolderIcon";
    public string ScopeSecondaryIcon => "MonitorIcon";

    public IReadOnlyList<SettingsMenuOption> ScopeMenuItems =>
        new[] { new SettingsMenuOption(UiText.T("此设备"), DeviceScope, "MonitorIcon", _scopedThreadPage is null || !IsThreadScopePage) }
            .Concat(IsThreadScopePage
                ? ProviderDevices.Where(device => device.Host.Length > 0).Select(device =>
                    new SettingsMenuOption($"{device.Label} · SSH · {device.Host}", EnvironmentScopePrefix + device.Host,
                        "MonitorIcon", _scopedSshHost == device.Host))
                : [])
            .Concat(IsThreadScopePage
                ? ProjectOptions.Where(project => !project.IsArchived).Select(project =>
                    new SettingsMenuOption($"{project.Name} · {ScopeDeviceLabel(project)} · {project.Location}",
                        ProjectScopePrefix + project.Id, "FolderIcon", ReferenceEquals(project, _scopedProject)))
                : []).ToArray();

    private ProviderDevice? FindSshEnvironment(string? host) =>
        string.IsNullOrEmpty(host) ? null : ProviderDevices.FirstOrDefault(device => device.Host == host);

    private static string ScopeDeviceLabel(ProjectOption project) => project.IsRemote ? project.Device : UiText.T("此设备");

    private void InitializeThreadWorkspaceScope()
    {
        DeviceWorkspaceRow.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(SettingRowViewModel.Value) || _loadingWorkspaceRows ||
                !ReferenceEquals(SelectedPage, DeviceThreadsPage) || _scopedThreadPage is not null) return;
            var mode = ParseWorkspaceOption(DeviceWorkspaceRow.Value);
            try
            {
                _writeWorkspaceSetting?.Invoke(ProjectConfiguration.DeviceThreadWorkspaceKey, mode);
                DeviceThreadWorkspace = mode;
                ThreadWorkspaceFeedback = "";
                ThreadWorkspaceDefaultsChanged?.Invoke();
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

    internal void BindThreadWorkspaceDefaults(Func<string, string?> read, Action<string, string?> persist)
    {
        _readWorkspaceSetting = read;
        _writeWorkspaceSetting = persist;
        DeviceThreadWorkspace = ProjectConfiguration.ValidWorkspaceMode(read(ProjectConfiguration.DeviceThreadWorkspaceKey));
        RefreshThreadWorkspaceEnvironments();
    }

    private void RefreshThreadWorkspaceEnvironments()
    {
        if (_readWorkspaceSetting is { } read)
        {
            _sshWorkspaceDefaults.Clear();
            foreach (var device in ProviderDevices.Where(device => device.Host.Length > 0))
                if (ProjectConfiguration.ValidWorkspaceMode(read(ProjectConfiguration.SshThreadWorkspaceKey(device.Host))) is { } mode)
                    _sshWorkspaceDefaults[device.Host] = mode;
        }
        else
            foreach (var host in _sshWorkspaceDefaults.Keys.Where(host => FindSshEnvironment(host) is null).ToArray())
                _sshWorkspaceDefaults.Remove(host);

        if (_scopedSshHost is not null && FindSshEnvironment(_scopedSshHost) is null)
            SetWorkspaceScope();
        LoadWorkspaceRows();
        RefreshScopeMenu();
        ThreadWorkspaceDefaultsChanged?.Invoke();
    }

    [RelayCommand]
    private void SelectScope(string? value)
    {
        if (!IsThreadScopePage) return;
        if (value == DeviceScope) { SetWorkspaceScope(); return; }
        if (value?.StartsWith(EnvironmentScopePrefix, StringComparison.Ordinal) == true)
        {
            if (FindSshEnvironment(value[EnvironmentScopePrefix.Length..]) is { } device)
                SetWorkspaceScope(host: device.Host);
            return;
        }
        var project = value is null ? null : ProjectOptions.FirstOrDefault(item =>
            !item.IsArchived && ProjectScopePrefix + item.Id == value);
        if (project is not null) SetWorkspaceScope(project);
    }

    private void SetWorkspaceScope(ProjectOption? project = null, string? host = null)
    {
        if (ReferenceEquals(project, _scopedProject) && host == _scopedSshHost) return;
        if (_scopedProject is not null)
            _scopedProject.PropertyChanged -= ScopedProjectChanged;
        _scopedProject = project;
        _scopedSshHost = host;
        _scopedThreadPage = null;
        if (project is not null || host is not null)
        {
            var help = project is not null ? "仅用于此项目的新会话；默认值继承项目文件、环境或此设备。"
                : "仅用于此 SSH 环境的新会话；默认值继承此设备。";
            var row = new SettingRowViewModel(WorkspaceDefaultRow, help,
                UseWorkspaceDefault, UseWorkspaceDefault, UseLocalWorkspace, UseWorktreeWorkspace);
            _scopedThreadPage = new SettingsPage(ThreadsPage, "线程", [new("会话生命周期", [row])]);
            _scopedThreadPage.ObserveRows();
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(SettingRowViewModel.Value) || _loadingWorkspaceRows ||
                    !ReferenceEquals(SelectedPage, _scopedThreadPage) || !ReferenceEquals(row, ScopedWorkspaceRow)) return;
                if (project is not null && !project.IsArchived && ProjectOptions.Contains(project))
                    SaveWorkspaceProject(project, row);
                else if (host is not null && host == _scopedSshHost && FindSshEnvironment(host) is not null)
                    SaveWorkspaceEnvironment(host, row);
            };
            if (project is not null)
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

    private void SaveWorkspaceEnvironment(string host, SettingRowViewModel row)
    {
        try
        {
            var mode = ParseWorkspaceOption(row.Value);
            _writeWorkspaceSetting?.Invoke(ProjectConfiguration.SshThreadWorkspaceKey(host), mode);
            if (mode is null) _sshWorkspaceDefaults.Remove(host);
            else _sshWorkspaceDefaults[host] = mode;
            ThreadWorkspaceFeedback = "";
            ThreadWorkspaceDefaultsChanged?.Invoke();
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
            SetWorkspaceScope();
        RefreshScopeMenu();
    }

    private void LoadWorkspaceRows()
    {
        _loadingWorkspaceRows = true;
        try
        {
            DeviceWorkspaceRow.Value = DisplayWorkspaceOption(DeviceThreadWorkspace);
            if (ScopedWorkspaceRow is { } row)
                row.Value = DisplayWorkspaceOption(_scopedProject?.Configuration.Workspace ?? EnvironmentThreadWorkspace(_scopedSshHost));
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
