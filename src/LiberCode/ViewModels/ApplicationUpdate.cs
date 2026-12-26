using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Updates;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private enum UpdatePhase { Idle, Checking, Current, Available, Downloading, Ready, Installing, CheckFailed, DownloadFailed }
    private const string AutoDownloadAppUpdatesKey = "appUpdates.autoDownload";
    // The owner of this app process may turn off the entire built-in updater.
    // Keep the existing background-only switch independent of this opt-out.
    private readonly bool _appUpdatesDisabled = Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1";
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan UpdateRetryInterval = TimeSpan.FromMinutes(2);
    private bool _backgroundUpdateRetryPending;
    private readonly UpdateService _updateService;
    private Func<AvailableUpdate, string, IProgress<double>?, CancellationToken, Task<string>> _getOrDownloadUpdateAsset;
    private readonly string _updateCacheDirectory;
    private readonly bool? _updateMotionEnabled;
    private UpdatePhase _updatePhase;
    private AvailableUpdate? _pendingUpdate;
    private AvailableUpdate? _plainNotesOffer;
    private string? _plainNotesText;
    private int _rawNotesCount;
    private DispatcherTimer? _updateTimer;
    private CancellationTokenSource? _updateDownload;
    private string? _downloadedUpdatePath;
    private double _updateDownloadProgress;
    private int? _updateDownloadHttpStatus;
    private DateTimeOffset? _lastUpdateCheck;
    private bool _automaticUpdatePreferencesLoaded;
    private bool _automaticallyDownloadAppUpdates;
    private bool _showUpdateIndicator;
    private string? _dismissedUpdateTag;
    private string? _cancelledUpdateTag;
    private bool _updateOpenFailed;
    private bool _updateDownloadBusy;
    private bool _openingManualInstaller;
    private string? _updateInstallNotice;
    private bool _checkedUpdateCacheCleanup;

    public string CurrentUpdateVersion => AppVersionProvider.GetCurrentVersion(typeof(MainWindowViewModel).Assembly).ToString();
    public string AvailableUpdateVersion => _pendingUpdate?.TagName ?? "";
    public bool HasUpdateAvailable => _showUpdateIndicator && _pendingUpdate is not null;
    public bool UpdateHasVersion => _pendingUpdate is not null;
    public bool UpdateHasNotes => !string.IsNullOrWhiteSpace(_pendingUpdate?.ReleaseNotes);
    public string UpdateReleaseNotes => UpdateHasPlainNotes ? "" :
        ReleaseNotesPresentation.VisibleMarkdown(_pendingUpdate?.ReleaseNotes ?? "");
    public string UpdatePlainNotes
    {
        get
        {
            var offer = _pendingUpdate;
            if (!ReferenceEquals(_plainNotesOffer, offer))
            {
                _plainNotesText = ReleaseNotesPresentation.VisibleGitHubHtml(offer?.ReleaseNotes ?? "");
                _rawNotesCount = 0;
                // The normal updater has already selected a canonical stable
                // offer. Keep the additional raw projection bounded to that
                // exact version/tag even for a synthetic or stale offer.
                if (_plainNotesText is null && offer is not null &&
                    (string.Equals(offer.TagName, offer.Version.ToString(), StringComparison.Ordinal) ||
                     string.Equals(offer.TagName, $"v{offer.Version}", StringComparison.OrdinalIgnoreCase)) &&
                    ReleaseNotesPresentation.VisibleGitHubMarkdown(offer.ReleaseNotes) is { } raw)
                {
                    _plainNotesText = raw.Text;
                    _rawNotesCount = raw.TotalItems;
                }
                _plainNotesOffer = offer;
            }
            return _plainNotesText ?? "";
        }
    }
    public bool UpdateHasPlainNotes => UpdatePlainNotes.Length != 0;
    // Evaluate the same offer cache first, so changing offers cannot retain
    // a previous raw-list count. Text and count never alter the release.
    public string UpdateRawNotesCountLabel
    {
        get
        {
            _ = UpdatePlainNotes;
            return _rawNotesCount == 0 ? "" : string.Format(UiText.T("更改：{0}"), _rawNotesCount);
        }
    }
    public bool UpdateHasRawNotesCount => UpdateRawNotesCountLabel.Length != 0;
    public bool UpdateMotionEnabled => _updateMotionEnabled ?? (!OperatingSystem.IsMacOS() || !MacAppearance.PrefersReducedMotion());
    public bool IsDownloadingUpdate => _updatePhase == UpdatePhase.Downloading;
    private bool IsCancellingUpdateDownload => IsDownloadingUpdate && _updateDownload?.IsCancellationRequested == true;
    private bool CanCancelUpdateDownload => IsDownloadingUpdate && _updateDownload is { IsCancellationRequested: false };
    public bool IsPreparingUpdate => IsDownloadingUpdate && _updateDownloadProgress <= 0;
    public bool ShowUpdateProgress => IsDownloadingUpdate && (_updateDownloadProgress > 0 || UpdateMotionEnabled);
    public bool ShowUpdatePulse => _updatePhase == UpdatePhase.Checking && UpdateMotionEnabled;
    public bool IsInstallingAppUpdate => _updatePhase == UpdatePhase.Installing;
    public bool CanPostponeUpdate => HasUpdateAvailable && !IsDownloadingUpdate && !IsInstallingAppUpdate;
    public bool ShowUpdateRetryCheck => UpdateHasVersion && _updatePhase == UpdatePhase.CheckFailed;
    public bool UpdateCanDownload => !_appUpdatesDisabled && _pendingUpdate is { } found && IsNewerPackage(found) && UpdateService.AllowsOfficialAsset(found) &&
        PendingPackage?.MatchesCurrentPlatform() == true &&
        _updatePhase is not (UpdatePhase.Downloading or UpdatePhase.Checking or UpdatePhase.Ready or UpdatePhase.Installing);
    public bool UpdateCanOpenDownload => !_appUpdatesDisabled && _updatePhase == UpdatePhase.Ready && _downloadedUpdatePath is not null &&
        _pendingUpdate is { } found && IsNewerPackage(found) && PendingPackage?.MatchesCurrentPlatform() == true;
    public bool UpdateCanOpenInstallerManually => UpdateCanOpenDownload && InstalledMacTarget is not null;
    public bool UpdateCanOpenRelease => _pendingUpdate is { } available && UpdateService.AllowsOfficialReleasePage(available);
    public bool UpdateCanCheck => !_appUpdatesDisabled && _updatePhase is not (UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Installing);
    public double UpdateDownloadProgress => _updateDownloadProgress;
    public string UpdateProgressLabel => !IsDownloadingUpdate || IsPreparingUpdate ? "" : $"{(int)_updateDownloadProgress}%";
    public string UpdateDownloadLabel => UiText.T(_updatePhase == UpdatePhase.DownloadFailed || _updateOpenFailed ? "重新下载" : "下载更新");
    public string UpdateOpenLabel => InstalledMacTarget is not null ? UiText.T("安装并重启")
        : MayOpenMacDiskImage ? UiText.T("打开安装包") : UiText.T("显示下载文件");
    public string UpdatePillTooltip => UiText.T(_updatePhase == UpdatePhase.DownloadFailed && UpdateCanDownload
        ? "下载未完成，点击查看详情并重试"
        : "有可用更新，点击查看详情");
    public string UpdatePillText => _updatePhase switch
    {
        UpdatePhase.Downloading when IsCancellingUpdateDownload => UiText.T("正在取消下载…"),
        UpdatePhase.Downloading when !IsPreparingUpdate => $"↓ {UpdateProgressLabel}",
        UpdatePhase.Downloading => UiText.T("正在下载更新"),
        UpdatePhase.Ready => UiText.T("更新已就绪"),
        UpdatePhase.Installing => UiText.T("正在准备安装…"),
        _ => UiText.T("发现新版本") + " · " + AvailableUpdateVersion
    };

    public string UpdateStatusText => _appUpdatesDisabled ? UiText.T("当前已禁用应用更新。")
        : UiText.T(_updateInstallNotice ?? (_updateOpenFailed ? "暂时无法打开下载文件，可重试或前往发布页。"
        : _updatePhase switch
        {
            UpdatePhase.Idle => "尚未检查软件更新。",
            UpdatePhase.Checking => "正在检查软件更新…",
            UpdatePhase.Current => "你正在使用最新稳定版本。",
            UpdatePhase.Available when !UpdateCanDownload && _pendingUpdate?.MatchedAsset is { } candidate &&
                !UpdateService.TryReadSha256(candidate.Digest, out _) => "这个安装包没有可验证的摘要。请前往官方发布页手动下载。",
            UpdatePhase.Available when !UpdateCanDownload => "发现新版，但未找到可直接下载的匹配安装包。可前往发布页查看。",
            UpdatePhase.Available => "有稳定版可用，下载不会中断当前工作。",
            UpdatePhase.Downloading when IsCancellingUpdateDownload => "正在取消下载…",
            UpdatePhase.Downloading => _updateDownloadProgress >= 99 ? "正在验证下载…" : "正在下载更新，你可以继续使用 LiberCode。",
            UpdatePhase.Ready when InstalledMacTarget is not null => "下载已验证。安装时会退出并重新打开 LiberCode。",
            UpdatePhase.Ready when MayOpenMacDiskImage => "下载已验证。请打开安装包，按 macOS 提示完成安装。",
            UpdatePhase.Ready => ManualPackageDescription,
            UpdatePhase.Installing => "正在准备安装。验证完成后将正常退出并重新打开 LiberCode。",
            UpdatePhase.CheckFailed => "暂时无法检查更新，请稍后重试。",
            UpdatePhase.DownloadFailed when _updateDownloadBusy => "另一个更新正在下载。下载结束后可以重试。",
            UpdatePhase.DownloadFailed when _updateDownloadHttpStatus is { } status => string.Format(
                UiText.T("下载未完成（HTTP {0}）。可重试，现有安装未更改。"), status),
            UpdatePhase.DownloadFailed => "下载未完成。可重试，现有安装未更改。",
            _ => "尚未检查软件更新。"
        }));

    private static bool IsNewerPackage(AvailableUpdate update) =>
        update.Version > AppVersionProvider.GetCurrentVersion(typeof(MainWindowViewModel).Assembly);

    private UpdatePackage? PendingPackage => _pendingUpdate is { MatchedAsset: { } asset } release
        ? UpdatePackage.ForRelease(release.Version, asset.Name) : null;

    private string ManualPackageDescription => PendingPackage?.Kind switch
    {
        UpdatePackageKind.WindowsPortable => "便携 ZIP 已验证。关闭 LiberCode 后手动解压替换；应用不会运行安装程序。",
        UpdatePackageKind.LinuxAppImage => "AppImage 已验证。可显示文件，退出后手动替换；应用不会运行它或修改权限。",
        UpdatePackageKind.LinuxDebian or UpdatePackageKind.LinuxRpm => "软件包已验证。可显示文件，使用系统软件包管理器手动更新。",
        _ => "下载完成。可显示文件，并按系统提示安装。"
    };

    private bool MayOpenMacDiskImage => OperatingSystem.IsMacOS() &&
        PendingPackage is { Kind: UpdatePackageKind.MacDiskImage } package && package.MatchesCurrentPlatform() &&
        _downloadedUpdatePath?.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase) == true &&
        UpdateService.TryReadSha256(_pendingUpdate?.MatchedAsset?.Digest, out _);

    private string? InstalledMacTarget => MayOpenMacDiskImage
        ? MacAppUpdateInstaller.FindInstalledTarget(Environment.ProcessPath,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) : null;

    private bool HasWorkBlockingUpdate => _liveRuns.Count != 0 || _simulatedRuns.Count != 0 ||
        _creatingThread || _composerDraftOperations.HasOutstandingExclusive || NeedsInspectorCloseFlush;

    public bool CanChangeAutomaticUpdatePreference => !_appUpdatesDisabled;

    public bool AutomaticallyDownloadAppUpdates
    {
        get => _automaticallyDownloadAppUpdates;
        set
        {
            if (!CanChangeAutomaticUpdatePreference || _automaticallyDownloadAppUpdates == value) return;
            if (PersistentEngine is { } store)
            {
                try { store.WriteSetting(AutoDownloadAppUpdatesKey, value ? "true" : "false"); }
                catch (System.Data.Common.DbException) { return; }
            }
            _automaticallyDownloadAppUpdates = value;
            OnPropertyChanged(nameof(AutomaticallyDownloadAppUpdates));
        }
    }

    internal void StartBackgroundUpdater()
    {
        if (_updateTimer is not null || PersistentEngine is null || IsImportedPreview || _hostLifetime.IsCancellationRequested)
            return;
        // The saved preference remains visible even while policy forbids scheduling.
        LoadUpdatePreferences();
        if (_appUpdatesDisabled || Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1")
            return;
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _updateTimer.Tick += OnBackgroundUpdateTick;
        _updateTimer.Start();
    }

    private async void OnBackgroundUpdateTick(object? sender, EventArgs args)
    {
        if (_updateTimer is not { } timer) return;
        var retry = _backgroundUpdateRetryPending;
        _backgroundUpdateRetryPending = false;
        SetUpdateTimerInterval(timer, UpdateCheckInterval);
        if (retry || _lastUpdateCheck is null || DateTimeOffset.UtcNow - _lastUpdateCheck >= UpdateCheckInterval)
            await RunUpdateCheckAsync(automatic: true, mayRetry: !retry);
    }

    private static void SetUpdateTimerInterval(DispatcherTimer timer, TimeSpan interval)
    {
        if (timer.Interval == interval) return;
        timer.Stop();
        timer.Interval = interval;
        timer.Start();
    }

    internal void DisposeUpdater()
    {
        if (_updateTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnBackgroundUpdateTick;
            _updateTimer = null;
        }
        _updateDownload?.Cancel();
        _updateService.Dispose();
    }

    internal void CheckUpdatesOnOpen()
    {
        if (_updatePhase == UpdatePhase.Idle && !IsStaticPreview)
            CheckForUpdateCommand.Execute(null);
    }

    private void LoadUpdatePreferences()
    {
        if (_automaticUpdatePreferencesLoaded) return;
        _automaticUpdatePreferencesLoaded = true;
        try { _automaticallyDownloadAppUpdates = PersistentEngine?.ReadSetting(AutoDownloadAppUpdatesKey) == "true"; }
        catch (System.Data.Common.DbException) { }
        OnPropertyChanged(nameof(AutomaticallyDownloadAppUpdates));
    }

    [RelayCommand(CanExecute = nameof(UpdateCanCheck))]
    private Task CheckForUpdateAsync() => RunUpdateCheckAsync(automatic: false);

    private async Task RunUpdateCheckAsync(bool automatic, bool mayRetry = false)
    {
        if (!UpdateCanCheck || IsStaticPreview || IsImportedPreview || _hostLifetime.IsCancellationRequested) return;
        if (automatic && _updatePhase == UpdatePhase.Ready) return;
        if (!automatic && _backgroundUpdateRetryPending && _updateTimer is { } timer)
        {
            _backgroundUpdateRetryPending = false;
            SetUpdateTimerInterval(timer, UpdateCheckInterval);
        }
        LoadUpdatePreferences();
        _lastUpdateCheck = DateTimeOffset.UtcNow;
        var previousDownload = _downloadedUpdatePath;
        var previousUpdate = _pendingUpdate;
        var previousInstallNotice = _updateInstallNotice;
        SetUpdatePhase(UpdatePhase.Checking);
        try
        {
            var current = AppVersionProvider.GetCurrentVersion(typeof(MainWindowViewModel).Assembly);
            if (!_checkedUpdateCacheCleanup)
            {
                _checkedUpdateCacheCleanup = true;
                await Task.Run(() =>
                {
                    try { UpdateService.PruneOwnedUpdateCache(_updateCacheDirectory, current, DateTimeOffset.UtcNow); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        AppDiagnostics.Event("update.cache_cleanup_failed", error);
                    }
                });
            }
            var update = await _updateService.CheckForUpdateAsync(current, _hostLifetime.Token);
            if (_hostLifetime.IsCancellationRequested) return;
            string? retainedPath = null;
            if (previousDownload is not null && previousUpdate is { } cached && cached.Version > current &&
                (update is null || update.Version < cached.Version) &&
                await FindVerifiedCachedUpdateAsync(cached, _hostLifetime.Token) is { } verified &&
                string.Equals(previousDownload, verified, StringComparison.Ordinal))
            {
                // Release feeds can momentarily omit an offered release. Only an
                // intact previously verified local package may remain available;
                // nothing here installs the package or starts another download.
                update = cached;
                retainedPath = verified;
            }
            if (_hostLifetime.IsCancellationRequested) return;
            _pendingUpdate = update;
            if (update is null)
            {
                _downloadedUpdatePath = null;
                _showUpdateIndicator = false;
                SetUpdatePhase(UpdatePhase.Current);
                return;
            }
            _showUpdateIndicator = update.TagName != _dismissedUpdateTag;
            _downloadedUpdatePath = retainedPath ?? await FindVerifiedCachedUpdateAsync(update, _hostLifetime.Token);
            if (_hostLifetime.IsCancellationRequested) return;
            if (_downloadedUpdatePath is not null)
            {
                AppDiagnostics.Event("update.cache_verified");
                _updateDownloadProgress = 100;
                // The verifier already accepts SHA-256's case-insensitive
                // spelling; that alone does not identify a different package.
                var notice = previousUpdate is { MatchedAsset: { } previousAsset } &&
                    update.MatchedAsset is { } currentAsset && previousUpdate.TagName == update.TagName &&
                    previousAsset.Name == currentAsset.Name && previousAsset.DownloadUrl == currentAsset.DownloadUrl &&
                    previousAsset.Size == currentAsset.Size &&
                    string.Equals(previousAsset.Digest, currentAsset.Digest, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(previousDownload, _downloadedUpdatePath, StringComparison.Ordinal)
                    ? previousInstallNotice : null;
                if (HasRecentInstallAttempt(_downloadedUpdatePath, update))
                    notice = PreviousInstallAttemptNotice;
                else if (notice == PreviousInstallAttemptNotice)
                    notice = null;
                SetUpdatePresentation(UpdatePhase.Ready, notice);
                return;
            }
            SetUpdatePhase(UpdatePhase.Available);
            if (automatic && AutomaticallyDownloadAppUpdates && UpdateCanDownload &&
                update.TagName != _dismissedUpdateTag && update.TagName != _cancelledUpdateTag)
                await DownloadUpdateAsync();
        }
        catch (Exception) when (_hostLifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            AppDiagnostics.Event("update.check_failed", exception);
            // Keep a previously offered candidate, but a failed feed must
            // not bypass the same local package verification as a good feed.
            string? verifiedDownload = null;
            if (previousDownload is not null && previousUpdate is not null)
            {
                try
                {
                    var verified = await FindVerifiedCachedUpdateAsync(previousUpdate, _hostLifetime.Token);
                    if (string.Equals(verified, previousDownload, StringComparison.Ordinal))
                        verifiedDownload = previousDownload;
                }
                catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { return; }
            }
            if (_hostLifetime.IsCancellationRequested) return;
            _pendingUpdate = previousUpdate;
            _downloadedUpdatePath = verifiedDownload;
            _updateDownloadProgress = verifiedDownload is not null ? 100 : 0;
            var notice = verifiedDownload is null ? null : previousInstallNotice;
            if (notice == PreviousInstallAttemptNotice && verifiedDownload is not null &&
                !HasRecentInstallAttempt(verifiedDownload, previousUpdate))
                notice = null;
            var failurePhase = verifiedDownload is not null ? UpdatePhase.Ready
                : automatic && previousUpdate is not null ? UpdatePhase.Available : UpdatePhase.CheckFailed;
            SetUpdatePresentation(failurePhase, notice);
            if (automatic && mayRetry && _updateTimer is { } backgroundTimer && IsTransientUpdateCheckFailure(exception))
            {
                _backgroundUpdateRetryPending = true;
                SetUpdateTimerInterval(backgroundTimer, UpdateRetryInterval);
            }
        }
    }

    private static bool IsTransientUpdateCheckFailure(Exception error) =>
        error is IOException or OperationCanceledException ||
        error is HttpRequestException http && (http.StatusCode is not { } status ||
            (int)status is 408 or >= 500 and <= 599);

    private Task<string?> FindVerifiedCachedUpdateAsync(AvailableUpdate update, CancellationToken cancellationToken) =>
        UpdateService.FindVerifiedCachedAssetAsync(update, Path.Combine(_updateCacheDirectory, update.Version.ToString()), cancellationToken);

    [RelayCommand(CanExecute = nameof(UpdateCanDownload))]
    private async Task DownloadUpdateAsync()
    {
        if (!UpdateCanDownload || _pendingUpdate is not { } update || _hostLifetime.IsCancellationRequested) return;
        using var download = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _updateDownload = download;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(download.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        _showUpdateIndicator = true;
        _dismissedUpdateTag = null;
        _cancelledUpdateTag = null;
        _updateDownloadProgress = 0;
        SetUpdatePhase(UpdatePhase.Downloading);
        try
        {
            var directory = Path.Combine(_updateCacheDirectory, update.Version.ToString());
            var progress = new Progress<double>(value =>
            {
                if (_updateDownload != download || _updatePhase != UpdatePhase.Downloading || timeout.IsCancellationRequested ||
                    !double.IsFinite(value) || value <= _updateDownloadProgress) return;
                var percent = Math.Clamp(Math.Floor(value), 0, 99);
                if (percent <= _updateDownloadProgress) return;
                _updateDownloadProgress = percent;
                OnPropertyChanged(nameof(UpdateDownloadProgress));
                OnPropertyChanged(nameof(IsPreparingUpdate));
                OnPropertyChanged(nameof(ShowUpdateProgress));
                OnPropertyChanged(nameof(UpdateProgressLabel));
                OnPropertyChanged(nameof(UpdatePillText));
                if (percent == 99) OnPropertyChanged(nameof(UpdateStatusText));
            });
            // A retry, or an older copy of the app reopened after updating, may
            // already have the complete official payload. Never GET it again.
            var path = await _getOrDownloadUpdateAsset(update, directory, progress, timeout.Token);
            if (_hostLifetime.IsCancellationRequested) return;
            // Cancellation can win after the transfer verifies the cache but before the UI resumes.
            timeout.Token.ThrowIfCancellationRequested();
            _downloadedUpdatePath = path;
            AppDiagnostics.Event("update.package_verified");
            _updateDownloadProgress = 100;
            SetUpdatePhase(UpdatePhase.Ready);
        }
        catch (Exception) when (_hostLifetime.IsCancellationRequested) { }
        // A cancelled transfer can report a transport error rather than cancellation.
        catch (Exception) when (download.IsCancellationRequested) { SetUpdatePhase(UpdatePhase.Available); }
        catch (Exception exception)
        {
            _updateDownloadBusy = exception is UpdateDownloadAlreadyInProgressException;
            _updateDownloadHttpStatus = exception is HttpRequestException { StatusCode: { } status } &&
                (int)status is >= 400 and <= 599 ? (int)status : null;
            AppDiagnostics.Event("update.download_failed", exception);
            SetUpdatePhase(UpdatePhase.DownloadFailed);
        }
        finally
        {
            if (_updateDownload == download)
                _updateDownload = null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelUpdateDownload))]
    private void CancelUpdateDownload()
    {
        if (!CanCancelUpdateDownload || _updateDownload is not { } download) return;
        _cancelledUpdateTag = _pendingUpdate?.TagName;
        download.Cancel();
        // Keep the transfer busy until it actually finishes, but acknowledge
        // cancellation immediately and prevent another cancel or download.
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(UpdatePillText));
        CancelUpdateDownloadCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void DismissUpdateIndicator()
    {
        if (IsDownloadingUpdate || IsInstallingAppUpdate) return;
        _dismissedUpdateTag = _pendingUpdate?.TagName;
        _showUpdateIndicator = false;
        NotifyUpdate();
    }

    [RelayCommand(CanExecute = nameof(UpdateCanOpenRelease))]
    private void OpenUpdateRelease()
    {
        if (!UpdateCanOpenRelease || _pendingUpdate is not { } found) return;
        try { Process.Start(new ProcessStartInfo(found.ReleasePageUrl) { UseShellExecute = true })?.Dispose(); }
        catch (Exception) { /* Leave the download state intact if there is no system browser. */ }
    }

    [RelayCommand(CanExecute = nameof(UpdateCanOpenDownload))]
    private async Task OpenDownloadedUpdateAsync()
    {
        if (!UpdateCanOpenDownload || _openingManualInstaller || _downloadedUpdatePath is not { } path || _hostLifetime.IsCancellationRequested) return;
        if (InstalledMacTarget is { } target && _pendingUpdate is { } update)
        {
            await InstallAndRestartAsync(target, path, update);
            return;
        }
        await OpenInstallerManuallyAsync();
    }

    private const string PreviousInstallAttemptNotice = "当前仍在运行旧版本。更新包已保留，可以重试安装或手动安装。";

    private static bool HasRecentInstallAttempt(string path, AvailableUpdate? update) =>
        OperatingSystem.IsMacOS() && InstallAttemptNotice.Remaining(path, update?.MatchedAsset?.Digest, DateTimeOffset.UtcNow) is not null;

    private async Task InstallAndRestartAsync(string target, string path, AvailableUpdate update)
    {
        if (HasWorkBlockingUpdate)
        {
            _updateInstallNotice = "有工作正在进行，请结束后再安装。已下载的更新会保留。";
            NotifyUpdate();
            return;
        }
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        SetUpdatePhase(UpdatePhase.Installing);
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        preparation.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            var verified = await FindVerifiedCachedUpdateAsync(update, preparation.Token);
            if (verified != path)
            {
                _downloadedUpdatePath = null;
                SetUpdatePhase(UpdatePhase.DownloadFailed);
                return;
            }
            var installed = AppVersionProvider.GetCurrentVersion(typeof(MainWindowViewModel).Assembly);
            using var handoff = await MacAppUpdateInstaller.PrepareAsync(target, path, installed, update, preparation.Token);
            if (_hostLifetime.IsCancellationRequested) return;
            if (HasWorkBlockingUpdate)
            {
                SetUpdatePhase(UpdatePhase.Ready);
                _updateInstallNotice = "有工作正在进行，请结束后再安装。已下载的更新会保留。";
                NotifyUpdate();
                return;
            }
            handoff.Start();
            void Approve(object? _, ControlledApplicationLifetimeExitEventArgs __)
            {
                handoff.ApproveOnExit();
                // This is only a UX hint, not authorization or proof of a successful
                // install. It lets an older process explain why it offers this release.
                InstallAttemptNotice.Remember(path, update.MatchedAsset?.Digest, DateTimeOffset.UtcNow);
            }
            desktop.Exit += Approve;
            try
            {
                if (!desktop.TryShutdown())
                {
                    SetUpdatePhase(UpdatePhase.Ready);
                    _updateInstallNotice = "已取消退出。更新包已保留，可以稍后安装。";
                    NotifyUpdate();
                }
            }
            finally { desktop.Exit -= Approve; }
        }
        catch (Exception) when (_hostLifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (exception is MacAppUpdateToolException tool)
                AppDiagnostics.Event("update.install_tool_failed." + tool.Stage, value: tool.ExitCode);
            AppDiagnostics.Event("update.install_prepare_failed", exception);
            SetUpdatePhase(UpdatePhase.Ready);
            _updateInstallNotice = "无法原位安装。更新包已保留，可以重试或手动安装。";
            NotifyUpdate();
        }
    }

    [RelayCommand]
    private async Task OpenInstallerManuallyAsync()
    {
        if (!UpdateCanOpenDownload || _openingManualInstaller || _downloadedUpdatePath is not { } path ||
            _pendingUpdate is not { } release || _hostLifetime.IsCancellationRequested) return;
        _openingManualInstaller = true;
        _updateInstallNotice = null;
        try
        {
            // Every click uses the exact candidate's official cache root, size,
            // digest and format again. Do not open a changed/symlinked cache path.
            var verified = await FindVerifiedCachedUpdateAsync(release, _hostLifetime.Token);
            if (_hostLifetime.IsCancellationRequested || _downloadedUpdatePath != path || _pendingUpdate != release) return;
            if (verified != path)
            {
                AppDiagnostics.Event("update.cached_package_rejected");
                _downloadedUpdatePath = null;
                SetUpdatePhase(UpdatePhase.DownloadFailed);
                return;
            }
            _updateOpenFailed = false;
            if (MayOpenMacDiskImage)
            {
                await MarkMacDownloadAsQuarantinedAsync(path, _hostLifetime.Token);
                if (_hostLifetime.IsCancellationRequested || _downloadedUpdatePath != path) return;
                // Present the package with the OS; no replacement, sudo, or forced quit.
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            }
            else
            {
                var directory = Path.GetDirectoryName(path);
                if (directory is not null)
                    Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })?.Dispose();
            }
        }
        catch (Exception) when (_hostLifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            AppDiagnostics.Event("update.open_failed", exception);
            _updateOpenFailed = true;
            NotifyUpdate();
        }
        finally { _openingManualInstaller = false; }
    }

    private static async Task MarkMacDownloadAsQuarantinedAsync(string path, CancellationToken cancellationToken)
    {
        // Direct HTTP downloads do not inherit the browser quarantine metadata.
        // Restore it before opening a disk image so macOS handles it as downloaded software.
        var command = new ProcessStartInfo("/usr/bin/xattr") { UseShellExecute = false };
        command.ArgumentList.Add("-w");
        command.ArgumentList.Add("com.apple.quarantine");
        command.ArgumentList.Add($"0081;{DateTimeOffset.UtcNow.ToUnixTimeSeconds():x};LiberCode;");
        command.ArgumentList.Add(path);
        using var process = Process.Start(command) ?? throw new IOException("Unable to mark the downloaded installer.");
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0) throw new IOException("Unable to mark the downloaded installer.");
    }

    private void SetUpdatePhase(UpdatePhase phase) => SetUpdatePresentation(phase, null);

    private void SetUpdatePresentation(UpdatePhase phase, string? installNotice)
    {
        _updatePhase = phase;
        if (phase != UpdatePhase.DownloadFailed)
        {
            _updateDownloadHttpStatus = null;
            _updateDownloadBusy = false;
        }
        _updateOpenFailed = false;
        _updateInstallNotice = installNotice;
        NotifyUpdate();
    }

    private void NotifyUpdate()
    {
        foreach (var name in new[] { nameof(HasUpdateAvailable), nameof(CanPostponeUpdate), nameof(ShowUpdateRetryCheck),
                     nameof(UpdateHasVersion), nameof(AvailableUpdateVersion),
                     nameof(UpdateHasNotes), nameof(UpdateReleaseNotes), nameof(UpdatePlainNotes), nameof(UpdateHasPlainNotes), nameof(UpdateRawNotesCountLabel), nameof(UpdateHasRawNotesCount),
                     nameof(UpdateStatusText), nameof(IsDownloadingUpdate),
                     nameof(IsPreparingUpdate), nameof(ShowUpdateProgress), nameof(ShowUpdatePulse), nameof(UpdateCanDownload),
                     nameof(UpdateCanOpenDownload), nameof(UpdateCanOpenRelease), nameof(UpdateCanCheck),
                     nameof(IsInstallingAppUpdate), nameof(UpdateCanOpenInstallerManually), nameof(UpdateDownloadProgress), nameof(UpdateProgressLabel), nameof(UpdatePillText), nameof(UpdatePillTooltip), nameof(UpdateOpenLabel), nameof(UpdateDownloadLabel) })
            OnPropertyChanged(name);
        CheckForUpdateCommand.NotifyCanExecuteChanged();
        DownloadUpdateCommand.NotifyCanExecuteChanged();
        CancelUpdateDownloadCommand.NotifyCanExecuteChanged();
        OpenDownloadedUpdateCommand.NotifyCanExecuteChanged();
        OpenUpdateReleaseCommand.NotifyCanExecuteChanged();
    }
}
