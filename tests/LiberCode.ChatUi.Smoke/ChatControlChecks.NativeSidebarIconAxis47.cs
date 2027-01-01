using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Helpers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen AppSidebarLayout.browser.test.ts:47. Native Linux right-caption
    // toolbar/footer axis only. Observe the host's actual existing caption
    // side; never modify environment, config, platform or internal state.
    internal static void NativeSidebarIconAxis47()
    {
        Require(OperatingSystem.IsLinux() && DesktopWindowChrome.LinuxButtonSide == CaptionButtonSide.Right,
            "native sidebar icon axis 47 requires actual Linux right-caption chrome; hold on other chrome");

        var engine = new InMemoryOrchestrationEngine();
        var source = engine.CreateThread("sidebar-icon-axis47", "Fixture", "Inert sidebar alignment", Selection);
        var originalEvents = engine.GetEvents(source.ThreadId).ToArray();
        var vm = new MainWindowViewModel(engine, staticPreview: true);
        vm.Settings.StopProviderBackgroundRefresh();
        vm.ActiveThread = source;
        var window = new MainWindow { Width = 1260, Height = 750, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            Pump(180);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var pane = window.FindControl<Grid>("PaneGrid")!;
            var toggle = window.FindControl<Button>("SidebarToggleButton")!;
            var settings = sidebar.FindControl<Button>("SidebarSettingsButton")!;
            var settingsGlyph = sidebar.FindControl<SymbolIcon>("SidebarSettingsGlyph")!;
            var toggleGlyph = toggle.GetVisualDescendants().OfType<SymbolIcon>().Single(icon => icon.IconKey == "SidebarIcon");
            var measurements = new List<(string Phase, double Toggle, double Settings)>();

            Require(vm.IsStaticPreview && !vm.IsImportedPreview && vm.Providers.Count == 0 && vm.IsSidebarOpen &&
                ReferenceEquals(toggle.Command, vm.ToggleSidebarCommand) &&
                ReferenceEquals(settings.Command, vm.ToggleSettingsCommand) &&
                settingsGlyph.IconKey == "WorkspaceSettingsIcon" &&
                DesktopWindowChrome.LinuxButtonSide == CaptionButtonSide.Right && SourceIntact(),
                "actual synthetic MainWindow uses its ordinary existing right-caption and footer controls");
            Measure("wide default", 1260, 1);
            var originalWidth = pane.ColumnDefinitions[0].Width.Value;
            var originalTurn = vm.ActiveThread;
            window.Width = 960;
            Measure("narrow default", 960, 1);

            window.Width = 1260;
            Measure("restored wide", 1260, 1);
            // Real existing native workspace density actions, not CSS or a
            // fabricated layout transform. Two supported half-steps bracket
            // the frozen web font scale of 18/16 without pretending the
            // mobile web viewport is a native desktop window.
            Require(window.TryApplyWorkspaceZoom(MainWindowZoomAction.In),
                "actual native first workspace density increase accepted");
            Measure("native zoom half-step", 1260, Math.Sqrt(1.2));
            Require(window.TryApplyWorkspaceZoom(MainWindowZoomAction.In),
                "actual native second workspace density increase accepted");
            Measure("native zoom full-step", 1260, 1.2);
            Require(window.TryApplyWorkspaceZoom(MainWindowZoomAction.Reset),
                "actual native workspace density reset accepted");
            Measure("native zoom reset", 1260, 1);

            Require(measurements.Count == 6 && SourceIntact() &&
                ReferenceEquals(vm.ActiveThread, originalTurn) && Math.Abs(pane.ColumnDefinitions[0].Width.Value - originalWidth) <= 1,
                "all actual layout changes preserve original conversation, source, event list and sidebar width");
            Console.WriteLine("Native sidebar icon axis 47 preflight: actual Linux right-caption native toolbar and footer glyphs, six real width/density layouts, same source, mounted controls and original owner.");
            if (measurements.Any(sample => Math.Abs(sample.Toggle - sample.Settings) > .1))
                Console.WriteLine("Native sidebar icon axis 47 old outcome: actual toolbar and footer icon centers disagree in at least one supported native layout.");
            Require(measurements.All(sample => Math.Abs(sample.Toggle - sample.Settings) <= .1),
                "Native sidebar icon axis 47 regression: actual right-caption toggle and footer settings glyph centers must align at supported widths and workspace densities");
            Console.WriteLine("Native sidebar icon axis 47 accepted: actual toolbar and footer settings glyph centers align in six Linux native default/narrow/zoom/restored layouts; source and original owner unchanged.");

            void Measure(string phase, double width, double scale)
            {
                Pump(180);
                WaitFor(() => Math.Abs(window.Bounds.Width - width) <= 1 && Math.Abs(window.WorkspaceZoomFactor - scale) < .0001 &&
                    vm.IsSidebarOpen && sidebar.IsEffectivelyVisible && toggle.IsEffectivelyVisible && settings.IsEffectivelyVisible &&
                    toggleGlyph.IsEffectivelyVisible && settingsGlyph.IsEffectivelyVisible &&
                    toggleGlyph.Bounds is { Width: > 0, Height: > 0 } && settingsGlyph.Bounds is { Width: > 0, Height: > 0 } &&
                    ReferenceEquals(TopLevel.GetTopLevel(toggleGlyph), window) &&
                    ReferenceEquals(TopLevel.GetTopLevel(settingsGlyph), window) &&
                    toggleGlyph.TranslatePoint(new Point(toggleGlyph.Bounds.Width / 2, toggleGlyph.Bounds.Height / 2), window) is not null &&
                    settingsGlyph.TranslatePoint(new Point(settingsGlyph.Bounds.Width / 2, settingsGlyph.Bounds.Height / 2), window) is not null,
                    "actual named toolbar/footer glyphs reach measured visible window and density layout");
                var left = toggleGlyph.TranslatePoint(new Point(toggleGlyph.Bounds.Width / 2, toggleGlyph.Bounds.Height / 2), window)!.Value;
                var right = settingsGlyph.TranslatePoint(new Point(settingsGlyph.Bounds.Width / 2, settingsGlyph.Bounds.Height / 2), window)!.Value;
                Require(double.IsFinite(left.X) && double.IsFinite(right.X) && left.X >= 0 && right.X >= 0 &&
                    left.X < sidebar.Bounds.Width * scale && right.X < sidebar.Bounds.Width * scale && left.Y < right.Y &&
                    ReferenceEquals(toggle.Command, vm.ToggleSidebarCommand) && ReferenceEquals(settings.Command, vm.ToggleSettingsCommand) &&
                    SourceIntact(), "actual distinct toolbar and footer symbols belong to the same still-open sidebar owner");
                measurements.Add((phase, left.X, right.X));
                Console.WriteLine($"Native sidebar icon axis 47 measured: phase={phase}; width={window.Bounds.Width:F1}; scale={window.WorkspaceZoomFactor:F6}; toggleX={left.X:F4}; settingsX={right.X:F4}; sidebar={sidebar.Bounds.Width:F2}.");
            }
        }
        finally { window.Close(); vm.CloseOrchestration(); }

        bool SourceIntact() => vm.ActiveThread?.ThreadId == source.ThreadId && vm.Threads.Count == 1 &&
            engine.ListThreads().Count == 1 && engine.GetThread(source.ThreadId) == source &&
            engine.GetEvents(source.ThreadId).SequenceEqual(originalEvents) && vm.Threads.Single() == source;
    }
}
