using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using LiberCode.Core.Updates;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3UpdateRetryPresentation()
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
