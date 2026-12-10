using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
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
            window.Width = 1260;
            Pump(150);
            Near(Width(), resizedWidth, "widening restores intent without resetting the saved width");

            Require(workspace.ActiveThread?.ThreadId == thread.ThreadId && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "native sidebar layout gestures neither switch nor send the test conversation");
        }
        finally { window.Close(); }
    }
}
