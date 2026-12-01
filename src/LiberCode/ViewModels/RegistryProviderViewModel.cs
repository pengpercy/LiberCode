using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed record RegistryDistributionOption(AcpRegistryDistribution Value)
{
    public string Label => Value.Kind == "binary"
        ? UiText.T("预编译二进制") : $"{Value.Kind} · {Value.Package}";
}

public sealed partial class SettingsViewModel
{
    private IReadOnlyList<AcpRegistryAgent> _registryAgents = [];
    private string _registryVersion = "";
    private string _registryDistribution = "";
    private bool _refreshingRegistrySelection;

    [ObservableProperty] private bool _useLocalAcpCommand;
    [ObservableProperty] private string _registrySearch = "";
    [ObservableProperty] private string _registryFeedback = "";
    [ObservableProperty] private AcpRegistryAgent? _selectedRegistryAgent;
    [ObservableProperty] private RegistryDistributionOption? _selectedRegistryDistribution;

    public IReadOnlyList<AcpRegistryAgent> RegistryMatches { get; private set; } = [];
    public IReadOnlyList<RegistryDistributionOption> RegistryDistributions { get; private set; } = [];
    public bool ShowRegistryBrowser => ShowProviderRegistryId && !UseLocalAcpCommand && !IsRemoteProvider;
    public bool ShowLocalProviderExecutable => !IsCursorSdk && (!ShowProviderRegistryId || UseLocalAcpCommand || IsRemoteProvider);
    public bool CanInstallRegistryAgent => SelectedRegistryAgent is not null && SelectedRegistryDistribution is not null;
    public string RegistryInstallVersion => _registryVersion.Length > 0 ? $"{ProviderRegistryId} · {_registryVersion} · {_registryDistribution}" : "";

    private void ReadRegistryConfiguration(ProviderConfiguration config, bool isNew)
    {
        UseLocalAcpCommand = IsRemoteProvider || !isNew && config.RegistryVersion.Length == 0;
        ProviderRegistryId = config.RegistryAgentId;
        _registryVersion = config.RegistryVersion;
        _registryDistribution = config.RegistryDistribution;
        RegistryFeedback = "";
        RegistrySearch = "";
        _refreshingRegistrySelection = true;
        SelectedRegistryAgent = _registryAgents.FirstOrDefault(agent => agent.Id == config.RegistryAgentId);
        _refreshingRegistrySelection = false;
        OnPropertyChanged(nameof(RegistryInstallVersion));
    }

    partial void OnUseLocalAcpCommandChanged(bool value)
    {
        InvalidateProviderCheck();
        OnPropertyChanged(nameof(ShowRegistryBrowser));
        OnPropertyChanged(nameof(ShowLocalProviderExecutable));
        if (!value && IsProviderInstanceOpen && _registryAgents.Count == 0)
            RefreshAcpRegistryCommand.Execute(null);
    }

    partial void OnRegistrySearchChanged(string value) => UpdateRegistryMatches();

    private void UpdateRegistryMatches()
    {
        var search = RegistrySearch.Trim();
        var selected = SelectedRegistryAgent;
        RegistryMatches = _registryAgents.Where(agent => agent.Id.Contains(search, StringComparison.OrdinalIgnoreCase)
            || agent.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (selected is not null && !RegistryMatches.Contains(selected))
            RegistryMatches = [selected, .. RegistryMatches];
        _refreshingRegistrySelection = true;
        OnPropertyChanged(nameof(RegistryMatches));
        SelectedRegistryAgent = selected;
        _refreshingRegistrySelection = false;
    }

    partial void OnSelectedRegistryAgentChanged(AcpRegistryAgent? value)
    {
        RegistryDistributions = value?.Distributions.Select(distribution => new RegistryDistributionOption(distribution)).ToArray() ?? [];
        OnPropertyChanged(nameof(RegistryDistributions));
        SelectedRegistryDistribution = RegistryDistributions.FirstOrDefault(option => option.Value.Kind == _registryDistribution)
            ?? RegistryDistributions.FirstOrDefault();
        if (!_refreshingRegistrySelection && value is not null && IsNewProvider && ProviderDisplayName == SelectedProvider?.Instance.DisplayName)
            ProviderDisplayName = value.Name;
        OnPropertyChanged(nameof(CanInstallRegistryAgent));
    }

    partial void OnSelectedRegistryDistributionChanged(RegistryDistributionOption? value) => OnPropertyChanged(nameof(CanInstallRegistryAgent));

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task RefreshAcpRegistryAsync(CancellationToken ct)
    {
        RegistryFeedback = UiText.T("正在读取 ACP Registry…");
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        request.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            _registryAgents = await _providerSetup.ReadRegistryAsync(request.Token);
            if (ct.IsCancellationRequested) return;
            UpdateRegistryMatches();
            if (SelectedRegistryAgent is null && ProviderRegistryId.Length > 0)
            {
                _refreshingRegistrySelection = true;
                SelectedRegistryAgent = _registryAgents.FirstOrDefault(agent => agent.Id == ProviderRegistryId);
                _refreshingRegistrySelection = false;
            }
            RegistryFeedback = "";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or OperationCanceledException)
        {
            RegistryFeedback = UiText.T("无法读取 ACP Registry。请检查网络后重试。");
        }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task InstallAcpRegistryAgentAsync(CancellationToken ct)
    {
        if (SelectedRegistryAgent is not { } agent || SelectedRegistryDistribution is not { } choice) return;
        RegistryFeedback = $"{UiText.T("正在安装")} {agent.Name} · {agent.Version}…";
        using var install = CancellationTokenSource.CreateLinkedTokenSource(ct);
        install.CancelAfter(TimeSpan.FromMinutes(8));
        try
        {
            await _providerSetup.InstallRegistryAgentAsync(agent, choice.Value, install.Token);
            if (ct.IsCancellationRequested || !IsProviderInstanceOpen || UseLocalAcpCommand) return;
            if (IsNewProvider && (ProviderDisplayName.Length == 0 || ProviderDisplayName == SelectedProvider?.Instance.DisplayName))
                ProviderDisplayName = agent.Name;
            ProviderRegistryId = agent.Id;
            _registryVersion = agent.Version;
            _registryDistribution = choice.Value.Kind;
            RegistryFeedback = UiText.T("安装完成，正在检测智能体。");
            OnPropertyChanged(nameof(RegistryInstallVersion));
            await DetectProviderAsync();
            if (!ct.IsCancellationRequested) RegistryFeedback = "";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (IsProviderInstanceOpen) RegistryFeedback = UiText.T("已取消安装。");
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or HttpRequestException
            or System.Text.Json.JsonException or Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            RegistryFeedback = $"{UiText.T("无法安装 ACP 智能体。")}{Environment.NewLine}{ex.Message}";
        }
    }
}
