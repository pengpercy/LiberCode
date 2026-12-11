using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Updates;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void ManagedUpdateOptOut(AvailableUpdate candidate)
    {
        const string backgroundOnly = "LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES";
        const string managed = "LIBERCODE_DISABLE_APP_UPDATES";
        const string preference = "appUpdates.autoDownload";
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        var vmType = typeof(MainWindowViewModel);
        var ctor = vmType.GetConstructors(privateInstance).Single(x => x.GetParameters().Length == 6);
        var serviceCtor = typeof(UpdateService).GetConstructor(privateInstance, binder: null,
            [typeof(HttpMessageHandler), typeof(string)], modifiers: null)!;
        var previousBackground = Environment.GetEnvironmentVariable(backgroundOnly);
        var previousManaged = Environment.GetEnvironmentVariable(managed);
        var root = Directory.CreateTempSubdirectory("libercode-managed-update-");
        try
        {
            Environment.SetEnvironmentVariable(backgroundOnly, "1");
            Environment.SetEnvironmentVariable(managed, "1");
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "update-preferences.db"));
            store.WriteSetting(preference, "true");
            using var blockedHandler = new EmptyManagedUpdateFeed();
            var blocked = Create(blockedHandler, store);
            try
            {
                StartUpdater(blocked);
                CheckPreferenceControl(blocked, editable: false);
                blocked.AutomaticallyDownloadAppUpdates = false;
                Require(blocked.AutomaticallyDownloadAppUpdates && store.ReadSetting(preference) == "true",
                    "a locked update preference keeps its previously stored value");
                Wait(blocked.CheckForUpdateCommand.ExecuteAsync(null));
                Require(blockedHandler.Requests == 0,
                    "the global update switch blocks manual update checks before contacting the release feed");
                Wait((Task)vmType.GetMethod("RunUpdateCheckAsync", privateInstance)!.Invoke(blocked, [true, false])!);
                Require(blockedHandler.Requests == 0 && !blocked.UpdateCanCheck && blocked.UpdateStatusText is
                        "当前已禁用应用更新。" or "App updates are disabled.",
                    "the global update switch blocks scheduled checks and reports why updates are unavailable");

                SetRelease(blocked, candidate);
                SetUpdatePhase(blocked, "Available");
                Require(!blocked.UpdateCanDownload && !blocked.DownloadUpdateCommand.CanExecute(null),
                    "the global update switch does not allow a stale offered package to be downloaded");
                Wait(blocked.DownloadUpdateCommand.ExecuteAsync(null));
                Require(blockedHandler.Requests == 0,
                    "even a direct download command cannot bypass the global update switch");
                vmType.GetField("_downloadedUpdatePath", privateInstance)!.SetValue(blocked,
                    Path.Combine(root.FullName, "inert ready package"));
                SetUpdatePhase(blocked, "Ready");
                Require(!blocked.UpdateCanOpenDownload && !blocked.OpenDownloadedUpdateCommand.CanExecute(null),
                    "the global update switch does not offer installation of a previously prepared package");
            }
            finally { Close(blocked); }

            Environment.SetEnvironmentVariable(managed, null);
            using var allowedHandler = new EmptyManagedUpdateFeed();
            var allowed = Create(allowedHandler, store);
            try
            {
                StartUpdater(allowed);
                CheckPreferenceControl(allowed, editable: true);
                allowed.AutomaticallyDownloadAppUpdates = false;
                Require(!allowed.AutomaticallyDownloadAppUpdates && store.ReadSetting(preference) == "false",
                    "disabling only background checks still lets the user save their preference");
                Require(allowed.UpdateCanCheck, "the background-only switch does not hide manual update checking");
                Wait(allowed.CheckForUpdateCommand.ExecuteAsync(null));
                Require(allowedHandler.Requests == 1 && allowed.UpdateCanCheck,
                    "an ordinary manual check still reaches the fake release feed when only background checks are disabled");
            }
            finally { Close(allowed); }
        }
        finally
        {
            Environment.SetEnvironmentVariable(backgroundOnly, previousBackground);
            Environment.SetEnvironmentVariable(managed, previousManaged);
            root.Delete(recursive: true);
        }

        MainWindowViewModel Create(EmptyManagedUpdateFeed handler, SqliteOrchestrationEngine store)
        {
            var service = serviceCtor.Invoke([handler, "pengpercy/LiberCode"]);
            return (MainWindowViewModel)ctor.Invoke([store, false, null, service, root.FullName, false]);
        }

        void StartUpdater(MainWindowViewModel workspace) =>
            vmType.GetMethod("StartBackgroundUpdater", privateInstance)!.Invoke(workspace, []);

        static void CheckPreferenceControl(MainWindowViewModel workspace, bool editable)
        {
            var card = new AppUpdateCard { DataContext = workspace };
            var window = new Window { Width = 400, Height = 420, Content = card };
            window.Show();
            try
            {
                Pump(50);
                var option = card.GetVisualDescendants().OfType<CheckBox>().Single();
                Require(option.IsEffectivelyEnabled == editable,
                    "The managed update card must not allow editing the automatic-download preference.");
                Require(option.IsChecked == true, "the actual update card reads the saved preference even without scheduling checks");
            }
            finally { window.Close(); }
        }

        void Close(MainWindowViewModel workspace)
        {
            vmType.GetMethod("DisposeUpdater", privateInstance)!.Invoke(workspace, []);
            vmType.GetMethod("CloseOrchestration", privateInstance)!.Invoke(workspace, []);
        }

        static void Wait(Task task)
        {
            for (var attempt = 0; !task.IsCompleted && attempt < 100; attempt++) Pump(20);
            Require(task.IsCompleted, "the fake update command returns before its local deadline");
            task.GetAwaiter().GetResult();
        }
    }

    private sealed class EmptyManagedUpdateFeed : HttpMessageHandler
    {
        private int _requests;
        public int Requests => Volatile.Read(ref _requests);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    internal static void T3UpdateRetryPresentation(bool cancelBeforeReady = false, bool httpFailure = false, bool cancelledTransportFails = false, bool competingDownload = false)
    {
        if (RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64) ||
            !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) return;
        if (OperatingSystem.IsWindows() && !OperatingSystem.IsWindowsVersionAtLeast(10) &&
            RuntimeInformation.ProcessArchitecture != Architecture.X64) return;

        if (!cancelBeforeReady && !httpFailure && !cancelledTransportFails && !competingDownload)
            ManagedUpdateOptOut(Candidate(new Version(9, 14, 0), hasDigest: true));

        var workspace = UpdateFixture(motion: false);
        var failed = Candidate(new Version(9, 10, 0), hasDigest: true);
        SetRelease(workspace, failed);
        SetUpdatePhase(workspace, "DownloadFailed");

        var window = new MainWindow { DataContext = workspace, Width = 960, Height = 650 };
        window.Show();
        try
        {
            Pump(160);
            if (competingDownload)
            {
                SetUpdatePhase(workspace, "Available");
                var attempts = 0;
                var kind = typeof(UpdateService).Assembly.GetType("LiberCode.Core.Updates.UpdateDownloadAlreadyInProgressException");
                var inFlight = kind is null ? new InvalidOperationException("fixture competing transfer") :
                    (Exception)Activator.CreateInstance(kind)!;
                Func<AvailableUpdate, string, IProgress<double>?, CancellationToken, Task<string>> transfer =
                    (offer, directory, progress, token) => ++attempts == 1
                        ? Task.FromException<string>(inFlight) : Task.FromResult("inert-verified-package");
                typeof(LiberCode.ViewModels.MainWindowViewModel).GetField("_getOrDownloadUpdateAsset",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(workspace, transfer);
                workspace.DownloadUpdateCommand.Execute(null);
                Pump(120);
                Require(workspace.UpdateCanDownload && !workspace.IsDownloadingUpdate &&
                    workspace.UpdateStatusText is "另一个更新正在下载。下载结束后可以重试。" or
                        "Another update is downloading. You can retry when it finishes.",
                    "the native update card distinguishes a competing download from a failed transfer");
                workspace.DownloadUpdateCommand.Execute(null);
                Pump(120);
                Require(attempts == 2 && workspace.UpdateCanOpenDownload,
                    "retrying after the competing transfer does not preserve a stale busy status");
                return;
            }

            if (httpFailure)
            {
                SetUpdatePhase(workspace, "Available");
                var attempts = 0;
                Func<AvailableUpdate, string, IProgress<double>?, CancellationToken, Task<string>> transfer =
                    (offer, directory, progress, token) => ++attempts == 1
                        ? Task.FromException<string>(new HttpRequestException("PRIVATE-FIXTURE: untrusted detail", null,
                            System.Net.HttpStatusCode.GatewayTimeout))
                        : Task.FromResult("inert-verified-retry");
                typeof(LiberCode.ViewModels.MainWindowViewModel).GetField("_getOrDownloadUpdateAsset",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(workspace, transfer);
                workspace.DownloadUpdateCommand.Execute(null);
                Pump(160);
                Require(workspace.UpdateCanDownload && !workspace.UpdateCanOpenDownload &&
                    workspace.UpdateStatusText.Contains("HTTP 504", StringComparison.Ordinal) &&
                    !workspace.UpdateStatusText.Contains("PRIVATE-FIXTURE", StringComparison.Ordinal),
                    "the official update retry shows the HTTP status but not raw error text");
                workspace.DownloadUpdateCommand.Execute(null);
                Pump(160);
                Require(attempts == 2 && workspace.UpdateCanOpenDownload &&
                    !workspace.UpdateStatusText.Contains("504", StringComparison.Ordinal),
                    "a completed retry clears the previous HTTP status");
                return;
            }

            if (cancelBeforeReady)
            {
                SetUpdatePhase(workspace, "Available");
                var first = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var second = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var attempts = 0;
                CancellationToken firstToken = default;
                Func<AvailableUpdate, string, IProgress<double>?, CancellationToken, Task<string>> transfer =
                    (offer, directory, progress, token) =>
                    {
                        if (++attempts == 1) { firstToken = token; return first.Task; }
                        return second.Task;
                    };
                typeof(LiberCode.ViewModels.MainWindowViewModel).GetField("_getOrDownloadUpdateAsset",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(workspace, transfer);
                workspace.DownloadUpdateCommand.Execute(null);
                Pump(100);
                Require(attempts == 1 && workspace.IsDownloadingUpdate, "the first update preparation is active");
                var statusChanges = 0;
                workspace.PropertyChanged += (_, change) =>
                {
                    if (change.PropertyName == nameof(MainWindowViewModel.UpdateStatusText)) statusChanges++;
                };
                workspace.CancelUpdateDownloadCommand.Execute(null);
                Require(firstToken.IsCancellationRequested, "the user cancelled before the pending receipt");
                Require(statusChanges > 0 && workspace.IsDownloadingUpdate && !first.Task.IsCompleted &&
                    !workspace.CancelUpdateDownloadCommand.CanExecute(null) &&
                    !workspace.DownloadUpdateCommand.CanExecute(null) &&
                    (workspace.UpdateStatusText is "正在取消下载…" or "Cancelling download…") &&
                    workspace.UpdatePillText == workspace.UpdateStatusText,
                    "The update card must acknowledge cancellation while the old transfer is still settling.");
                if (cancelledTransportFails)
                    first.SetException(new HttpRequestException("inert cancelled transport result", null,
                        System.Net.HttpStatusCode.ServiceUnavailable));
                else
                    first.SetResult("inert-fixture-path-from-cancelled-request");
                Pump(210);
                Require(!workspace.IsDownloadingUpdate && workspace.UpdateCanDownload && !workspace.UpdateCanOpenDownload,
                    "a late successful receipt cannot make a cancelled update ready to install");
                if (cancelledTransportFails)
                    Require(workspace.UpdateDownloadLabel is "下载更新" or "Download update" &&
                        !workspace.UpdateStatusText.Contains("HTTP 503", StringComparison.Ordinal),
                        "a cancelled update ignores a late transport failure");

                workspace.DownloadUpdateCommand.Execute(null);
                Pump(100);
                Require(attempts == 2 && workspace.IsDownloadingUpdate, "a fresh attempt can start after cancellation");
                second.SetResult("inert-fixture-path-from-confirmed-request");
                Pump(210);
                Require(!workspace.IsDownloadingUpdate && workspace.UpdateCanOpenDownload,
                    "only the new uncancelled receipt makes the update ready");
                return;
            }
            var pill = window.FindControl<Button>("AppUpdatePill")!;
            Require(pill.IsEffectivelyVisible && workspace.UpdateCanDownload && !workspace.UpdateCanOpenDownload &&
                workspace.UpdateDownloadLabel is "重新下载" or "Download again" &&
                ToolTip.GetTip(pill) is "下载未完成，点击查看详情并重试" or "Download didn’t finish. Open update details to retry.",
                "a retryable download failure is described correctly on the real toolbar pill");

            typeof(LiberCode.ViewModels.MainWindowViewModel).GetField("_downloadedUpdatePath",
                BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(workspace, "unused-fixture.stale");
            SetRelease(workspace, Candidate(new Version(9, 11, 0), hasDigest: true));
            SetUpdatePhase(workspace, "Available");
            Pump(110);
            Require(workspace.UpdateCanDownload && !workspace.UpdateCanOpenDownload &&
                workspace.AvailableUpdateVersion == "v9.11.0" &&
                ToolTip.GetTip(pill) is "有可用更新，点击查看详情" or "An update is available",
                "a newer available build has its ordinary tooltip and does not offer the older staged file");

            SetRelease(workspace, Candidate(new Version(9, 12, 0), hasDigest: false));
            SetUpdatePhase(workspace, "DownloadFailed");
            Pump(110);
            Require(!workspace.UpdateCanDownload &&
                ToolTip.GetTip(pill) is "有可用更新，点击查看详情" or "An update is available",
                "the tooltip never promises a retry for a package the existing validation disallows");
        }
        finally { window.Close(); }

        static AvailableUpdate Candidate(Version version, bool hasDigest)
        {
            var arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
            var rid = arm ? "arm64" : "x64";
            var name = OperatingSystem.IsMacOS() ? $"LiberCode_{version}.osx-{rid}.zip"
                : OperatingSystem.IsWindows()
                    ? $"LiberCode_{version}.{(OperatingSystem.IsWindowsVersionAtLeast(10) ? "win-" + rid : "win7-x64")}.zip"
                    : $"LiberCode-{version}.linux.{(arm ? "aarch64" : "x86_64")}.AppImage";
            const string releasePage = "https://github.com/pengpercy/LiberCode/releases";
            return new(version, $"v{version}", "", $"{releasePage}/tag/v{version}",
                new(name, $"{releasePage}/download/v{version}/{name}", 1024, hasDigest ? "sha256:" + new string('0', 64) : null));
        }
    }
}
