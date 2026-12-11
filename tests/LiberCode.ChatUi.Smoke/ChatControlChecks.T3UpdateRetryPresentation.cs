using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using LiberCode.Core.Updates;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3UpdateRetryPresentation(bool cancelBeforeReady = false, bool httpFailure = false, bool cancelledTransportFails = false, bool competingDownload = false)
    {
        if (RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64) ||
            !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) return;
        if (OperatingSystem.IsWindows() && !OperatingSystem.IsWindowsVersionAtLeast(10) &&
            RuntimeInformation.ProcessArchitecture != Architecture.X64) return;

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
                workspace.CancelUpdateDownloadCommand.Execute(null);
                Require(firstToken.IsCancellationRequested, "the user cancelled before the pending receipt");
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
