using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Updates;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void UpdateDialogFirstOpen()
    {
        var workspace = UpdateFixture(motion: true);
        var release = new AvailableUpdate(new Version(9, 9, 9), "v9.9.9",
            "```javascript\nconst release = 99;\nconsole.log(release);\n```\n\n" +
                string.Join('\n', Enumerable.Repeat("Offline release notes fixture that wraps and scrolls.", 18)),
            "https://github.com/pengpercy/LiberCode/releases/tag/v9.9.9", null);
        SetRelease(workspace, release);
        SetUpdatePhase(workspace, "Available");
        var window = new MainWindow { DataContext = workspace, Width = 960, Height = 590 };
        window.Show();
        try
        {
            Pump(260);
            var pill = window.FindControl<Button>("AppUpdatePill")!;
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var sidebarCheck = sidebar.FindControl<Button>("CheckUpdatesButton")!;
            AssertOpensAtStableSize(window, workspace, (Flyout)pill.Flyout!, pill, OpenByClick, "toolbar");

            SetRelease(workspace, null);
            SetUpdatePhase(workspace, "Checking");
            Pump(95);
            var sidebarFlyout = (Flyout)sidebarCheck.Flyout!;
            AssertOpensAtStableSize(window, workspace, sidebarFlyout, sidebarCheck, OpenByClick, "sidebar");
            Require(!workspace.UpdateHasVersion && workspace.ShowUpdatePulse, "checking is stable and still shows its progress pulse");

            SetUpdatePhase(workspace, "Current");
            Pump(95);
            // A new MainWindow verifies the native menu path is not merely reusing the toolbar's warm presenter.
            var reducedWorkspace = UpdateFixture(motion: false);
            SetUpdatePhase(reducedWorkspace, "Current");
            var menuWindow = new MainWindow { DataContext = reducedWorkspace, Width = 960, Height = 590 };
            menuWindow.Show();
            try
            {
                Pump(160);
                var freshAnchor = menuWindow.FindControl<Grid>("AppUpdateToolbarAnchor")!;
                var hiddenPill = menuWindow.FindControl<Button>("AppUpdatePill")!;
                Require(!hiddenPill.IsEffectivelyVisible, "native menu fixture has no pill shown");
                AssertOpensAtStableSize(menuWindow, reducedWorkspace, (Flyout)hiddenPill.Flyout!, freshAnchor,
                    () => typeof(MainWindow).GetMethod("ShowApplicationUpdateFromMenu", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(menuWindow, []), "native menu");
            }
            finally { menuWindow.Close(); }

            void OpenByClick(Button button) => Click(window, button, settleMs: 0);
        }
        finally { window.Close(); }
        VerifyManualLinuxUpdateRoute();
        NativeBackgroundUpdateFlag();
        Console.WriteLine("Application update: toolbar, sidebar and native menu use the same first/reopen geometry and close via Escape.");
    }

    private static void VerifyManualLinuxUpdateRoute()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64)) return;
        var temp = Directory.CreateTempSubdirectory("libercode-headless-package-route-");
        try
        {
            var architecture = RuntimeInformation.ProcessArchitecture;
            var suffix = architecture == Architecture.Arm64 ? "aarch64" : "x86_64";
            var machine = architecture == Architecture.Arm64 ? (ushort)0xb7 : (ushort)0x3e;
            var appImage = new byte[64];
            "\u007fELF"u8.CopyTo(appImage);
            appImage[4] = 2; appImage[5] = 1; appImage[6] = 1;
            appImage[8] = (byte)'A'; appImage[9] = (byte)'I'; appImage[10] = 2;
            BinaryPrimitives.WriteUInt16LittleEndian(appImage.AsSpan(18), machine);
            BinaryPrimitives.WriteUInt16LittleEndian(appImage.AsSpan(52), 64);
            var name = $"LiberCode-9.9.9.linux.{suffix}.AppImage";
            using var updater = MakeUpdater(includeDigest: true);
            var vm = MakeWorkspace(updater);
            Run(vm.CheckForUpdateCommand.ExecuteAsync(null));
            Require(vm.UpdateCanDownload && vm.UpdateCanOpenRelease, "verified official AppImage is selectable");
            Run(vm.DownloadUpdateCommand.ExecuteAsync(null));
            Require(vm.UpdateCanOpenDownload && !vm.UpdateCanOpenInstallerManually && vm.UpdateStatusText.Contains("AppImage", StringComparison.Ordinal),
                "Linux verified package is a manual handoff, never an in-place installer");
            File.WriteAllBytes(Path.Combine(temp.FullName, "9.9.9", name), new byte[64]);
            Run(vm.OpenDownloadedUpdateCommand.ExecuteAsync(null));
            Require(!vm.UpdateCanOpenDownload && vm.UpdateCanDownload && vm.UpdateCanOpenRelease,
                "an exact click revalidates the digest and rejects a replaced package before any OS handoff");
            using var manualUpdater = MakeUpdater(includeDigest: false);
            var manual = MakeWorkspace(manualUpdater);
            Run(manual.CheckForUpdateCommand.ExecuteAsync(null));
            Require(!manual.UpdateCanDownload && !manual.UpdateCanOpenDownload && manual.UpdateCanOpenRelease,
                "an undigested release remains discoverable through its official page only");
            Console.WriteLine("Application package route: verified manual AppImage, tamper rejection, official fallback without digest.");

            UpdateService MakeUpdater(bool includeDigest)
            {
                var releases = new List<GitHubReleaseDto>
                {
                    new("v9.9.9", null, null, "https://github.com/pengpercy/LiberCode/releases/tag/v9.9.9",
                        false, false, [new(name, $"https://github.com/pengpercy/LiberCode/releases/download/v9.9.9/{name}",
                        appImage.Length, includeDigest ? "sha256:" + Convert.ToHexString(SHA256.HashData(appImage)) : null)])
                };
                var handler = new UpdateMediaFixture(JsonSerializer.SerializeToUtf8Bytes(releases, UpdateJsonContext.Default.ListGitHubReleaseDto), appImage);
                var constructor = typeof(UpdateService).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, null,
                    [typeof(HttpMessageHandler), typeof(string)], null)!;
                return (UpdateService)constructor.Invoke([handler, "pengpercy/LiberCode"]);
            }

            MainWindowViewModel MakeWorkspace(UpdateService service)
            {
                var constructor = typeof(MainWindowViewModel).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
                    .Single(x => x.GetParameters().Length == 6);
                return (MainWindowViewModel)constructor.Invoke([new InMemoryOrchestrationEngine(), false, null, service, temp.FullName, false]);
            }
        }
        finally { temp.Delete(true); }

        static void Run(Task operation)
        {
            for (var i = 0; i < 150 && !operation.IsCompleted; i++) Pump(20);
            Require(operation.IsCompleted, "offline update command resulted");
            operation.GetAwaiter().GetResult();
        }
    }

    private sealed class UpdateMediaFixture(byte[] metadata, byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(request.RequestUri!.Host == "api.github.com" ? metadata : payload)
            });
    }

    private static void AssertOpensAtStableSize(MainWindow window, MainWindowViewModel workspace, Flyout flyout,
        Control anchor, Action open, string label)
    {
        var card = (AppUpdateCard)flyout.Content!;
        var surface = card.FindControl<Border>("UpdateCardSurface")!;
        var status = card.FindControl<TextBlock>("UpdateStatusLabel")!;
        var bounds = new List<Rect>();
        var opacity = new List<double>();
        var prepared = 0;
        void OnOpening(object? sender, EventArgs args)
        {
            Require(ReferenceEquals(card.DataContext, workspace) && flyout.Popup.ShouldUseOverlayLayer,
                $"{label} prepares bound state and the in-window host before initial placement");
            prepared++;
        }
        void OnLayout(object? sender, EventArgs args)
        {
            if (!flyout.Popup.IsOpen || !ReferenceEquals(TopLevel.GetTopLevel(surface), window) ||
                surface.Bounds.Width <= 0 || surface.Bounds.Height <= 0 ||
                surface.TranslatePoint(default, window) is not { } point) return;
            bounds.Add(new Rect(point, surface.Bounds.Size));
            opacity.Add(surface.Opacity);
        }

        flyout.Opening += OnOpening;
        surface.LayoutUpdated += OnLayout;
        try
        {
            open();
            Pump(310);
            OnLayout(null, EventArgs.Empty);
            Require(flyout.IsOpen && flyout.Popup.IsUsingOverlayLayer && ReferenceEquals(flyout.Target, anchor) &&
                bounds.Count > 1 && status.Text == workspace.UpdateStatusText, $"{label} first open has its real anchor and complete content");
            if (label == "toolbar")
            {
                var code = card.GetVisualDescendants().OfType<FindTextBlock>()
                    .Single(x => x.IsEffectivelyVisible && x.Classes.Contains("markdownCodeText"));
                Require(code.Inlines!.OfType<Run>().Any(run => run.Text == "const" && run.Foreground is ISolidColorBrush) &&
                    card.GetVisualDescendants().OfType<Control>().Any(x => x.IsEffectivelyVisible && x.Classes.Contains("markdownCodeGutter")) &&
                    card.GetVisualDescendants().OfType<ToggleButton>().Any(x => x.IsEffectivelyVisible && x.Classes.Contains("markdownCodeWrap")) &&
                    card.GetVisualDescendants().OfType<Button>().Any(x => x.IsEffectivelyVisible && x.Classes.Contains("markdownCodeCopy") &&
                        x.Cursor?.ToString() == StandardCursorType.Hand.ToString()),
                    "actual release notes use the shared syntax, line numbers, wrap and copy controls without enabling chat mode");
            }
            var first = bounds[0];
            var firstSettled = bounds[^1];
            foreach (var sample in bounds)
            {
                Near(sample.Width, firstSettled.Width, $"{label}: no width stretch during first open");
                Near(sample.Height, firstSettled.Height, $"{label}: no height stretch during first open");
            }
            Near(first.Width, 348, $"{label}: fixed card width");
            Require(firstSettled.X >= -1 && firstSettled.Y >= -1 && firstSettled.Right <= window.Bounds.Width + 1 &&
                firstSettled.Bottom <= window.Bounds.Height + 1, $"{label} card fits in narrow main window");
            Require(workspace.UpdateMotionEnabled || opacity.All(alpha => alpha >= .99),
                $"{label} reduced motion shows fully opaque content immediately");
            CloseByEscape();

            bounds.Clear();
            open();
            Pump(305);
            OnLayout(null, EventArgs.Empty);
            Require(prepared == 2 && bounds.Count > 1, $"{label} reopened the same presenter");
            Near(bounds[0].Width, first.Width, $"{label} first/reopen width");
            Near(bounds[0].Height, first.Height, $"{label} first/reopen height");
            Near(bounds[^1].X, firstSettled.X, $"{label} first/reopen x placement");
            Near(bounds[^1].Y, firstSettled.Y, $"{label} first/reopen y placement");
            Console.WriteLine($"{label}: first {first.Width:F0}×{first.Height:F0}, reopen {bounds[0].Width:F0}×{bounds[0].Height:F0}");
            CloseByEscape();
        }
        finally
        {
            flyout.Hide();
            surface.LayoutUpdated -= OnLayout;
            flyout.Opening -= OnOpening;
        }

        void CloseByEscape()
        {
            var focus = surface.GetVisualDescendants().OfType<CheckBox>().Single();
            Require(focus.Focus(NavigationMethod.Tab), $"{label} keyboard can focus the real popup");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(100);
            Require(!flyout.IsOpen, $"{label} Escape closes the popup");
        }
    }

    private static void AssertOpensAtStableSize(MainWindow window, MainWindowViewModel workspace, Flyout flyout,
        Button anchor, Action<Button> open, string label) =>
        AssertOpensAtStableSize(window, workspace, flyout, anchor, () => open(anchor), label);

    private static MainWindowViewModel UpdateFixture(bool motion)
    {
        var constructor = typeof(MainWindowViewModel).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
            .Single(x => x.GetParameters().Length == 6);
        return (MainWindowViewModel)constructor.Invoke([new InMemoryOrchestrationEngine(), true, null, null, null, motion]);
    }

    private static void SetRelease(MainWindowViewModel workspace, AvailableUpdate? release)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(MainWindowViewModel).GetField("_pendingUpdate", flags)!.SetValue(workspace, release);
        typeof(MainWindowViewModel).GetField("_showUpdateIndicator", flags)!.SetValue(workspace, release is not null);
    }

    private static void SetUpdatePhase(MainWindowViewModel workspace, string phase)
    {
        var method = typeof(MainWindowViewModel).GetMethod("SetUpdatePhase", BindingFlags.Instance | BindingFlags.NonPublic)!;
        method.Invoke(workspace, [Enum.Parse(method.GetParameters()[0].ParameterType, phase)]);
    }
}
