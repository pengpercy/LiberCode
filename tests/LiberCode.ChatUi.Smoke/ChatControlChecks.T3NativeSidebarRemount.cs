using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeSidebarRemount()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("sidebar-remount-fixture", "Fixture", "Sidebar remount", Selection);
        var scope = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        MainWindow? active = null;
        try
        {
            Bind(scope, expected: true);
            Toggle(scope, expected: false);
            Bind(scope, expected: false);

            // The state is owned by this in-memory view model. It is not a
            // browser preference and does not appear in a fresh workspace.
            var separate = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
            Bind(separate, expected: true);
            Bind(scope, expected: false);
            Toggle(scope, expected: true);
            Bind(scope, expected: true);
            Require(engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "remounting and toggling the sidebar does not submit a turn");
        }
        finally { Unmount(); }

        void Bind(MainWindowViewModel workspace, bool expected)
        {
            Unmount();
            active = new MainWindow { Width = 1280, Height = 800, DataContext = workspace };
            active.Show();
            Pump(220);
            Verify(workspace, expected);
        }

        void Toggle(MainWindowViewModel workspace, bool expected)
        {
            var window = active!;
            var toolbar = window.FindControl<Grid>("LeadingToolbar")!;
            var trigger = toolbar.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, workspace.ToggleSidebarCommand));
            Require(trigger.IsEffectivelyVisible, "sidebar toggle remains reachable in either state");
            Click(window, trigger, settleMs: 280);
            Verify(workspace, expected);
        }

        void Verify(MainWindowViewModel workspace, bool expected)
        {
            var window = active!;
            var pane = window.FindControl<Grid>("PaneGrid")!;
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            Require(workspace.IsSidebarOpen == expected && sidebar.IsEffectivelyVisible == expected &&
                    (pane.ColumnDefinitions[0].Width.Value > 0) == expected,
                $"remounted native shell should display in-memory sidebar state: {expected}");
        }

        void Unmount()
        {
            if (active is not { } window) return;
            window.DataContext = null;
            window.Close();
            active = null;
        }
    }
}
