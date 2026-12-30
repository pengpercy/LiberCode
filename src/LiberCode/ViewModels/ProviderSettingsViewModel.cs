using System.ComponentModel;
using System.Data.Common;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Lifecycle;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed record ProviderLoginOption(string Id, string Label);

public sealed partial class SettingsViewModel
{
    private readonly ProviderSetup _providerSetup;
    private readonly ProviderSecrets _providerSecrets;
    private CancellationTokenSource? _providerCheck;
    private CancellationTokenSource? _providerRefresh;
    // Presentation receipts belong to the exact installed observation, never
    // an instance id, a saved configuration, or the lifetime of a window.
    private readonly Dictionary<SettingsProvider, DateTimeOffset> _localProviderObservations =
        new(ReferenceEqualityComparer.Instance);

    public DateTimeOffset? LocalProviderLastCheckedAt
    {
        get
        {
            if (!VisibleProviderListIsCurrent || ProviderDeviceFilter?.Host is { Length: > 0 } ||
                !VisibleProviders.SequenceEqual(_allProviders.Where(row =>
                    string.IsNullOrEmpty(row.Instance.Configuration?.RemoteHost)), ReferenceEqualityComparer.Instance))
                return null;
            return VisibleProviders.Where(IsLocalCliObservation).Select(row =>
                _localProviderObservations.TryGetValue(row, out var checkedAt) ? (DateTimeOffset?)checkedAt : null).Max();
        }
    }
    public bool HasLocalProviderLastChecked => LocalProviderLastCheckedAt is not null;
    public string LocalProviderLastCheckedText => LocalProviderLastCheckedAt is { } checkedAt
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture,
            UiText.T("本机最近检测：{0:G}"), checkedAt.ToLocalTime()) : "";

    private static bool IsLocalCliObservation(SettingsProvider row) =>
        row.Instance.Configuration is { RemoteHost.Length: 0, ServerUrl.Length: 0 } config &&
        row.Instance.Driver is not (ProviderDriverKind.Antigravity or ProviderDriverKind.AcpRegistry) &&
        !(row.Instance.Driver == ProviderDriverKind.Cursor && config.LoginMethod == "sdk") &&
        !(row.Instance.Driver == ProviderDriverKind.Codex && config.LoginMethod == "managed");

    private void NotifyLocalProviderLastChecked()
    {
        OnPropertyChanged(nameof(LocalProviderLastCheckedAt));
        OnPropertyChanged(nameof(HasLocalProviderLastChecked));
        OnPropertyChanged(nameof(LocalProviderLastCheckedText));
    }
    private long _providerConfigurationRevision;
    private readonly BackgroundWorkGate _providerRefreshLifetime = new();

    internal bool StopProviderBackgroundRefresh() => _providerRefreshLifetime.Close();
    internal int ProviderRefreshCancellationFailureCount => _providerRefreshLifetime.CancellationFailureCount;
    private ProviderDetection? _draftDetection;
    private string _providerCredentialProfileId = "";
    private bool _loadingProvider;

    [ObservableProperty] private bool _providerAcpV2Preview;
    [ObservableProperty] private bool _isNewProvider;
    [ObservableProperty] private bool _isDetectingProvider;
    [ObservableProperty] private string _providerHome = "";
    [ObservableProperty] private string _providerArguments = "";
    [ObservableProperty] private string _providerAutoCompactWindow = "";
    [ObservableProperty] private string _providerHttpProxy = "";
    [ObservableProperty] private string _providerHttpsProxy = "";
    [ObservableProperty] private string _providerAllProxy = "";
    [ObservableProperty] private string _providerNoProxy = "";
    [ObservableProperty] private string _providerPiDirectory = "";
    [ObservableProperty] private string _providerSslCertFile = "";
    [ObservableProperty] private string _providerNodeExtraCaCerts = "";
    [ObservableProperty] private string _providerServer = "";
    [ObservableProperty] private string _providerSecret = "";
    [ObservableProperty] private string _providerProject = "";
    [ObservableProperty] private string _providerRegion = "";
    [ObservableProperty] private string _providerRegistryId = "";
    [ObservableProperty] private string _providerAuthMethodId = "";
    [ObservableProperty] private string _providerCustomModels = "";
    [ObservableProperty] private ProviderLoginOption? _providerLoginOption;

    internal bool IsRefreshingProviderStatuses => _providerRefresh is not null;

    internal bool PickerCatalogHasUnverifiedLogin(string instanceId) => _allProviders.Any(row =>
        row.Instance.InstanceId == instanceId && row.Health == ProviderHealth.ReadyWithUnknownLogin);

    internal string PickerStatus(string instanceId)
    {
        var provider = _allProviders.FirstOrDefault(row => row.Instance.InstanceId == instanceId);
        if (IsRefreshingProviderStatuses && provider?.Health is null)
            return UiText.T("正在检测安装和登录状态…");
        return provider?.Health is ProviderHealth.Ready or ProviderHealth.ReadyWithUnknownLogin
            ? UiText.T("提供方未返回可用模型") : provider?.StatusText ?? UiText.T("未检测");
    }

    internal void OpenProviderSettings(string? instanceId)
    {
        // An explicit local picker route must reveal the provider's own list,
        // not leave Cancel on an unrelated device. Keep remote routing and
        // detection behavior unchanged; this is a native presentation choice.
        if (instanceId is not null)
        {
            var matches = _allProviders.Where(row => row.Instance.InstanceId == instanceId).Take(2).ToArray();
            if (matches.Any(row => string.IsNullOrEmpty(row.Instance.Configuration?.RemoteHost)))
            {
                if (matches is not [var target] || EditorOpen() || !VisibleProviderListIsCurrent) return;
                var devices = ProviderDevices.Where(device => device.Host.Length == 0).Take(2).ToArray();
                if (devices is not [var local]) return;
                var priorFilter = ProviderDeviceFilter;
                var filterRevision = _visibleProviderListRevision;
                var pageRevision = _providerPageRevision + (SelectedPage?.IsProviderSection == true ? 0 : 1);
                OpenPage("Providers");
                // Page/list notifications may synchronously select another
                // scope or open an unsaved editor. Never overwrite that visit.
                if (!OwnsTarget() || !ReferenceEquals(ProviderDeviceFilter, priorFilter) ||
                    _visibleProviderListRevision != filterRevision) return;
                var changedFilter = !Equals(ProviderDeviceFilter, local);
                ProviderDeviceFilter = local;
                // Reentrant visits (including an away-and-back filter change)
                // retire this deep-link rather than reopening an older editor.
                // The filter is a record value, not a catalog-row identity.
                // Initialization can replace the local catalog object with an
                // equal Host/Label while the generated setter retains its
                // prior equal value. OwnsTarget still pins the unique actual
                // catalog record and exact target; the list is host-scoped.
                if (OwnsTarget() && Equals(ProviderDeviceFilter, local) &&
                    _visibleProviderListRevision == filterRevision + (changedFilter ? 1 : 0))
                    OpenProviderInstance(target);
                return;

                bool OwnsTarget() => !EditorOpen() && SelectedPage?.IsProviderSection == true &&
                    _providerPageRevision == pageRevision && VisibleProviderListIsCurrent &&
                    _allProviders.Count(row => row.Instance.InstanceId == instanceId) == 1 &&
                    _allProviders.Any(row => ReferenceEquals(row, target)) &&
                    ProviderDevices.Count(device => device.Host.Length == 0) == 1 &&
                    ProviderDevices.Any(device => ReferenceEquals(device, local));
            }
        }

        OpenPage("Providers");
        if (instanceId is not null)
            OpenProviderInstance(_allProviders.FirstOrDefault(row => row.Instance.InstanceId == instanceId));

        bool EditorOpen() => IsProviderInstanceOpen || IsAddProviderOpen || IsAddEnvironmentOpen || IsResetConfirmOpen;
    }

    private ProviderDriverKind Driver => SelectedProvider?.Instance.Driver ?? ProviderDriverKind.Codex;
    public string ProviderDefaultExecutable => ProviderSetup.DefaultExecutable(Driver);
    public string ProviderTitle => IsNewProvider ? UiText.T("配置提供方") : UiText.T("提供方实例");
    public string ProviderSaveLabel => UiText.T(IsNewProvider ? "添加提供方" : "保存");
    public bool ShowProviderHome => !IsManagedCodex && Driver is ProviderDriverKind.Codex or ProviderDriverKind.Claude;
    public bool ShowProviderProxy => !IsRemoteProvider;
    public bool ShowProviderAutoCompactWindow => Driver == ProviderDriverKind.Claude;
    public string ProviderHomeLabel => Driver == ProviderDriverKind.Codex ? "CODEX_HOME" : "CLAUDE_CONFIG_DIR";
    public bool ShowProviderLocalPaths => !IsRemoteProvider &&
        (Driver != ProviderDriverKind.OpenCode || string.IsNullOrWhiteSpace(ProviderServer));
    public bool ShowProviderPiDirectory => ShowProviderLocalPaths && Driver == ProviderDriverKind.Pi;
    public bool ShowProviderServer => !IsRemoteProvider && (Driver is ProviderDriverKind.OpenCode || Driver == ProviderDriverKind.Claude && ProviderLoginOption?.Id == "api-key");
    public bool ShowProviderRegistryId => Driver == ProviderDriverKind.AcpRegistry;
    public bool ShowAcpV2Preview => ShowProviderRegistryId;
    public string AcpV2PreviewDescription => UiText.T(IsRemoteProvider
        ? "需在已登记的 SSH 设备上安装并登录智能体。仅支持远程项目中的全权限纯文本，不传输本机附件。"
        : "仅限本地、已登录的智能体。支持全权限文本、智能体声明的图片输入及部分前台工具审批，回复会实时更新。");
    private ProviderDevice? RegisteredProviderDevice(ProviderInstanceInfo provider) =>
        provider.Configuration?.RemoteHost is { Length: > 0 } host
            ? ProviderDevices.SingleOrDefault(device => device.Host == host) : null;
    public bool ShowProviderCloud => !IsRemoteProvider && Driver == ProviderDriverKind.Antigravity && ProviderLoginOption?.Id is "oauth-business" or "agent-platform";
    public bool ShowProviderSecret => !IsRemoteProvider && (Driver is ProviderDriverKind.Cursor or ProviderDriverKind.Grok or ProviderDriverKind.Kiro
        || Driver == ProviderDriverKind.OpenCode && !string.IsNullOrWhiteSpace(ProviderServer)
        || Driver == ProviderDriverKind.Claude && ProviderLoginOption?.Id == "api-key"
        || Driver == ProviderDriverKind.Antigravity && ProviderLoginOption?.Id is "gemini-api-key" or "agent-platform");
    public string ProviderSecretLabel => UiText.T(Driver == ProviderDriverKind.OpenCode ? "服务器密码" : "API 密钥");
    public bool HasLoginOptions => LoginOptions.Count > 0;
    public IReadOnlyList<ProviderLoginOption> LoginOptions { get; private set; } = [];

    private IReadOnlyList<ProviderLoginOption> BuildLoginOptions() => Driver switch
    {
        ProviderDriverKind.Codex => [Option("managed", "连接 ChatGPT（独立账号目录）"), Option("browser", "使用现有 Codex 目录"), Option("device", "使用设备代码登录")],
        ProviderDriverKind.Claude => [Option("subscription", "Claude 订阅"), Option("console", "Anthropic Console"), Option("api-key", "API 密钥")],
        ProviderDriverKind.Cursor => [Option("sdk", "Cursor SDK"), Option("cli", "现有 Cursor CLI")],
        ProviderDriverKind.Antigravity => [Option("oauth-personal", "Google 账号"), Option("oauth-business", "Gemini Enterprise"),
            Option("gemini-api-key", "Gemini API 密钥"), Option("agent-platform", "Agent Platform (Vertex AI)")],
        _ => []
    };
    public bool CanOpenProviderGuide => ProviderSetup.SetupUrl(Driver) is not null;
    private ProviderAuthMethod? AcpAuth => _draftDetection?.AuthMethods?.FirstOrDefault(method =>
        string.IsNullOrWhiteSpace(ProviderAuthMethodId) || method.Id == ProviderAuthMethodId.Trim());
    public bool CanSignInToProvider => _draftDetection?.Instance.IsAvailable == true
        && _draftDetection.Health != ProviderHealth.AntigravityRuntimeIncompatible
        && (Driver != ProviderDriverKind.AcpRegistry || AcpAuth is { Type: "terminal" or "agent" or "" })
        && !(Driver == ProviderDriverKind.OpenCode && ShowProviderSecret)
        && !(ShowProviderSecret && (Driver is ProviderDriverKind.Claude or ProviderDriverKind.Antigravity || ProviderSecret.Length > 0));
    public bool HasProviderFeedback => ProviderFeedback.Length > 0;
    public string ProviderSetupHint => UiText.T(Driver switch
    {
        ProviderDriverKind.Cursor when IsCursorSdk => "使用 Cursor 账户登录，或输入 Cursor API 密钥。",
        ProviderDriverKind.Pi => "Pi 会读取 ~/.pi/agent 中的配置。需要切换配置时，用 --agent-dir 指定目录。打开 Pi 后可输入 /login 登录。",
        ProviderDriverKind.OpenCode => "留空使用本地 OpenCode；连接已有服务器时填写地址和可选密码。模型账号在 OpenCode 中配置。",
        ProviderDriverKind.AcpRegistry => "从注册表选择并安装智能体，或填写已安装的本地命令。",
        ProviderDriverKind.Codex when IsManagedCodex => "浏览器授权后，此实例会使用独立的 Codex 账号目录。",
        ProviderDriverKind.Codex => "使用 Codex 登录，或在 CODEX_HOME 中配置模型提供方及其凭据。",
        ProviderDriverKind.Muse => "在终端运行 Muse 登录，然后回到这里重新检测。",
        _ => "留空使用自动检测路径。可以先保存，安装或登录后再检测。"
    });

    private static ProviderLoginOption Option(string id, string label) => new(id, UiText.T(label));

    [RelayCommand]
    private void OpenAddProvider()
    {
        CloseOverlays();
        IsAddProviderOpen = true;
    }

    [RelayCommand]
    private void ChooseProvider(SettingsProvider? provider) => OpenProviderForm(provider, isNew: true);

    [RelayCommand]
    private void OpenProviderInstance(SettingsProvider? provider) => OpenProviderForm(provider, isNew: false);

    private void OpenProviderForm(SettingsProvider? provider, bool isNew)
    {
        if (provider is null) return;
        CloseOverlays();
        _loadingProvider = true;
        IsNewProvider = isNew;
        var instance = provider.Instance;
        if (isNew && _allProviders.Any(item => item.Instance.InstanceId == instance.InstanceId))
        {
            var suffix = 2;
            while (_allProviders.Any(item => item.Instance.InstanceId == $"{instance.InstanceId}-{suffix}")) suffix++;
            instance = instance with { InstanceId = $"{instance.InstanceId}-{suffix}", DisplayName = $"{instance.DisplayName} {suffix}" };
        }
        SelectedProvider = provider with { Instance = instance };
        var config = instance.Configuration ?? new();
        _providerCredentialProfileId = isNew ? Guid.NewGuid().ToString("N") : config.CredentialProfileId;
        ReadProviderDevice(config, isNew);
        ProviderPath = config.BinaryPath;
        ProviderDisplayName = instance.DisplayName;
        ProviderHome = config.HomePath;
        ProviderArguments = config.LaunchArguments;
        ProviderAutoCompactWindow = config.AutoCompactWindow ?? "";
        ProviderHttpProxy = config.Proxy?.Http ?? "";
        ProviderHttpsProxy = config.Proxy?.Https ?? "";
        ProviderAllProxy = config.Proxy?.All ?? "";
        ProviderNoProxy = config.Proxy?.NoProxy ?? "";
        ProviderPiDirectory = config.LocalPaths?.PiAgentDirectory ?? "";
        ProviderSslCertFile = config.LocalPaths?.SslCertFile ?? "";
        ProviderNodeExtraCaCerts = config.LocalPaths?.NodeExtraCaCerts ?? "";
        ProviderServer = config.ServerUrl;
        ProviderProject = config.CloudProject;
        ProviderRegion = config.CloudRegion;
        ReadRegistryConfiguration(config, isNew);
        ProviderAuthMethodId = Driver == ProviderDriverKind.AcpRegistry ? config.LoginMethod : "";
        ProviderAcpV2Preview = config.AcpV2Preview;
        ProviderCustomModels = config.CustomModels;
        OpenProviderCustomModelRows(SelectedProvider!, config.CustomModels);
        LoginOptions = BuildLoginOptions();
        OnPropertyChanged(nameof(LoginOptions));
        var loginMethod = Driver switch
        {
            ProviderDriverKind.Cursor when IsRemoteProvider || !isNew && config.LoginMethod.Length == 0 => "cli",
            ProviderDriverKind.Codex when IsRemoteProvider || !isNew && config.LoginMethod.Length == 0 => "browser",
            _ => config.LoginMethod
        };
        ProviderLoginOption = LoginOptions.FirstOrDefault(option => option.Id == loginMethod) ?? LoginOptions.FirstOrDefault();
        ProviderFeedback = "";
        try { ProviderSecret = isNew ? "" : _providerSecrets.Read(instance.InstanceId); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ProviderFeedback = UiText.T("无法读取提供方凭据。");
        }
        _loadingProvider = false;
        NotifyProviderFields();
        IsProviderInstanceOpen = true;
        OnPropertyChanged(nameof(CanAddProviderCustomModel));
        _providerOrderInitialConfiguration = ReadProviderDraft(instance).Configuration;
        RefreshProviderModelOrder();
        if (ShowRegistryBrowser && _registryAgents.Count == 0) RefreshAcpRegistryCommand.Execute(null);
        if (!ShowRegistryBrowser || _registryVersion.Length > 0)
            _ = DetectProviderCoreAsync(refreshAntigravityModels: false);
    }

    private ProviderInstanceInfo ReadProviderDraft(ProviderInstanceInfo source) => source with
    {
        DisplayName = string.IsNullOrWhiteSpace(ProviderDisplayName) ? source.DisplayName : ProviderDisplayName.Trim(),
        Configuration = new ProviderConfiguration(ShowLocalProviderExecutable ? ProviderPath.Trim() : "", ProviderHome.Trim(), ProviderArguments.Trim(),
            Driver == ProviderDriverKind.AcpRegistry ? ProviderAuthMethodId.Trim() : ProviderLoginOption?.Id ?? "", ShowProviderServer ? ProviderServer.Trim() : "", ProviderProject.Trim(), ProviderRegion.Trim(),
            ShowRegistryBrowser ? ProviderRegistryId.Trim() : "", ProviderCustomModels.Trim(),
            ShowRegistryBrowser ? _registryVersion : "", ShowRegistryBrowser ? _registryDistribution : "",
            SelectedProviderDevice?.Host ?? "", RemoteProviderDirectory.Trim(), _providerCredentialProfileId, ReadProviderProxyDraft(),
            ShowAcpV2Preview && ProviderAcpV2Preview, ReadProviderLocalPathsDraft(),
            ShowProviderAutoCompactWindow && !string.IsNullOrWhiteSpace(ProviderAutoCompactWindow)
                ? ProviderAutoCompactWindow.Trim() : null)
    };

    private ProviderLocalPaths? ReadProviderLocalPathsDraft()
    {
        if (!ShowProviderLocalPaths) return null;
        var paths = new ProviderLocalPaths(ShowProviderPiDirectory ? ProviderPiDirectory.Trim() : "",
            ProviderSslCertFile.Trim(), ProviderNodeExtraCaCerts.Trim());
        return paths == new ProviderLocalPaths() ? null : paths;
    }

    private ProviderProxySettings? ReadProviderProxyDraft()
    {
        if (!ShowProviderProxy) return null;
        var proxy = new ProviderProxySettings(ProviderHttpProxy.Trim(), ProviderHttpsProxy.Trim(),
            ProviderAllProxy.Trim(), ProviderNoProxy.Trim());
        return proxy == new ProviderProxySettings() ? null : proxy;
    }

    partial void OnProviderAcpV2PreviewChanged(bool value) => InvalidateProviderCheck();
    partial void OnProviderHttpProxyChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderHttpsProxyChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderAllProxyChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderPiDirectoryChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderSslCertFileChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderNodeExtraCaCertsChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderNoProxyChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderPathChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderHomeChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderArgumentsChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderAutoCompactWindowChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderSecretChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderProjectChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderRegionChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderRegistryIdChanged(string value) => InvalidateProviderCheck();
    partial void OnProviderAuthMethodIdChanged(string value) => OnPropertyChanged(nameof(CanSignInToProvider));
    partial void OnProviderCustomModelsChanged(string value)
    {
        // Invalidation notifies feedback and detection properties synchronously.
        // Those callbacks may open another editor (even with the same backing
        // text) or replace this one's collection before we resume.
        var owner = _customModelRowsOwner;
        var rows = _providerCustomModelRows;
        var owned = OwnsCustomModelRows();
        if (value != ProviderCustomModels) return;
        InvalidateProviderCheck();
        if (owned && OwnsCustomModelRows() && ReferenceEquals(owner, _customModelRowsOwner) &&
            ReferenceEquals(rows, _providerCustomModelRows) && value == ProviderCustomModels)
            ReconcileProviderCustomModelRows(value);
    }
    partial void OnProviderServerChanged(string value) { InvalidateProviderCheck(); NotifyProviderFields(); }
    partial void OnProviderLoginOptionChanged(ProviderLoginOption? value)
    {
        if (!_loadingProvider)
        {
            SignInToProviderCancelCommand.Execute(null);
            ProviderAuthorizationUrl = null;
        }
        InvalidateProviderCheck();
        NotifyProviderFields();
    }
    partial void OnProviderFeedbackChanged(string value) => OnPropertyChanged(nameof(HasProviderFeedback));

    private void NotifyProviderFields()
    {
        if (_loadingProvider) return;
        foreach (var property in new[] { nameof(ProviderDefaultExecutable), nameof(ProviderTitle), nameof(ProviderSaveLabel),
            nameof(ShowProviderHome), nameof(ProviderHomeLabel), nameof(ShowProviderAutoCompactWindow),
            nameof(ShowProviderProxy), nameof(ShowProviderLocalPaths), nameof(ShowProviderPiDirectory), nameof(ShowProviderServer), nameof(ShowProviderRegistryId), nameof(ShowAcpV2Preview), nameof(AcpV2PreviewDescription),
            nameof(ShowProviderCloud), nameof(ShowProviderSecret), nameof(ProviderSecretLabel), nameof(HasLoginOptions),
            nameof(CanOpenProviderGuide), nameof(CanSignInToProvider), nameof(ProviderSetupHint),
            nameof(ShowRegistryBrowser), nameof(ShowLocalProviderExecutable), nameof(IsRemoteProvider), nameof(CanBrowseProviderExecutable), nameof(IsCursorSdk), nameof(IsManagedCodex), nameof(CanDisconnectProviderAccount), nameof(ShowCursorSdkInstall), nameof(ShowProviderBrowserLogin) })
            OnPropertyChanged(property);
    }

    private void CancelProviderDetection()
    {
        _providerCheck?.Cancel();
        _providerCheck = null;
        IsDetectingProvider = false;
        _draftDetection = null;
        OnPropertyChanged(nameof(CanSignInToProvider));
        OnPropertyChanged(nameof(CanDisconnectProviderAccount));
    }

    private void InvalidateProviderCheck()
    {
        if (_loadingProvider) return;
        CancelProviderDetection();
        ProviderFeedback = "";
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task DetectProviderAsync() => DetectProviderCoreAsync(refreshAntigravityModels: true);

    private async Task DetectProviderCoreAsync(bool refreshAntigravityModels)
    {
        if (!IsProviderInstanceOpen || SelectedProvider is not { } selected || !CanReadProviderCustomModelDraft()) return;
        CancelProviderDetection();
        var instance = ReadProviderDraft(selected.Instance);
        if (ShowRegistryBrowser && instance.Configuration!.RegistryVersion.Length == 0)
        {
            ProviderFeedback = UiText.T("请先安装选中的 ACP 智能体。");
            return;
        }
        var secret = ShowProviderSecret ? ProviderSecret.Trim() : "";
        var device = RegisteredProviderDevice(instance);
        if (ProviderSetup.Validate(instance.Driver, instance.Configuration!, secret) is { } message)
        {
            ProviderFeedback = UiText.T(message);
            return;
        }
        using var check = new CancellationTokenSource();
        _providerCheck = check;
        IsDetectingProvider = true;
        ProviderFeedback = UiText.T(Driver == ProviderDriverKind.Antigravity ? "正在检查 Antigravity 是否可用。" :
            Driver == ProviderDriverKind.Pi ? "正在检查提供方状态" :
            Driver == ProviderDriverKind.Muse ? "正在检查 Muse Code CLI 是否可用…" : "正在检测安装和登录状态…");
        try
        {
            var detected = await Task.Run(() => instance.Driver == ProviderDriverKind.Antigravity && !refreshAntigravityModels
                ? _providerSetup.CheckAntigravityHealthAsync(instance, secret, check.Token)
                : _providerSetup.DetectAsync(instance, secret, check.Token, ProviderUpdateChecksEnabled, registeredAcpDevice: device));
            if (_providerCheck != check) return;
            _draftDetection = detected;
            RefreshProviderModelOrder();
            var feedback = new SettingsProvider(detected.Instance, detected.Health, detected.Executable,
                detected.Detail, detected.Version, detected.DetailValues);
            if (!refreshAntigravityModels && instance.Driver == ProviderDriverKind.Antigravity &&
                detected.Health == ProviderHealth.InstalledWithUncheckedLogin && selected.Health is not null &&
                selected.Executable == detected.Executable && selected.Instance.Configuration == instance.Configuration &&
                (detected.Version is null || selected.Version is null || selected.Version == detected.Version))
                feedback = selected with { Version = detected.Version ?? selected.Version };
            ProviderFeedback = feedback.DetectionFeedback;
            if (Driver == ProviderDriverKind.AcpRegistry && AcpAuth is { } method)
            {
                ProviderFeedback += $"\n{method.Label}";
                if (method.EnvironmentVariables.Count > 0)
                    ProviderFeedback += $"\n{UiText.T("需要设置环境变量")}: {string.Join(", ", method.EnvironmentVariables)}";
            }
            OnPropertyChanged(nameof(CanSignInToProvider));
            OnPropertyChanged(nameof(CanDisconnectProviderAccount));
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested) { }
        finally
        {
            if (_providerCheck == check)
            {
                _providerCheck = null;
                IsDetectingProvider = false;
            }
        }
    }

    [RelayCommand]
    private void SaveProviderInstance()
    {
        if (!IsProviderInstanceOpen || SelectedProvider is not { } selected || !CanReadProviderCustomModelDraft()) return;
        var instance = ReadProviderDraft(selected.Instance);
        if (ShowRegistryBrowser && instance.Configuration!.RegistryVersion.Length == 0)
        {
            ProviderFeedback = UiText.T("请先安装选中的 ACP 智能体。");
            return;
        }
        var secret = ShowProviderSecret ? ProviderSecret.Trim() : "";
        if (ProviderSetup.Validate(instance.Driver, instance.Configuration!, secret) is { } message)
        {
            ProviderFeedback = UiText.T(message);
            return;
        }
        var detection = _draftDetection;
        try
        {
            var previousSecret = _providerSecrets.Read(instance.InstanceId);
            if (instance.Driver == ProviderDriverKind.Antigravity &&
                detection?.Health == ProviderHealth.InstalledWithUncheckedLogin &&
                selected.Health is ProviderHealth.Ready or ProviderHealth.SignedOut &&
                detection.Executable == selected.Executable && instance.Configuration == selected.Instance.Configuration &&
                (detection.Version is null || selected.Version is null || detection.Version == selected.Version) &&
                string.Equals(secret, previousSecret, StringComparison.Ordinal))
                detection = new(selected.Instance, selected.Health.Value, selected.Executable)
                { Detail = selected.Detail, Version = detection.Version ?? selected.Version, DetailValues = selected.DetailValues };
            var row = detection is null ? new(instance with { IsAvailable = false, IsAuthenticated = false, Models = [], ModelUpdateRequirements = null, ModelUpdateChannel = null, NewModelIds = null })
                : new SettingsProvider(detection.Instance with { DisplayName = instance.DisplayName }, detection.Health, detection.Executable, detection.Detail, detection.Version, detection.DetailValues);
            if (previousSecret != secret) _providerSecrets.Write(instance.InstanceId, secret);
            try { ReplaceProvider(row, persist: true); }
            catch
            {
                if (previousSecret != secret) _providerSecrets.Write(instance.InstanceId, previousSecret);
                throw;
            }
            if (instance.Driver == ProviderDriverKind.Antigravity && detection is null &&
                (previousSecret != secret || selected.Instance.Configuration != instance.Configuration))
                _providerSetup.InvalidateAntigravityInventory(instance.InstanceId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or DbException)
        {
            ProviderFeedback = UiText.T("无法保存提供方配置或凭据。");
            return;
        }
        ProviderDeviceFilter = SelectedProviderDevice;
        CloseOverlays();
        if (detection is null) _ = RefreshProviderStatusesAsync();
    }

    internal sealed record ProviderRemovalReview(SettingsProvider Selected, SettingsProvider Registered, long Revision);

    internal async Task<ProviderRemovalReview?> ReviewProviderRemovalAsync(Func<ProviderInstanceInfo, Task<bool>> confirm)
    {
        if (!IsProviderInstanceOpen || IsNewProvider || SelectedProvider is not { } selected)
            return null;
        var matches = _allProviders.Where(row => row.Instance.InstanceId == selected.Instance.InstanceId).Take(2).ToArray();
        if (matches is not [var registered] || registered.Instance.Configuration != selected.Instance.Configuration)
            return null;
        var review = new ProviderRemovalReview(selected, registered, _providerConfigurationRevision);
        return await confirm(registered.Instance) && CanRemoveReviewedProvider(review) ? review : null;
    }

    private bool CanRemoveReviewedProvider(ProviderRemovalReview review) =>
        IsProviderInstanceOpen && !IsNewProvider && ReferenceEquals(SelectedProvider, review.Selected) &&
        _providerConfigurationRevision == review.Revision && _allProviders.Any(row => ReferenceEquals(row, review.Registered));

    internal void RemoveReviewedProvider(ProviderRemovalReview review)
    {
        if (!CanRemoveReviewedProvider(review)) return;
        var selected = review.Registered;
        try
        {
            var remaining = _allProviders.Where(row => row.Instance.InstanceId != selected.Instance.InstanceId).ToArray();
            var previousSecret = _providerSecrets.Read(selected.Instance.InstanceId);
            _providerSecrets.Write(selected.Instance.InstanceId, "");
            try { ProviderConfigurationChanged?.Invoke(remaining.Select(row => row.Instance).ToArray()); }
            catch
            {
                if (previousSecret.Length > 0) _providerSecrets.Write(selected.Instance.InstanceId, previousSecret);
                throw;
            }
            if (selected.Instance.Driver == ProviderDriverKind.Antigravity)
                _providerSetup.InvalidateAntigravityInventory(selected.Instance.InstanceId);
            if (selected.Instance.Driver == ProviderDriverKind.Cursor) _providerSetup.LogoutCursorSdk(ProviderSetup.OwnedCredentialId(selected.Instance));
            ++_providerConfigurationRevision;
            SyncProviders(remaining);
            ProviderInstanceRetired?.Invoke(selected.Instance);
            CloseOverlays();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or DbException)
        {
            ProviderFeedback = UiText.T("无法移除提供方配置或凭据。");
        }
    }

    public event Action<IReadOnlyList<ProviderInstanceInfo>>? ProviderConfigurationChanged;
    internal event Action<ProviderInstanceInfo>? ProviderInstanceRetired;

    private void ReplaceProvider(SettingsProvider provider, bool persist)
    {
        var next = _allProviders.ToList();
        var index = next.FindIndex(row => row.Instance.InstanceId == provider.Instance.InstanceId);
        if (index < 0) next.Add(provider);
        else next[index] = provider;
        if (persist)
        {
            ProviderConfigurationChanged?.Invoke(next.Select(row => row.Instance).ToArray());
            ++_providerConfigurationRevision;
        }
        SyncProviders(next);
    }

    internal (bool Authenticated, string Detail)? GetLocalClaudePublicDiagnostic(string instanceId)
    {
        var row = _allProviders.FirstOrDefault(item => item.Instance.InstanceId == instanceId);
        if (row is not { Instance.Driver: ProviderDriverKind.Claude, Health: ProviderHealth.Unverified } ||
            !string.IsNullOrEmpty(row.Instance.Configuration?.RemoteHost) || row.DetailValues is { Count: > 0 })
            return null;
        // Only public fixed probe outcomes are shown in conversation surfaces.
        // Never render raw stderr, configured paths, values, or arguments.
        var detail = row.Detail switch
        {
            "Claude Agent CLI 已安装，但运行失败。" => "Claude Agent CLI 已安装，但运行失败。",
            "Claude Agent CLI 已安装，但运行失败。运行命令时超时。" => "Claude Agent CLI 已安装，但运行失败。运行命令时超时。",
            "无法执行 Claude Agent CLI 状态检查。" => "无法执行 Claude Agent CLI 状态检查。",
            _ => null
        };
        return detail is null ? null : (row.Instance.IsAuthenticated, detail);
    }

    internal (string Installed, string Required)? GetLocalModelCompatibility(string instanceId, ProviderDriverKind driver, string modelId)
    {
        var row = _allProviders.FirstOrDefault(item => item.Instance.InstanceId == instanceId);
        if (driver is not (ProviderDriverKind.Codex or ProviderDriverKind.Claude) ||
            row is not { Health: ProviderHealth.Ready, Instance.IsAvailable: true,
                Instance.IsAuthenticated: true, Version.Length: > 0 and <= 32 } ||
            row.Instance.Driver != driver ||
            !string.IsNullOrEmpty(row.Instance.Configuration?.RemoteHost) ||
            row.Instance.Models.Any(item => item.Id == modelId) ||
            row.Instance.ModelUpdateRequirements is not { Count: > 0 and <= 256 } requirements ||
            !System.Version.TryParse(row.Version, out var installed) || installed.Build < 0 || installed.Revision >= 0)
            return null;
        var matches = requirements.Where(item => item.Slug == modelId).Take(2).ToArray();
        if (matches is not [{ MinimumVersion.Length: > 0 and <= 32 } match] ||
            !System.Version.TryParse(match.MinimumVersion, out var required) || required.Build < 0 || required.Revision >= 0 ||
            installed >= required)
            return null;
        return (installed.ToString(), required.ToString());
    }

    private void SyncProviders(IReadOnlyList<SettingsProvider> rows)
    {
        _allProviders.Clear();
        _allProviders.AddRange(rows);
        foreach (var retired in _localProviderObservations.Keys.Where(old =>
            !rows.Any(row => ReferenceEquals(row, old))).ToArray())
            _localProviderObservations.Remove(retired);
        UpdateVisibleProviders();
        if (SelectedPage?.Name == UsagePage) RefreshAccountUsageProviders();
        ProvidersChanged?.Invoke(rows.Select(item => item.Instance).ToArray());
    }

    public Task RefreshProviderStatusesAsync() => RefreshProviderStatusesCoreAsync(interactive: false);

    [RelayCommand]
    private Task RefreshProviderStatusesManuallyAsync() =>
        RefreshProviderStatusesCoreAsync(interactive: false, refreshAntigravityModels: true);

    internal Task RefreshProviderStatusesForPickerAsync() => RefreshProviderStatusesCoreAsync(interactive: true);

    internal async Task<ProviderInstanceInfo?> ProbeScheduledWorkerProviderAsync(ProviderInstanceInfo provider, CancellationToken token)
    {
        if (provider.Driver != ProviderDriverKind.Codex || !string.IsNullOrEmpty(provider.Configuration?.RemoteHost) ||
            !string.IsNullOrWhiteSpace(provider.Configuration?.LaunchArguments)) return null;
        try
        {
            var result = await Task.Run(() => _providerSetup.DetectAsync(provider,
                _providerSecrets.Read(provider.InstanceId), token, checkModelUpdateChannel: false,
                offlineExecutableResolution: true), token);
            // Cached catalog labels, a signed-out probe, login UI,
            // or another provider cannot establish authenticated readiness.
            return result is { Health: ProviderHealth.Ready, Instance: { IsAvailable: true, IsAuthenticated: true } ready }
                ? ready : null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private async Task RefreshProviderStatusesCoreAsync(bool interactive, bool refreshAntigravityModels = false)
    {
        // A picker-triggered refresh must never cancel the initial or explicit
        // live check that can discover Antigravity authentication and models.
        if (interactive && _providerRefresh is not null) return;
        var enabled = ProviderUpdateChecksEnabled;
        using var request = _providerRefreshLifetime.TryBeginDistinct((interactive, refreshAntigravityModels, enabled, _providerConfigurationRevision));
        if (request is null || request.Cancellation.IsCancellationRequested) return;
        var refresh = request.Cancellation;
        _providerRefresh?.Cancel();
        _providerRefresh = refresh;
        OnPropertyChanged(nameof(IsRefreshingProviderStatuses));
        var catalogRevision = _providerSetup.ModelManifestRevision;
        var permitsFeed = _allProviders.Any(provider => provider.Instance.Driver is ProviderDriverKind.Claude or ProviderDriverKind.Codex);
        // Keep the catalog fetch shared and independent from a particular picker/window.
        var manifest = enabled && permitsFeed
            ? Task.Run(() => _providerSetup.RefreshModelManifestAsync(true, interactive), _providerRefreshLifetime.Token)
            : Task.FromResult(false);
        try
        {
            // Keep live results intact; a passive picker refresh may only establish
            // local installation for an Antigravity instance not yet checked.
            await ProbeAsync(_allProviders.Where(row => !interactive ||
                row.Instance.Driver != ProviderDriverKind.Antigravity ||
                (row.Health is null && string.IsNullOrEmpty(row.Instance.Configuration?.RemoteHost))).ToArray(), enabled);
            await manifest.WaitAsync(refresh.Token);
            if (_providerSetup.ModelManifestRevision != catalogRevision && !refresh.IsCancellationRequested && _providerRefresh == refresh)
                await ProbeAsync(_allProviders.Where(row => row.Instance.Driver is ProviderDriverKind.Claude or ProviderDriverKind.Codex).ToArray(),
                    ProviderUpdateChecksEnabled);
        }
        catch (OperationCanceledException) when (refresh.IsCancellationRequested) { }
        finally
        {
            if (_providerRefresh == refresh)
            {
                _providerRefresh = null;
                RefreshProviderManifestHelp();
            }
            OnPropertyChanged(nameof(IsRefreshingProviderStatuses));
        }

        Task ProbeAsync(SettingsProvider[] snapshot, bool checkChannels) =>
            Task.WhenAll(snapshot.Select(async provider =>
            {
                ProviderDetection result;
                var device = RegisteredProviderDevice(provider.Instance);
                try
                {
                    result = await Task.Run(() =>
                    {
                        var secret = _providerSecrets.Read(provider.Instance.InstanceId);
                        if (provider.Instance.Driver != ProviderDriverKind.Antigravity || refreshAntigravityModels)
                            return _providerSetup.DetectAsync(provider.Instance, secret, refresh.Token, checkChannels, offlineExecutableResolution: true, registeredAcpDevice: device);
                        return interactive
                            ? Task.FromResult(_providerSetup.InspectCachedAntigravityReadiness(provider.Instance, secret, refresh.Token))
                            : _providerSetup.CheckAntigravityHealthAsync(provider.Instance, secret, refresh.Token);
                    }, refresh.Token);
                }
                catch (OperationCanceledException) when (refresh.IsCancellationRequested) { return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result = new(provider.Instance with { IsAuthenticated = false, Models = [], ModelUpdateRequirements = null, ModelUpdateChannel = null, NewModelIds = null }, ProviderHealth.Unverified);
                }
                if (provider.Instance.Driver != ProviderDriverKind.Antigravity)
                    result = ProviderCatalogAvailability.RetainModelMetadata(provider.Instance, result);
                else if (result.Health == ProviderHealth.InstalledWithUncheckedLogin &&
                    provider.Health is ProviderHealth.Ready or ProviderHealth.SignedOut &&
                    provider.Executable == result.Executable &&
                    (result.Version is null || provider.Version is null || provider.Version == result.Version))
                    return; // Availability cannot supersede explicit observations of authentication.
                // A concurrent edit or removal owns the newer row.
                if (!refresh.IsCancellationRequested && _allProviders.Any(row => ReferenceEquals(row, provider)))
                {
                    var observed = new SettingsProvider(result.Instance, result.Health, result.Executable,
                        result.Detail, result.Version, result.DetailValues);
                    // Do not count a cached passive picker result, an invalid
                    // or inconclusive check, or a different configuration.
                    if (!interactive && ReferenceEquals(_providerRefresh, refresh) &&
                        IsLocalCliObservation(provider) && IsLocalCliObservation(observed) &&
                        result.Health is (ProviderHealth.Missing or ProviderHealth.SignedOut or ProviderHealth.Ready) &&
                        provider.Instance.InstanceId == result.Instance.InstanceId &&
                        provider.Instance.Driver == result.Instance.Driver &&
                        provider.Instance.Configuration == result.Instance.Configuration &&
                        _allProviders.Count(row => row.Instance.InstanceId == provider.Instance.InstanceId) == 1)
                    {
                        var checkedAt = DateTimeOffset.UtcNow;
                        if (_localProviderObservations.TryGetValue(provider, out var previous) && previous > checkedAt)
                            checkedAt = previous;
                        _localProviderObservations.Add(observed, checkedAt);
                    }
                    ReplaceProvider(observed, persist: false);
                }
            }));
    }

    [RelayCommand]
    private void OpenProviderGuide()
    {
        if (ProviderSetup.SetupUrl(Driver) is { } url)
            TryOpenProviderAction(() => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }));
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task SignInToProviderAsync(CancellationToken ct)
    {
        if (!CanSignInToProvider || SelectedProvider is not { } selected) return;
        var instance = ReadProviderDraft(selected.Instance);
        if (IsCursorSdk)
        {
            await SignInCursorSdkAsync(instance, ct);
            return;
        }
        if (IsManagedCodex)
        {
            await SignInManagedCodexAsync(instance, ct);
            return;
        }
        if (Driver == ProviderDriverKind.AcpRegistry && AcpAuth is { } method)
        {
            try
            {
                if (_providerSetup.CreateLaunch(instance, "", forTurn: false) is not { } launch) return;
                if (method.Type == "terminal")
                {
                    NativeProviderLogin.Open(ProviderSetup.WrapRemoteLogin(launch with
                    {
                        Arguments = [.. launch.Arguments, .. method.Arguments]
                    }) ?? throw new InvalidOperationException("Could not start provider login."));
                    ProviderFeedback = UiText.T("请在终端完成登录，再返回这里重新检测。");
                }
                else
                {
                    ProviderFeedback = UiText.T("请完成提供方的登录提示…");
                    if (await _providerSetup.AuthenticateAcpAsync(launch, method, ct) && IsProviderInstanceOpen)
                        await DetectProviderAsync();
                    else if (IsProviderInstanceOpen)
                        ProviderFeedback = UiText.T("无法完成此提供方的登录。");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or Win32Exception or InvalidOperationException or System.Text.Json.JsonException)
            {
                if (IsProviderInstanceOpen) ProviderFeedback = UiText.T("无法完成此提供方的登录。");
            }
            return;
        }
        TryOpenProviderAction(() =>
        {
            var login = _providerSetup.CreateLogin(instance, ProviderLoginOption?.Id == "device");
            if (login is null) return;
            NativeProviderLogin.Open(login);
            ProviderFeedback = UiText.T("请在终端完成登录，再返回这里重新检测。");
        });
    }

    private void TryOpenProviderAction(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            ProviderFeedback = UiText.T("无法打开安装指南或登录终端。");
        }
    }
}
