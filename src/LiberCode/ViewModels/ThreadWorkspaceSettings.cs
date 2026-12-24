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
    private const string CheckoutScopePrefix = "LocalCheckout:";

    private ProjectOption? _scopedProject;
    private bool _scopedProjectWasLocal;
    private sealed record UnavailableLocalScope(string Id, string Name);
    private UnavailableLocalScope? _unavailableLocalScope;
    private long _scopeMenuGeneration;
    private const string UnavailableLocalScopeHelp = "此本地项目已不可用，请重新选择设置范围。";
    private string? _scopedSshHost;
    private CheckoutScopeTarget? _scopedCheckout;
    private CancellationTokenSource? _checkoutProbe;
    internal Func<ProjectOption, string, CancellationToken, Task<bool>>? VerifyRemoteCheckout { get; set; }

    private sealed record CheckoutScopeTarget(ProjectOption Project, string Root, string? Host)
    {
        public string Key => Host is null ? ProjectConfiguration.LocalCheckoutWorkspaceKey(Root)
            : ProjectConfiguration.SshCheckoutWorkspaceKey(Host, Root);
        public string Token => Host is null ? CheckoutScopePrefix + Root : "SshCheckout:" + Key;
    }
    private SettingsPage? _scopedThreadPage;
    private IReadOnlyList<SettingsGroup> ScopedGroups => _scopedThreadPage is not { } threadPage ? _deviceGroups :
        _deviceGroups.Select(group => group with
        {
            Pages = group.Pages.Select(page => page.Name == ThreadsPage ? threadPage : page).ToArray()
        }).ToArray();

    private SettingsPage DeviceThreadsPage => _deviceGroups.SelectMany(group => group.Pages).First(page => page.Name == ThreadsPage);
    private SettingRowViewModel DeviceWorkspaceRow => FindDeviceRow(ThreadsPage, WorkspaceDefaultRow);
    private SettingRowViewModel? ScopedWorkspaceRow => _unavailableLocalScope is null ? _scopedThreadPage?.Cards[0].Rows[0] : null;
    private readonly Dictionary<string, string> _sshWorkspaceDefaults = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _checkoutWorkspaceModes = new(StringComparer.Ordinal);
    private Func<string, string?>? _readWorkspaceSetting;
    private Action<string, string?>? _writeWorkspaceSetting;
    private bool _loadingWorkspaceRows;
    internal string? DeviceThreadWorkspace { get; private set; }
    internal event Action? ThreadWorkspaceDefaultsChanged;

    internal string? EnvironmentThreadWorkspace(string? host) =>
        host is null ? null : _sshWorkspaceDefaults.GetValueOrDefault(host);

    internal string? CheckoutThreadWorkspace(string? root, string? host)
    {
        if (root is null || (!string.IsNullOrEmpty(host) && !HasRegisteredSshHost(host))) return null;
        var key = string.IsNullOrEmpty(host) ? ProjectConfiguration.LocalCheckoutWorkspaceKey(root) : ProjectConfiguration.SshCheckoutWorkspaceKey(host, root);
        if (_checkoutWorkspaceModes.TryGetValue(key, out var cached)) return cached;
        var mode = ProjectConfiguration.ValidWorkspaceMode(_readWorkspaceSetting?.Invoke(key));
        _checkoutWorkspaceModes[key] = mode;
        return mode;
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasThreadWorkspaceFeedback))]
    private string _threadWorkspaceFeedback = "";

    private bool IsThreadScopePage => SelectedPage?.Name == ThreadsPage;
    public bool HasThreadWorkspaceFeedback => IsThreadScopePage && ThreadWorkspaceFeedback.Length > 0;
    public bool IsCheckoutScopePage => SelectedPage?.UsesCheckoutScope == true;
    public double ScopeMenuWidth => IsCheckoutScopePage ? 270 : 300;
    public string ScopeMenuTitle => UiText.T(IsCheckoutScopePage ? "检出范围" : "设置范围");
    private ProjectOption? VisibleScopedProject => IsThreadScopePage ? _scopedProject : null;
    private ProviderDevice? VisibleScopedSshDevice => IsThreadScopePage ? FindSshEnvironment(_scopedSshHost) : null;
    private CheckoutScopeTarget? VisibleScopedCheckout => IsThreadScopePage ? _scopedCheckout : null;
    public bool ShowScopeSecondary => VisibleScopedProject is not null || VisibleScopedSshDevice is not null || VisibleScopedCheckout?.Host is not null;
    public string ScopePrimaryLabel => IsThreadScopePage && _unavailableLocalScope is { } unavailable
        ? $"{unavailable.Name} · {UiText.T("项目不可用")}"
        : VisibleScopedCheckout?.Root ?? VisibleScopedProject?.Name ?? VisibleScopedSshDevice?.Label ?? UiText.T("此设备");
    public string ScopeSecondaryLabel => VisibleScopedCheckout?.Host ?? (VisibleScopedProject is { } project
        ? ScopeDeviceLabel(project) : VisibleScopedSshDevice?.Host ?? UiText.T("此设备"));
    public string ScopePrimaryIcon => VisibleScopedCheckout is not null ? "BranchIcon" :
        VisibleScopedProject is not null || (IsThreadScopePage && _unavailableLocalScope is not null) ? "FolderIcon" : "MonitorIcon";
    public string ScopeSecondaryIcon => "MonitorIcon";

    public IReadOnlyList<SettingsMenuOption> ScopeMenuItems =>
        new[] { new SettingsMenuOption(UiText.T("此设备"), DeviceScope, "MonitorIcon", _scopedThreadPage is null || !IsThreadScopePage) }
            .Concat(IsThreadScopePage
                ? ProviderDevices.Where(device => device.Host.Length > 0)
                    .OrderBy(device => device.Label, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(device => device.Host, StringComparer.Ordinal)
                    .Select(device =>
                    new SettingsMenuOption($"{device.Label} · SSH · {device.Host}", EnvironmentScopePrefix + device.Host,
                        "MonitorIcon", _scopedSshHost == device.Host))
                : [])
            .Concat(IsThreadScopePage
                ? ProjectOptions.Where(project => !project.IsArchived).Select(project =>
                    new SettingsMenuOption($"{project.Name} · {ScopeDeviceLabel(project)} · {project.Location}",
                        ProjectScopePrefix + project.Id, "FolderIcon", ReferenceEquals(project, _scopedProject))
                    {
                        ScopeProjectOwner = project,
                        ScopeProjectHost = project.Configuration.RemoteHost,
                        ScopeGeneration = _scopeMenuGeneration
                    })
                : [])
            .Concat(IsThreadScopePage
                ? AvailableCheckoutTargets().Select(target => new SettingsMenuOption(
                    target.Host is null ? $"{UiText.T("Git 检出")} · {target.Root}"
                        : $"SSH · {target.Host} · {target.Root}",
                    target.Token, "BranchIcon", _scopedCheckout?.Key == target.Key))
                : []).ToArray();

    private IEnumerable<CheckoutScopeTarget> AvailableCheckoutTargets() => ProjectOptions
        .Select(AvailableCheckoutTarget).OfType<CheckoutScopeTarget>().DistinctBy(target => target.Key);

    private CheckoutScopeTarget? AvailableCheckoutTarget(ProjectOption project)
    {
        if (project.IsArchived || project.CheckoutIdentity?.CheckoutRoot is not { Length: > 0 } root) return null;
        if (project.IsRemote)
            return HasRegisteredSshHost(project.Configuration.RemoteHost) ? new(project, root, project.Configuration.RemoteHost) : null;
        return Directory.Exists(project.Location) &&
            (Directory.Exists(Path.Combine(root, ".git")) || File.Exists(Path.Combine(root, ".git")))
            ? new(project, root, null) : null;
    }

    internal bool HasRegisteredSshHost(string? host) => FindSshEnvironment(host) is not null;

    private ProviderDevice? FindSshEnvironment(string? host) =>
        string.IsNullOrEmpty(host) ? null : ProviderDevices.FirstOrDefault(device => device.Host == host);

    private static string ScopeDeviceLabel(ProjectOption project) => project.IsRemote ? project.Device : UiText.T("此设备");

    private void InitializeThreadWorkspaceScope()
    {
        DeviceWorkspaceRow.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(SettingRowViewModel.Value) || _loadingWorkspaceRows ||
                !ReferenceEquals(SelectedPage, DeviceThreadsPage) || _scopedThreadPage is not null) return;
            if (!IsWorkspaceOption(DeviceWorkspaceRow.Value))
            {
                LoadWorkspaceRows();
                return;
            }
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
            changes.CollectionChanged += (_, _) =>
            {
                RetireProjectScopeMenu();
                ValidateScopeProject();
            };
    }

    internal void BindThreadWorkspaceDefaults(Func<string, string?> read, Action<string, string?> persist)
    {
        _readWorkspaceSetting = read;
        _writeWorkspaceSetting = persist;
        _checkoutWorkspaceModes.Clear();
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
        RefreshCheckoutScopeTargets();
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
        if (value?.StartsWith(CheckoutScopePrefix, StringComparison.Ordinal) == true ||
            value?.StartsWith("SshCheckout:", StringComparison.Ordinal) == true)
        {
            if (AvailableCheckoutTargets().FirstOrDefault(candidate => candidate.Token == value) is { } actual)
                SetWorkspaceScope(checkout: actual);
            return;
        }
        var matches = ProjectOptions.Where(item => ProjectScopePrefix + item.Id == value).ToArray();
        if (matches is [{ IsArchived: false, IsRemote: true } project]) SetWorkspaceScope(project);
    }

    private bool IsCurrentProjectRegistration(ProjectOption project) =>
        !project.IsArchived && ProjectOptions.Count(candidate => candidate.Id == project.Id) == 1 &&
        ProjectOptions.Any(candidate => ReferenceEquals(candidate, project));

    private bool IsCurrentLocalProject(ProjectOption project) =>
        !project.IsRemote && IsCurrentProjectRegistration(project);

    // A project menu item is a particular mounted generation and registration,
    // not a reusable string ID that may now refer to another project or host.
    internal bool CanSelectProjectScope(SettingsMenuOption option) =>
        IsThreadScopePage && option.ScopeProjectOwner is { } project &&
        option.ScopeGeneration == _scopeMenuGeneration && option.ScopeProjectHost == project.Configuration.RemoteHost &&
        option.Value == ProjectScopePrefix + project.Id && IsCurrentProjectRegistration(project);

    internal void SelectProjectScope(SettingsMenuOption option)
    {
        if (CanSelectProjectScope(option)) SetWorkspaceScope(option.ScopeProjectOwner!);
    }

    private void SetWorkspaceScope(ProjectOption? project = null, string? host = null, CheckoutScopeTarget? checkout = null,
        UnavailableLocalScope? unavailable = null)
    {
        if (ReferenceEquals(project, _scopedProject) && host == _scopedSshHost &&
            checkout?.Key == _scopedCheckout?.Key && Equals(unavailable, _unavailableLocalScope)) return;
        RetireProjectScopeMenu();
        var probe = _checkoutProbe;
        _checkoutProbe = null;
        probe?.Cancel();
        if (_scopedProject is not null)
            _scopedProject.PropertyChanged -= ScopedProjectChanged;
        _scopedProject = project;
        _scopedProjectWasLocal = project is { IsRemote: false };
        _unavailableLocalScope = unavailable;
        _scopedSshHost = host;
        _scopedCheckout = checkout;
        _scopedThreadPage = null;
        if (unavailable is not null)
        {
            var row = SettingRowViewModel.Informational(WorkspaceDefaultRow, UnavailableLocalScopeHelp);
            _scopedThreadPage = new SettingsPage(ThreadsPage, "线程", [new("会话生命周期", [row])]);
            _scopedThreadPage.ObserveRows();
        }
        else if (project is not null || host is not null || checkout is not null)
        {
            var help = checkout is not null ? "仅用于从此 Git 检出创建的新会话；恢复默认后继续使用项目、环境或设备设置。"
                : project is not null ? "仅用于此项目的新会话；默认值继承项目文件、环境或此设备。"
                : "仅用于此 SSH 环境的新会话；默认值继承此设备。";
            var row = new SettingRowViewModel(WorkspaceDefaultRow, help,
                UseWorkspaceDefault, UseWorkspaceDefault, UseLocalWorkspace, UseWorktreeWorkspace);
            _scopedThreadPage = new SettingsPage(ThreadsPage, "线程", [new("会话生命周期", [row])]);
            _scopedThreadPage.ObserveRows();
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(SettingRowViewModel.Value) || _loadingWorkspaceRows ||
                    !ReferenceEquals(SelectedPage, _scopedThreadPage) || !ReferenceEquals(row, ScopedWorkspaceRow)) return;
                if (!IsWorkspaceOption(row.Value))
                {
                    LoadWorkspaceRows();
                    return;
                }
                if (project is not null && ReferenceEquals(project, _scopedProject) &&
                    (_scopedProjectWasLocal ? IsCurrentLocalProject(project) : !project.IsArchived && ProjectOptions.Contains(project)))
                    SaveWorkspaceProject(project, row);
                else if (host is not null && host == _scopedSshHost && FindSshEnvironment(host) is not null)
                    SaveWorkspaceEnvironment(host, row);
                else if (checkout is not null)
                    _ = SaveWorkspaceCheckoutAsync(checkout, row);
            };
            if (project is not null)
                project.PropertyChanged += ScopedProjectChanged;
        }
        ThreadWorkspaceFeedback = "";
        LoadWorkspaceRows();
        RefreshPages(SelectedPage?.Name, refreshDetail: true);
        if (ReferenceEquals(_unavailableLocalScope, unavailable) && unavailable is not null)
            ThreadWorkspaceFeedback = UiText.T(UnavailableLocalScopeHelp);
        RefreshScopeMenu();
    }

    private bool OwnsWorkspaceProjectEdit(ProjectOption project, SettingRowViewModel row) =>
        ReferenceEquals(project, _scopedProject) && ReferenceEquals(SelectedPage, _scopedThreadPage) &&
        ReferenceEquals(row, ScopedWorkspaceRow) &&
        (_scopedProjectWasLocal ? IsCurrentLocalProject(project) : !project.IsArchived && ProjectOptions.Contains(project));

    private void SaveWorkspaceProject(ProjectOption project, SettingRowViewModel row)
    {
        try
        {
            ProjectConfigurationChanged?.Invoke(project, project.Configuration with { Workspace = ParseWorkspaceOption(row.Value) });
            if (!OwnsWorkspaceProjectEdit(project, row)) return;
            if (ReferenceEquals(project, SelectedProject)) ReadProjectFields(project);
            if (OwnsWorkspaceProjectEdit(project, row)) ThreadWorkspaceFeedback = "";
        }
        catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException)
        {
            if (!OwnsWorkspaceProjectEdit(project, row)) return;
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

    private async Task SaveWorkspaceCheckoutAsync(CheckoutScopeTarget target, SettingRowViewModel row)
    {
        _checkoutProbe?.Cancel();
        using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        _checkoutProbe = probe;
        var mode = ParseWorkspaceOption(row.Value);
        try
        {
            if (CurrentCheckoutTarget(target) is not { } current)
            {
                SetWorkspaceScope();
                ThreadWorkspaceFeedback = UiText.T("此 Git 检出已不可用，未保存设置。");
                return;
            }
            if (target.Host is not null)
            {
                ThreadWorkspaceFeedback = UiText.T("正在确认 SSH 检出…");
                var available = VerifyRemoteCheckout is { } verify && await verify(current.Project, current.Root, probe.Token);
                if (!IsCurrentCheckoutEdit(probe, row)) return;
                if (!available || probe.IsCancellationRequested || CurrentCheckoutTarget(target) is null)
                {
                    ThreadWorkspaceFeedback = UiText.T("无法确认 SSH 检出，未保存设置。");
                    LoadWorkspaceRows();
                    return;
                }
            }
            _writeWorkspaceSetting?.Invoke(target.Key, mode);
            _checkoutWorkspaceModes[target.Key] = mode;
            ThreadWorkspaceFeedback = "";
            ThreadWorkspaceDefaultsChanged?.Invoke();
        }
        catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException or Win32Exception or OperationCanceledException)
        {
            if (!IsCurrentCheckoutEdit(probe, row)) return;
            ThreadWorkspaceFeedback = target.Host is not null ? UiText.T("无法确认 SSH 检出，未保存设置。") : ex.Message;
            LoadWorkspaceRows();
        }
        finally
        {
            if (ReferenceEquals(_checkoutProbe, probe)) _checkoutProbe = null;
        }
    }

    private CheckoutScopeTarget? CurrentCheckoutTarget(CheckoutScopeTarget target) =>
        AvailableCheckoutTargets().FirstOrDefault(candidate => candidate.Key == target.Key);

    private bool IsCurrentCheckoutEdit(CancellationTokenSource probe, SettingRowViewModel row) =>
        ReferenceEquals(_checkoutProbe, probe) && ReferenceEquals(SelectedPage, _scopedThreadPage) && ReferenceEquals(row, ScopedWorkspaceRow);

    private void CancelCheckoutEdit()
    {
        if (_checkoutProbe is not { } active) return;
        _checkoutProbe = null;
        active.Cancel();
        ThreadWorkspaceFeedback = "";
        LoadWorkspaceRows();
    }

    internal void RefreshCheckoutScopeTargets()
    {
        // This is also the existing inventory notification for project archive
        // and restore even when that project is not the active scope.
        RetireProjectScopeMenu();
        if (_scopedCheckout is { } target && CurrentCheckoutTarget(target) is null) SetWorkspaceScope();
        RefreshScopeMenu();
        ThreadWorkspaceDefaultsChanged?.Invoke();
    }

    private void ScopedProjectChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ProjectOption.Configuration))
        {
            RetireProjectScopeMenu();
            ValidateScopeProject();
            LoadWorkspaceRows();
        }
    }

    private void ValidateScopeProject()
    {
        if (_scopedProject is { } project)
        {
            if (_scopedProjectWasLocal && !IsCurrentLocalProject(project))
                SetWorkspaceScope(unavailable: new UnavailableLocalScope(project.Id, project.Name));
            else if (!_scopedProjectWasLocal && (project.IsArchived || !ProjectOptions.Contains(project)))
                SetWorkspaceScope();
        }
        RefreshCheckoutScopeTargets();
    }

    private void LoadWorkspaceRows()
    {
        _loadingWorkspaceRows = true;
        try
        {
            DeviceWorkspaceRow.Value = DisplayWorkspaceOption(DeviceThreadWorkspace);
            if (ScopedWorkspaceRow is { } row)
                row.Value = DisplayWorkspaceOption(_scopedProject?.Configuration.Workspace
                    ?? EnvironmentThreadWorkspace(_scopedSshHost) ?? CheckoutThreadWorkspace(_scopedCheckout?.Root, _scopedCheckout?.Host));
        }
        finally { _loadingWorkspaceRows = false; }
    }

    private void RetireProjectScopeMenu() { unchecked { _scopeMenuGeneration++; } }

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

    private static bool IsWorkspaceOption(string label) =>
        label is UseWorkspaceDefault or UseLocalWorkspace or UseWorktreeWorkspace;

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
