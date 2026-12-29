using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data.Common;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    public ObservableCollection<ProviderDevice> ProviderDevices { get; } = [];
    public event Action<IReadOnlyList<ProviderDevice>>? ProviderDevicesChanged;

    [ObservableProperty] private ProviderDevice? _selectedProviderDevice;
    [ObservableProperty] private ProviderDevice? _providerDeviceFilter;
    [ObservableProperty] private string _remoteProviderDirectory = "";
    [ObservableProperty] private string _environmentFeedback = "";
    private Func<string, CancellationToken, Task<bool>>? _checkSshForEnrollment = null;

    public bool IsRemoteProvider => SelectedProviderDevice?.Host.Length > 0;
    public bool CanBrowseProviderExecutable => !IsRemoteProvider;
    public bool HasRemoteProviderDevices => ProviderDevices.Count > 1;
    public bool HasEnvironmentFeedback => EnvironmentFeedback.Length > 0;

    public void InitializeProviderDevices(IReadOnlyList<ProviderDevice> devices)
    {
        ProviderDevices.Clear();
        ProviderDevices.Add(new("", UiText.T("此设备")));
        foreach (var device in devices.Where(device => device is { Host: { Length: > 0 } host } && ProviderSetup.IsValidSshHost(host))
                     .DistinctBy(device => device.Host))
            ProviderDevices.Add(device);
        ProviderDeviceFilter = ProviderDevices[0];
        OnPropertyChanged(nameof(HasRemoteProviderDevices));
        RefreshThreadWorkspaceEnvironments();
    }

    private void ReadProviderDevice(ProviderConfiguration config, bool isNew)
    {
        SelectedProviderDevice = isNew ? ProviderDeviceFilter ?? ProviderDevices[0]
            : ProviderDevices.FirstOrDefault(device => device.Host == config.RemoteHost) ?? ProviderDevices[0];
        RemoteProviderDirectory = config.RemoteWorkingDirectory;
    }

    partial void OnSelectedProviderDeviceChanged(ProviderDevice? value)
    {
        if (_loadingProvider) return;
        if (IsRemoteProvider && Driver == ProviderDriverKind.Cursor && ProviderLoginOption?.Id == "sdk")
            ProviderLoginOption = LoginOptions.FirstOrDefault(option => option.Id == "cli");
        if (IsRemoteProvider && Driver == ProviderDriverKind.Codex && ProviderLoginOption?.Id == "managed")
            ProviderLoginOption = LoginOptions.FirstOrDefault(option => option.Id == "browser");
        if (IsRemoteProvider && Driver == ProviderDriverKind.AcpRegistry) UseLocalAcpCommand = true;
        InvalidateProviderCheck();
        NotifyProviderFields();
    }

    partial void OnProviderDeviceFilterChanged(ProviderDevice? value) => UpdateVisibleProviders();
    partial void OnRemoteProviderDirectoryChanged(string value) => InvalidateProviderCheck();
    partial void OnEnvironmentFeedbackChanged(string value) => OnPropertyChanged(nameof(HasEnvironmentFeedback));

    partial void OnEnvironmentConnectionChanged(string value)
    {
        if (!IsAddEnvironmentOpen) return;
        ContinueAddEnvironmentCancelCommand.Execute(null);
        EnvironmentFeedback = "";
    }

    private bool _publishingVisibleProviders;
    private bool _visibleProviderListRefreshScheduled;
    private long _visibleProviderListRevision;
    private long _publishedVisibleProviderListRevision;
    private bool VisibleProviderListIsCurrent => !_publishingVisibleProviders &&
        _publishedVisibleProviderListRevision == _visibleProviderListRevision;

    private void UpdateVisibleProviders()
    {
        ++_visibleProviderListRevision;
        PublishVisibleProviders();
        NotifyLocalProviderLastChecked();
    }

    private void PublishVisibleProviders()
    {
        // CollectionChanged/PropertyChanged subscribers can synchronously
        // choose another device or refresh the catalog. Never mutate the list
        // recursively while its notification is being delivered.
        if (_publishingVisibleProviders || VisibleProviderListIsCurrent) return;
        _publishingVisibleProviders = true;
        try
        {
            // One ordinary pass and one immediate replay cover the common
            // reentry; repeated churn yields to the dispatcher.
            for (var pass = 0; pass < 2; ++pass)
            {
                var revision = _visibleProviderListRevision;
                var host = ProviderDeviceFilter?.Host ?? "";
                var rows = _allProviders.Where(row => (row.Instance.Configuration?.RemoteHost ?? "") == host).ToArray();
                VisibleProviders.Clear();
                foreach (var row in rows)
                {
                    if (revision != _visibleProviderListRevision) break;
                    VisibleProviders.Add(row);
                }
                if (revision != _visibleProviderListRevision) continue;
                OnPropertyChanged(nameof(HasVisibleProviders));
                if (revision != _visibleProviderListRevision) continue;
                _publishedVisibleProviderListRevision = revision;
                return;
            }

            // Do not expose partially published rows from a retired visit
            // while waiting for the latest coalesced replay.
            VisibleProviders.Clear();
            OnPropertyChanged(nameof(HasVisibleProviders));
            if (!_visibleProviderListRefreshScheduled)
            {
                _visibleProviderListRefreshScheduled = true;
                Dispatcher.UIThread.Post(() =>
                {
                    _visibleProviderListRefreshScheduled = false;
                    PublishVisibleProviders();
                    NotifyLocalProviderLastChecked();
                }, DispatcherPriority.Background);
            }
        }
        finally { _publishingVisibleProviders = false; }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ContinueAddEnvironmentAsync(CancellationToken ct)
    {
        if (!IsAddEnvironmentOpen) return;
        var host = EnvironmentConnection.Trim();
        if (!ProviderSetup.IsValidSshHost(host))
        {
            EnvironmentFeedback = UiText.T("请输入有效的 SSH 主机或别名。");
            return;
        }
        EnvironmentFeedback = UiText.T("正在连接 SSH 设备…");
        bool IsCurrent() => !ct.IsCancellationRequested && IsAddEnvironmentOpen &&
            string.Equals(EnvironmentConnection.Trim(), host, StringComparison.Ordinal);
        try
        {
            var connected = await (_checkSshForEnrollment is { } check ? check(host, ct) : _providerSetup.CheckSshConnectionAsync(host, ct));
            if (!IsCurrent()) return;
            if (!connected)
            {
                EnvironmentFeedback = UiText.T("无法连接。请先在终端确认主机身份和 SSH 登录，再重试。");
                return;
            }
            ct.ThrowIfCancellationRequested();
            var label = string.IsNullOrWhiteSpace(EnvironmentName) ? host : EnvironmentName.Trim();
            var added = new ProviderDevice(host, label);
            var devices = ProviderDevices.Where(device => device.Host.Length > 0 && device.Host != host).Append(added).ToArray();
            ProviderDevicesChanged?.Invoke(devices);
            InitializeProviderDevices(devices);
            ProviderDeviceFilter = added;
            IsAddEnvironmentOpen = false;
            _ = RefreshProviderStatusesAsync();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or Win32Exception or InvalidOperationException or DbException)
        {
            if (IsCurrent()) EnvironmentFeedback = UiText.T("无法连接或保存 SSH 设备。");
        }
    }

    [RelayCommand]
    private void OpenSshEnvironmentTerminal()
    {
        var host = EnvironmentConnection.Trim();
        if (ProviderSetup.CreateSshTerminal(host) is not { } launch)
        {
            EnvironmentFeedback = UiText.T("请检查 SSH 主机名，并确认已安装 OpenSSH。");
            return;
        }
        try { NativeProviderLogin.Open(launch); }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException)
        {
            EnvironmentFeedback = UiText.T("无法打开 SSH 终端。");
        }
    }
}
