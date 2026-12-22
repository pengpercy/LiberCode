using System.Reflection;
using Avalonia;
using LiberCode.Core.Persistence;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen sidebar.browser.test.tsx:9; each phase remounts a new window,
    // view model and engine reading the same on-disk desktop preference.
    internal static void NativeSidebarVisibilityPreference()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-sidebar-visibility-");
        var path = Path.Combine(temp.FullName, "fixture.sqlite");
        const string key = "desktop.sidebar-open";
        const string draft = "Unsent sidebar fixture";
        string thread;
        try
        {
            using (var seed = new SqliteOrchestrationEngine(path))
            {
                thread = seed.CreateThread("visibility-fixture", "Fixture", "Visibility fixture", Selection).ThreadId;
                seed.WriteComposerDraft(thread, draft);
            }
            Mount((store, model, window, toggle, expanded, collapsed) =>
            {
                Require(expanded() && store.ReadSetting(key) is null, "clean desktop storage starts expanded without a write");
                Click(window, toggle, 280);
                Require(collapsed() && toggle.IsEffectivelyVisible,
                    "the real toolbar collapses the sidebar and remains available");
                Console.WriteLine("W1078 native preflight: real desktop toolbar collapsed the sidebar on a fresh store.");
            });
            Mount((store, model, window, toggle, expanded, collapsed) =>
            {
                Require(collapsed(),
                    "W1078 red: reopening the same SQLite store restores explicit desktop sidebar collapse.");
                Require(store.ReadSetting(key) == "false", "fresh owner reads the persisted collapsed value");
                model.OpenSearchCommand.Execute(null);
                Pump(280);
                Require(expanded() && store.ReadSetting(key) == "false",
                    "the existing transient search reveal does not overwrite the collapsed preference");
            });
            Mount((store, model, window, toggle, expanded, collapsed) =>
            {
                Require(collapsed(), "closing a transient reveal still restores collapse");
                Click(window, toggle, 280);
                Require(expanded() && store.ReadSetting(key) == "true",
                    "the same real toolbar explicitly opens and stores the expanded preference");
            });
            Mount((store, model, window, toggle, expanded, collapsed) =>
            {
                Require(expanded() && store.ReadSetting(key) == "true" && store.ReadComposerDraft(thread) == draft &&
                    store.GetThread(thread)!.Turns.Count == 0 && store.ReadComposerQueue().Count == 0,
                    "another new owner restores expansion without changing or sending the draft");
            });
            Console.WriteLine("W1078 sidebar preference: fresh SQLite owners restore collapse and expand; search reveal remains transient.");
        }
        finally { temp.Delete(recursive: true); }

        void Mount(Action<SqliteOrchestrationEngine, MainWindowViewModel, MainWindow, Button, Func<bool>, Func<bool>> run)
        {
            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var model = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread) };
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(model.Settings, null);
            var window = new MainWindow { Width = 1280, Height = 800, DataContext = model };
            try
            {
                window.Show();
                Pump(250);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var pane = window.FindControl<Grid>("PaneGrid")!;
                var toggle = window.FindControl<Grid>("LeadingToolbar")!.GetVisualDescendants().OfType<Button>()
                    .Single(button => ReferenceEquals(button.Command, model.ToggleSidebarCommand));
                Require(toggle.IsEffectivelyVisible, "the real toggle remains mounted in both presentations");
                run(store, model, window, toggle,
                    () => model.IsSidebarOpen && sidebar.IsEffectivelyVisible && pane.ColumnDefinitions[0].Width.Value > 0,
                    () => !model.IsSidebarOpen && !sidebar.IsEffectivelyVisible && pane.ColumnDefinitions[0].Width.Value == 0);
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(model, null);
            }
        }
    }

    internal static void T3NativeSidebarLayout()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("sidebar-layout-fixture", "Fixture", "Only fixture conversation", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var window = new MainWindow { Width = 1260, Height = 750, DataContext = workspace };
        window.Show();
        try
        {
            Pump(180);
            var pane = window.FindControl<Grid>("PaneGrid")!;
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var grip = window.FindControl<Border>("SidebarResizeHandle")!;
            var restore = window.FindControl<Border>("SidebarRestoreHandle")!;
            var conversation = window.FindControl<Grid>("ConversationPane")!;
            var leading = window.FindControl<Grid>("LeadingToolbar")!;
            var toggle = leading.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, workspace.ToggleSidebarCommand));
            double Width() => pane.ColumnDefinitions[0].Width.Value;

            var originalWidth = Width();
            Require(workspace.IsSidebarOpen && sidebar.IsEffectivelyVisible && grip.IsEffectivelyVisible &&
                !restore.IsEffectivelyVisible && toggle.IsEffectivelyVisible && originalWidth >= 200,
                "the actual native shell starts with the sidebar, grip and toolbar control visible");
            // The native default-right chrome has an unoccupied leading
            // slot; a configured left caption keeps its original arrangement.
            var linuxRight = OperatingSystem.IsLinux() && string.Equals(
                typeof(MainWindow).Assembly.GetType("LiberCode.Helpers.DesktopWindowChrome", throwOnError: true)!
                    .GetProperty("LinuxButtonSide", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)?.ToString(),
                "Right", StringComparison.Ordinal);
            var wideAxis = linuxRight ? MeasureSidebarIconAxis() : default;

            // Resize through the existing hit-tested border and pointer capture,
            // with no private layout state injected by the test.
            var start = Center(grip, window);
            var end = new Point(start.X + 385, start.Y);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            Pump(250);
            var resizedWidth = Width();
            Require(resizedWidth > originalWidth + 300 && conversation.IsEffectivelyVisible,
                "native drag increases the actual sidebar width without removing the conversation");

            Click(window, toggle, 250);
            Require(!workspace.IsSidebarOpen && Width() == 0 && !sidebar.IsEffectivelyVisible &&
                !grip.IsEffectivelyVisible && restore.IsEffectivelyVisible && toggle.IsEffectivelyVisible &&
                conversation.IsEffectivelyVisible,
                "the toolbar control collapses only the sidebar and remains available while its column is zero");
            Click(window, toggle, 250);
            Require(workspace.IsSidebarOpen && sidebar.IsEffectivelyVisible && !restore.IsEffectivelyVisible,
                "the same toolbar control reopens the sidebar");
            Near(Width(), resizedWidth, "reopening preserves the custom width");

            window.Width = 960;
            Pump(150);
            Require(Width() < resizedWidth && Width() >= 200 && toggle.IsEffectivelyVisible &&
                conversation.IsEffectivelyVisible && conversation.Bounds.Width >= 350,
                "narrower native window clamps the sidebar without obscuring the chat lane or toggle");
            var narrowAxis = linuxRight ? MeasureSidebarIconAxis() : default;
            window.Width = 1260;
            Pump(150);
            Near(Width(), resizedWidth, "widening restores intent without resetting the saved width");

            Require(workspace.ActiveThread?.ThreadId == thread.ThreadId && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "native sidebar layout gestures neither switch nor send the test conversation");

            if (linuxRight)
                Require(Math.Abs(wideAxis.Toggle - wideAxis.Settings) <= .1 &&
                    Math.Abs(narrowAxis.Toggle - narrowAxis.Settings) <= .1,
                    $"native Linux sidebar icon axis red: actual toggle and Settings symbols share a center X at 1260 and 960 DIPs; " +
                    $"wide {wideAxis.Toggle:F2}/{wideAxis.Settings:F2}, narrow {narrowAxis.Toggle:F2}/{narrowAxis.Settings:F2}");

            (double Toggle, double Settings) MeasureSidebarIconAxis()
            {
                var settings = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.ToggleSettingsCommand));
                var toggleSymbol = toggle.GetVisualDescendants().OfType<SymbolIcon>()
                    .Single(icon => icon.IconKey == "SidebarIcon");
                var settingsSymbol = settings.GetVisualDescendants().OfType<SymbolIcon>()
                    .Single(icon => icon.IconKey == "WorkspaceSettingsIcon");
                Require(toggleSymbol.IsEffectivelyVisible && settingsSymbol.IsEffectivelyVisible &&
                    toggleSymbol.Bounds is { Width: > 0, Height: > 0 } && settingsSymbol.Bounds is { Width: > 0, Height: > 0 },
                    "both actual Linux toolbar and footer symbols are laid out and visible before measuring");
                return (Center(toggleSymbol, window).X, Center(settingsSymbol, window).X);
            }
        }
        finally { window.Close(); }
    }
}
