using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Updates;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private enum UpdatePhase { Idle, Checking, Current, Available, Downloading, Ready, CheckFailed, DownloadFailed }
    private const string AutoDownloadAppUpdatesKey = "appUpdates.autoDownload";
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);
    private readonly UpdateService _updateService;
    private readonly string _updateCacheDirectory;
    private readonly bool? _updateMotionEnabled;
    private UpdatePhase _updatePhase;
    private AvailableUpdate? _pendingUpdate;
    private DispatcherTimer? _updateTimer;
    private CancellationTokenSource? _updateDownload;
    private string? _downloadedUpdatePath;
    private double _updateDownloadProgress;
    private DateTimeOffset? _lastUpdateCheck;
    private bool _automaticUpdatePreferencesLoaded;
    private bool _automaticallyDownloadAppUpdates;
    private bool _showUpdateIndicator;
    private string? _dismissedUpdateTag;
    private string? _cancelledUpdateTag;
    private bool _updateOpenFailed;

    public string CurrentUpdateVersion => AppVersionProvider.GetCurrentVersion(typeof(MainWindowViewModel).Assembly).ToString();
    public string AvailableUpdateVersion => _pendingUpdate?.TagName ?? "";
    public bool HasUpdateAvailable => _showUpdateIndicator && _pendingUpdate is not null;
    public bool UpdateHasVersion => _pendingUpdate is not null;
    public bool UpdateHasNotes => !string.IsNullOrWhiteSpace(_pendingUpdate?.ReleaseNotes);
    public string UpdateReleaseNotes => _pendingUpdate?.ReleaseNotes ?? "";
    public bool UpdateMotionEnabled => _updateMotionEnabled ?? (!OperatingSystem.IsMacOS() || !MacAppearance.PrefersReducedMotion());
    public bool IsDownloadingUpdate => _updatePhase == UpdatePhase.Downloading;
    public bool IsPreparingUpdate => IsDownloadingUpdate && _updateDownloadProgress <= 0;
    public bool ShowUpdateProgress => IsDownloadingUpdate && (_updateDownloadProgress > 0 || UpdateMotionEnabled);
    public bool ShowUpdatePulse => _updatePhase == UpdatePhase.Checking && UpdateMotionEnabled;
    public bool CanPostponeUpdate => HasUpdateAvailable && !IsDownloadingUpdate;
    public bool ShowUpdateRetryCheck => UpdateHasVersion && _updatePhase == UpdatePhase.CheckFailed;
    public bool UpdateCanDownload => _pendingUpdate is { } found && UpdateService.AllowsOfficialAsset(found) &&
        (_updatePhase is not (UpdatePhase.Downloading or UpdatePhase.Checking or UpdatePhase.Ready) || _updateOpenFailed && _updatePhase == UpdatePhase.Ready);
    public bool UpdateCanOpenDownload => _updatePhase == UpdatePhase.Ready && _downloadedUpdatePath is not null && !_updateOpenFailed;
    public bool UpdateCanOpenRelease => _pendingUpdate is { } available && UpdateService.AllowsOfficialReleasePage(available);
    public bool UpdateCanCheck => _updatePhase is not (UpdatePhase.Checking or UpdatePhase.Downloading);
    public double UpdateDownloadProgress => _updateDownloadProgress;
    public string UpdateProgressLabel => !IsDownloadingUpdate || IsPreparingUpdate ? "" : $"{(int)_updateDownloadProgress}%";
    public string UpdateDownloadLabel => UiText.T(_updatePhase == UpdatePhase.DownloadFailed || _updateOpenFailed ? "重新下载" : "下载更新");
    public string UpdateOpenLabel => MayOpenMacDiskImage ? UiText.T("打开安装包") : UiText.T("显示下载文件");
    public string UpdatePillText => _updatePhase switch
    {
        UpdatePhase.Downloading when !IsPreparingUpdate => $"↓ {UpdateProgressLabel}",
        UpdatePhase.Downloading => UiText.T("正在下载更新"),
        UpdatePhase.Ready => UiText.T("更新已就绪"),
        _ => UiText.T("发现新版本") + " · " + AvailableUpdateVersion
    };

    public string UpdateStatusText => UiText.T(_updateOpenFailed ? "暂时无法打开下载文件，可重新下载或前往发布页。"
        : _updatePhase switch
        {
            UpdatePhase.Idle => "尚未检查软件更新。",
            UpdatePhase.Checking => "正在检查软件更新…",
            UpdatePhase.Current => "你正在使用最新稳定版本。",
            UpdatePhase.Available when !UpdateCanDownload => "发现新版，但未找到可直接下载的匹配安装包。可前往发布页查看。",
            UpdatePhase.Available => "有稳定版可用，下载不会中断当前工作。",
            UpdatePhase.Downloading => _updateDownloadProgress >= 99 ? "正在验证下载…" : "正在下载更新，你可以继续使用 LiberCode。",
            UpdatePhase.Ready => MayOpenMacDiskImage
                ? "下载已验证。请在方便时打开安装包，按 macOS 提示完成安装。"
                : "下载完成。可显示文件，并按系统提示安装。",
            UpdatePhase.CheckFailed => "暂时无法检查更新，请稍后重试。",
            UpdatePhase.DownloadFailed => "下载未完成。可重试，现有安装未更改。",
            _ => "尚未检查软件更新。"
        });

    private bool MayOpenMacDiskImage => OperatingSystem.IsMacOS() &&
        _downloadedUpdatePath?.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase) == true &&
        UpdateService.TryReadSha256(_pendingUpdate?.MatchedAsset?.Digest, out _);

    public bool AutomaticallyDownloadAppUpdates
    {
        get => _automaticallyDownloadAppUpdates;
        set
        {
            if (_automaticallyDownloadAppUpdates == value) return;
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
        if (_updateTimer is not null || PersistentEngine is null || IsImportedPreview || _hostLifetime.IsCancellationRequested ||
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1") return;
        LoadUpdatePreferences();
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _updateTimer.Tick += OnBackgroundUpdateTick;
        _updateTimer.Start();
    }

    private async void OnBackgroundUpdateTick(object? sender, EventArgs args)
    {
        if (_updateTimer is not { } timer) return;
        if (timer.Interval != UpdateCheckInterval)
        {
            timer.Stop();
            timer.Interval = UpdateCheckInterval;
            timer.Start();
        }
        if (_lastUpdateCheck is null || DateTimeOffset.UtcNow - _lastUpdateCheck >= UpdateCheckInterval)
            await RunUpdateCheckAsync(automatic: true);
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

    private async Task RunUpdateCheckAsync(bool automatic)
    {
        if (!UpdateCanCheck || IsStaticPreview || IsImportedPreview || _hostLifetime.IsCancellationRequested) return;
        if (automatic && _updatePhase == UpdatePhase.Ready) return;
        LoadUpdatePreferences();
        _lastUpdateCheck = DateTimeOffset.UtcNow;
        var previousDownload = _downloadedUpdatePath;
        var previousUpdate = _pendingUpdate;
        SetUpdatePhase(UpdatePhase.Checking);
        try
        {
            var current = AppVersionProvider.GetCurrentVersion(typeof(MainWindowViewModel).Assembly);
            var update = await _updateService.CheckForUpdateAsync(current, _hostLifetime.Token);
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
            // Only an unsigned asset already downloaded in this session has no
            // digest to recheck. A signed cache can change even when release
            // metadata and the file path are unchanged.
            if (update.MatchedAsset is { Digest: null } && previousDownload is not null &&
                previousUpdate?.MatchedAsset == update.MatchedAsset && previousUpdate?.TagName == update.TagName &&
                File.Exists(previousDownload))
                SetUpdatePhase(UpdatePhase.Ready);
            else
            {
                _downloadedUpdatePath = await FindVerifiedCachedUpdateAsync(update, _hostLifetime.Token);
                if (_hostLifetime.IsCancellationRequested) return;
                if (_downloadedUpdatePath is not null)
                {
                    _updateDownloadProgress = 100;
                    SetUpdatePhase(UpdatePhase.Ready);
                    return;
                }
                SetUpdatePhase(UpdatePhase.Available);
                if (automatic && AutomaticallyDownloadAppUpdates && UpdateCanDownload &&
                    update.TagName != _dismissedUpdateTag && update.TagName != _cancelledUpdateTag)
                    await DownloadUpdateAsync();
            }
        }
        catch (Exception) when (_hostLifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            AppDiagnostics.Event("update.check_failed", exception);
            // Keep the previously offered candidate, and don't surface URL,
            // exception text or a modal when a background refresh fails.
            SetUpdatePhase(previousDownload is null ? UpdatePhase.CheckFailed : UpdatePhase.Ready);
        }
    }

    private async Task<string?> FindVerifiedCachedUpdateAsync(AvailableUpdate update, CancellationToken cancellationToken)
    {
        if (!UpdateService.AllowsOfficialAsset(update) || update.MatchedAsset is not { } asset ||
            !UpdateService.TryReadSha256(asset.Digest, out var expected)) return null;
        var path = Path.Combine(_updateCacheDirectory, update.Version.ToString(), asset.Name);
        try
        {
            if (!File.Exists(path)) return null;
            await using var file = File.OpenRead(path);
            if (file.Length != asset.Size) return null;
            var actual = await System.Security.Cryptography.SHA256.HashDataAsync(file, cancellationToken);
            return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expected, actual) ? path : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    [RelayCommand(CanExecute = nameof(UpdateCanDownload))]
    private async Task DownloadUpdateAsync()
    {
        if (!UpdateCanDownload || _pendingUpdate?.MatchedAsset is not { } asset ||
            _hostLifetime.IsCancellationRequested) return;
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
            var directory = Path.Combine(_updateCacheDirectory, _pendingUpdate.Version.ToString());
            if (!OperatingSystem.IsWindows())
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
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
            var path = await _updateService.DownloadAssetAsync(asset, directory, progress, timeout.Token);
            if (_hostLifetime.IsCancellationRequested) return;
            _downloadedUpdatePath = path;
            _updateDownloadProgress = 100;
            SetUpdatePhase(UpdatePhase.Ready);
        }
        catch (Exception) when (_hostLifetime.IsCancellationRequested) { }
        catch (OperationCanceledException) when (download.IsCancellationRequested) { SetUpdatePhase(UpdatePhase.Available); }
        catch (Exception exception)
        {
            AppDiagnostics.Event("update.download_failed", exception);
            SetUpdatePhase(UpdatePhase.DownloadFailed);
        }
        finally
        {
            if (_updateDownload == download)
                _updateDownload = null;
        }
    }

    [RelayCommand(CanExecute = nameof(IsDownloadingUpdate))]
    private void CancelUpdateDownload()
    {
        _cancelledUpdateTag = _pendingUpdate?.TagName;
        _updateDownload?.Cancel();
    }

    [RelayCommand]
    private void DismissUpdateIndicator()
    {
        if (IsDownloadingUpdate) return;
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
        if (!UpdateCanOpenDownload || _downloadedUpdatePath is not { } path || _hostLifetime.IsCancellationRequested) return;
        try
        {
            if (!File.Exists(path))
            {
                _downloadedUpdatePath = null;
                SetUpdatePhase(UpdatePhase.Available);
                _updateOpenFailed = true;
                NotifyUpdate();
                return;
            }
            _updateOpenFailed = false;
            if (MayOpenMacDiskImage && UpdateService.TryReadSha256(_pendingUpdate?.MatchedAsset?.Digest, out var digest))
            {
                // Re-check on the explicit click, since a cached file might
                // have been edited after the initial download.
                await using (var file = File.OpenRead(path))
                {
                    var actual = await System.Security.Cryptography.SHA256.HashDataAsync(file, _hostLifetime.Token);
                    if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(actual, digest))
                    {
                        _downloadedUpdatePath = null;
                        SetUpdatePhase(UpdatePhase.DownloadFailed);
                        return;
                    }
                }
                if (_hostLifetime.IsCancellationRequested || _downloadedUpdatePath != path) return;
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

    private void SetUpdatePhase(UpdatePhase phase)
    {
        _updatePhase = phase;
        _updateOpenFailed = false;
        NotifyUpdate();
    }

    private void NotifyUpdate()
    {
        foreach (var name in new[] { nameof(HasUpdateAvailable), nameof(CanPostponeUpdate), nameof(ShowUpdateRetryCheck),
                     nameof(UpdateHasVersion), nameof(AvailableUpdateVersion),
                     nameof(UpdateHasNotes), nameof(UpdateReleaseNotes), nameof(UpdateStatusText), nameof(IsDownloadingUpdate),
                     nameof(IsPreparingUpdate), nameof(ShowUpdateProgress), nameof(ShowUpdatePulse), nameof(UpdateCanDownload),
                     nameof(UpdateCanOpenDownload), nameof(UpdateCanOpenRelease), nameof(UpdateCanCheck),
                     nameof(UpdateDownloadProgress), nameof(UpdateProgressLabel), nameof(UpdatePillText), nameof(UpdateOpenLabel), nameof(UpdateDownloadLabel) })
            OnPropertyChanged(name);
        CheckForUpdateCommand.NotifyCanExecuteChanged();
        DownloadUpdateCommand.NotifyCanExecuteChanged();
        CancelUpdateDownloadCommand.NotifyCanExecuteChanged();
        OpenDownloadedUpdateCommand.NotifyCanExecuteChanged();
        OpenUpdateReleaseCommand.NotifyCanExecuteChanged();
    }
}
