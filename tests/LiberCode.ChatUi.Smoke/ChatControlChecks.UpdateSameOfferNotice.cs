using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Updates;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void UpdateSameOfferNotice()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string refusal = "无法原位安装。更新包已保留，可以重试或手动安装。";
        var root = Directory.CreateTempSubdirectory("libercode-update-same-package-");
        var handler = new SameOfferReleaseHandler();
        using var updater = (UpdateService)typeof(UpdateService).GetConstructor(hidden, null,
            [typeof(HttpMessageHandler), typeof(string)], null)!.Invoke([handler, "pengpercy/LiberCode"]);
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var ctor = typeof(MainWindowViewModel).GetConstructors(hidden).Single(method => method.GetParameters().Length == 6);
            var active = workspace = (MainWindowViewModel)ctor.Invoke(
                [new InMemoryOrchestrationEngine(), false, null, updater, root.FullName, false]);
            var card = new AppUpdateCard { DataContext = active };
            window = new Window { Width = 460, Height = 430, Content = card };
            window.Show();
            var label = card.FindControl<TextBlock>("UpdateStatusLabel")!;

            handler.Release = Cache("99.1.0", 11);
            Check("v99.1.0", 1);
            var genericStatus = active.UpdateStatusText;
            typeof(MainWindowViewModel).GetField("_updateInstallNotice", hidden)!.SetValue(active, refusal);
            var beforeCheck = active.UpdateStatusText;
            Require(!string.IsNullOrEmpty(beforeCheck) && beforeCheck != genericStatus, "the previous installation refusal is currently displayed");
            Check("v99.1.0", 2);
            Require(active.UpdateStatusText == beforeCheck && label.IsEffectivelyVisible && label.Text == beforeCheck,
                "Rechecking the same verified package retains its safe installation refusal.");
            handler.Fail = true;
            Check("v99.1.0", 3);
            Require(label.Text == beforeCheck, "a failed release query leaves the previous safe refusal visible");
            handler.Fail = false;

            handler.Release = Cache("99.1.0", 17);
            Check("v99.1.0", 4);
            Require(active.UpdateStatusText != beforeCheck && label.Text == active.UpdateStatusText,
                "changing the official-package digest under the same tag does not inherit an old refusal");
            typeof(MainWindowViewModel).GetField("_updateInstallNotice", hidden)!.SetValue(active, refusal);
            handler.Release = Cache("99.1.1", 37);
            Check("v99.1.1", 5);
            Require(active.UpdateStatusText != beforeCheck, "a different release does not carry the prior refusal");

            handler.Release = null;
            Recheck(6);
            Require(active.AvailableUpdateVersion == "v99.1.1" && active.UpdateCanOpenDownload &&
                active.UpdateDownloadProgress == 100,
                "An empty release feed does not discard the still-verified newer local update.");
            handler.Release = Cache("99.1.0", 61);
            Recheck(7);
            Require(active.AvailableUpdateVersion == "v99.1.1" && active.UpdateCanOpenDownload,
                "an older feed cannot replace the still-verified newer installer");
            File.WriteAllText(Path.Combine(root.FullName, "99.1.1", "LiberCode-99.1.1.linux.x86_64.AppImage"),
                "not a verified package");
            handler.Release = null;
            Recheck(8);
            Require(!active.UpdateHasVersion && !active.UpdateCanOpenDownload,
                "an altered cache never stays ready on empty feed");

            handler.Release = new("v99.2.0", null, null,
                "https://github.com/pengpercy/LiberCode/releases/tag/v99.2.0", false, false, []);
            Recheck(9);
            Require(active.AvailableUpdateVersion == "v99.2.0", "the independent poll fixture has an available update");
            var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            typeof(MainWindowViewModel).GetField("_updateTimer", hidden)!.SetValue(active, timer);
            var lastCheck = typeof(MainWindowViewModel).GetField("_lastUpdateCheck", hidden)!;
            var tick = typeof(MainWindowViewModel).GetMethod("OnBackgroundUpdateTick", hidden)!;
            try
            {
                lastCheck.SetValue(active, DateTimeOffset.UtcNow.AddHours(-7));
                handler.Fail = true;
                Tick(10);
                Require(timer.Interval == TimeSpan.FromMinutes(2) &&
                        active.AvailableUpdateVersion == "v99.2.0" && !active.ShowUpdateRetryCheck,
                    "A transient background update failure keeps the offer and schedules exactly one short retry.");
                Tick(11);
                Require(timer.Interval == TimeSpan.FromHours(6) && !active.ShowUpdateRetryCheck,
                    "a failed retry resumes the ordinary cadence without repeating");
                tick.Invoke(active, [timer, EventArgs.Empty]);
                Pump(60);
                Require(handler.Requests == 11, "an immediate follow-up tick does not issue another request");

                lastCheck.SetValue(active, DateTimeOffset.UtcNow.AddHours(-7));
                Tick(12);
                handler.Fail = false;
                Tick(13);
                Require(timer.Interval == TimeSpan.FromHours(6) && active.AvailableUpdateVersion == "v99.2.0",
                    "a recovered feed is accepted on the requested retry and then resumes normal cadence");
            }
            finally { timer.Stop(); }

            // The same offer is still available, but the cached bytes might
            // have changed between the original check and the failed refresh.
            handler.Release = Cache("99.3.0", 73);
            Check("v99.3.0", 14);
            var install = card.FindControl<Button>("UpdatePrimaryInstallAction")!;
            Require(install.IsEffectivelyVisible, "the intact fake offer is ready before the failed refresh");
            var cachePath = Path.Combine(root.FullName, "99.3.0", "LiberCode-99.3.0.linux.x86_64.AppImage");
            var replaced = File.ReadAllBytes(cachePath);
            replaced[^1] ^= 0xff; // Same file length and package header; only its digest has changed.
            File.WriteAllBytes(cachePath, replaced);
            handler.Fail = true;
            Recheck(15);
            Require(!active.UpdateCanOpenDownload && !install.IsEffectivelyVisible,
                "A failed update refresh must not offer installation from a changed cached package.");
            Require(active.AvailableUpdateVersion == "v99.3.0" && active.UpdateCanDownload &&
                    active.ShowUpdateRetryCheck && active.UpdateDownloadProgress == 0,
                "the failed refresh still allows retrying the known official offer without claiming a verified download");
            Require(File.ReadAllBytes(cachePath).SequenceEqual(replaced),
                "checking a changed package neither replaces nor deletes the cached bytes");

            handler.Fail = false;
            handler.Release = Cache("99.4.0", 79);
            Check("v99.4.0", 16);
            typeof(MainWindowViewModel).GetField("_updateInstallNotice", hidden)!.SetValue(active, refusal);
            var noticeBeforeCaseChange = active.UpdateStatusText;
            var offer = handler.Release!;
            var asset = offer.Assets!.Single();
            var equivalentDigest = "SHA256:" + asset.Digest![7..].ToLowerInvariant();
            handler.Release = offer with { Assets = [asset with { Digest = equivalentDigest }] };
            Check("v99.4.0", 17);
            Require(active.UpdateStatusText == noticeBeforeCaseChange &&
                    label.IsEffectivelyVisible && label.Text == noticeBeforeCaseChange,
                "Changing only the verified digest casing must retain the same package's installation notice.");

            void Tick(int count)
            {
                tick.Invoke(active, [timer, EventArgs.Empty]);
                var wait = Stopwatch.StartNew();
                while ((handler.Requests != count || !active.UpdateCanCheck) && wait.Elapsed < TimeSpan.FromSeconds(8))
                    Pump(10);
                Require(handler.Requests == count && active.UpdateCanCheck, "the fake background request finished");
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            root.Delete(recursive: true);
        }

        GitHubReleaseDto Cache(string version, byte marker)
        {
            var package = new byte[64];
            "\u007fELF"u8.CopyTo(package);
            package[4] = 2; package[5] = 1; package[6] = 1;
            package[8] = (byte)'A'; package[9] = (byte)'I'; package[10] = 2;
            BinaryPrimitives.WriteUInt16LittleEndian(package.AsSpan(18), 0x3e);
            BinaryPrimitives.WriteUInt16LittleEndian(package.AsSpan(52), 64);
            package[63] = marker;
            var name = $"LiberCode-{version}.linux.x86_64.AppImage";
            File.WriteAllBytes(Path.Combine(root.CreateSubdirectory(version).FullName, name), package);
            const string url = "https://github.com/pengpercy/LiberCode/releases";
            return new("v" + version, null, null, url + "/tag/v" + version, false, false,
                [new(name, url + "/download/v" + version + "/" + name, package.Length,
                    "sha256:" + Convert.ToHexString(SHA256.HashData(package)))]);
        }

        void Recheck(int expectedRequests)
        {
            var vm = workspace!;
            vm.CheckForUpdateCommand.Execute(null);
            var stopwatch = Stopwatch.StartNew();
            bool Finished() => handler.Requests == expectedRequests && vm.UpdateCanCheck;
            while (!Finished() && stopwatch.Elapsed < TimeSpan.FromSeconds(8)) Pump(10);
            Require(Finished(), "the actual release recheck finished");
        }

        void Check(string tag, int expectedRequests)
        {
            var vm = workspace!;
            vm.CheckForUpdateCommand.Execute(null);
            var stopwatch = Stopwatch.StartNew();
            bool Ready() => handler.Requests == expectedRequests && vm.AvailableUpdateVersion == tag &&
                vm.UpdateCanCheck && vm.UpdateCanOpenDownload;
            while (!Ready() && stopwatch.Elapsed < TimeSpan.FromSeconds(8)) Pump(10);
            Require(Ready(), "the command finished with a verified local package");
            Pump(30);
        }
    }

    private sealed class SameOfferReleaseHandler : HttpMessageHandler
    {
        public bool Fail { get; set; }
        public int Requests { get; private set; }
        public GitHubReleaseDto? Release { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Require(request.Method == HttpMethod.Get && request.RequestUri?.Host == "api.github.com",
                "only the fixture release API is expected, never an installer launch or real network");
            Requests++;
            if (Fail) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(
                    Release is { } release ? [release] : [], UpdateJsonContext.Default.ListGitHubReleaseDto))
            });
        }
    }
}
