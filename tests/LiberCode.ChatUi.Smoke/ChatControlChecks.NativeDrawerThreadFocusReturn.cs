using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDrawerThreadFocusReturn()
    {
        var store = new InMemoryOrchestrationEngine();
        var a = store.CreateThread("drawer-focus-return", "Fixture", "Terminal visit", Selection);
        var b = store.CreateThread(a.ProjectId, "Fixture", "Composer visit", Selection);
        using var tab = new TerminalTab("inert-drawer-return", "Display only", "");
        var vm = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = a, ActiveTerminal = tab, IsTerminalOpen = true
        };
        var window = new MainWindow { Width = 1200, Height = 760, DataContext = vm };
        window.Show();
        try
        {
            Pump(220);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var search = sidebar.FindControl<TextBox>("ThreadSearchField")!;
            var composer = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(row =>
                row.IsEffectivelyVisible && row.Classes.Contains("threadRow") &&
                row.DataContext is ThreadRow item && item.Thread.ThreadId == id);
            void Go(string id)
            {
                Click(window, Row(id), settleMs: 280);
                Require(vm.ActiveThread?.ThreadId == id, "the native sidebar actually selects the fixture conversation");
            }

            Require(canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, tab) && canvas.Focus() && canvas.IsFocused,
                "A starts with the real visible display-only drawer focused");
            Go(b.ThreadId);
            Require(!canvas.IsFocused && composer.Focus() && composer.IsFocused,
                "B does not inherit A's focus, and its actual editor accepts focus");
            Go(a.ThreadId);
            Require(canvas.IsEffectivelyVisible && canvas.IsFocused && ReferenceEquals(canvas.Session, tab),
                "returning through the actual sidebar restores A's visible drawer focus");

            Go(b.ThreadId);
            vm.SelectThreadCommand.Execute(a);
            Require(vm.ActiveThread?.ThreadId == a.ThreadId && search.Focus() && search.IsFocused,
                "a deliberate newer focus arrives after navigation but before restoration");
            Pump(120);
            Require(search.IsFocused && !canvas.IsFocused, "restoration cannot steal a newer user focus");

            Go(b.ThreadId);
            vm.SelectThreadCommand.Execute(a);
            vm.SelectThreadCommand.Execute(b);
            Require(vm.ActiveThread?.ThreadId == b.ThreadId, "a second route wins before the first callback");
            Pump(120);
            Require(!canvas.IsFocused, "the cancelled return cannot steal focus in another thread");

            vm.IsTerminalOpen = false;
            Pump(200);
            Go(a.ThreadId);
            Require(!vm.IsTerminalOpen && !canvas.IsFocused && vm.Terminals.Count == 0 &&
                    ReferenceEquals(vm.ActiveTerminal, tab) && tab.WorkingDirectory is null,
                "return never reopens a hidden drawer or creates a real terminal");
        }
        finally { window.Close(); }
        NativeInspectorTerminalFocusReturn();
    }

    private static void NativeInspectorTerminalFocusReturn()
    {
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-inert-inspector-return";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("owned").FullName;
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("project.location:" + project, root);
        var a = store.CreateThread(project, "Fixture", "A terminal visit", Selection);
        var b = store.CreateThread(project, "Fixture", "B composer visit", Selection);
        const string draftA = "Unchanged A draft";
        const string draftB = "Unchanged B draft";
        store.WriteComposerDraft(a.ThreadId, draftA);
        store.WriteComposerDraft(b.ThreadId, draftB);
        using var terminalA = new TerminalTab("inert-return-a", "A local terminal", "one");
        using var terminalB = new TerminalTab("inert-return-b", "B local terminal", "two");
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        if (!vm.Projects.Any(p => p.Id == project))
            vm.Projects.Add(new ProjectOption(project, "Owned visit", "Local", root));
        var routeProperty = typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!;
        routeProperty.SetValue(terminalA, new ProjectActionRoute(project, a.ThreadId, root, null));
        routeProperty.SetValue(terminalB, new ProjectActionRoute(project, b.ThreadId, root, null));
        vm.ActiveThread = a;
        vm.Terminals.Add(terminalA);
        vm.Terminals.Add(terminalB);
        vm.ActiveTerminal = terminalA;
        vm.IsRightPanelOpen = true;
        vm.IsTerminalOpen = true;
        vm.ActiveRightPanelTab = "Terminal";
        var window = new MainWindow { Width = 1370, Height = 820, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var search = sidebar.FindControl<TextBox>("ThreadSearchField")!;
            var composer = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var panel = inspector.FindControl<TerminalDrawer>("InspectorTerminalView")!;
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            Pump(220);
            var canvas = panel.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var drawerCanvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            bool Owns(ThreadRecord thread, TerminalTab exact) =>
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.IsRightPanelOpen && vm.IsTerminalOpen &&
                vm.ActiveRightPanelTab == "Terminal" && window.IsActive && panel.IsEffectivelyVisible &&
                canvas.IsEffectivelyVisible && drawerCanvas.IsEffectivelyVisible &&
                ReferenceEquals(panel.FindControl<TerminalCanvas>("PrimaryTerminalCanvas"), canvas) &&
                ReferenceEquals(canvas.Session, exact) && ReferenceEquals(vm.ActiveTerminal, exact) &&
                vm.Terminals.Count == 2 && terminalA.WorkingDirectory is null && terminalB.WorkingDirectory is null;
            void Go(ThreadRecord thread)
            {
                var row = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow item && item.Thread.ThreadId == thread.ThreadId);
                Click(window, row, settleMs: 270);
            }

            Require(Owns(a, terminalA) && canvas.Focus() && canvas.IsFocused && !drawerCanvas.IsFocused,
                "A starts on the exact inspector seat with both real surfaces visible and no backend");
            Go(b);
            Require(Owns(b, terminalB) && !canvas.IsFocused && composer.Focus() && composer.IsFocused,
                "the physical Sidebar visit binds B, does not inherit A focus, and accepts an explicit B editor focus");
            Go(a);
            Require(Owns(a, terminalA) && !drawerCanvas.IsFocused &&
                reader.ReadComposerDraft(a.ThreadId) == draftA && reader.ReadComposerDraft(b.ThreadId) == draftB &&
                reader.ReadComposerQueue().Count == 0,
                "real Sidebar return keeps the exact mounted seat and tab ownership and does not mutate drafts or queue");
            Console.WriteLine("Native inspector terminal return preflight: the real sidebar rebound the same visible panel A/B/A with two exact inert terminals and both surfaces open.");
            Require(canvas.IsFocused, "native inspector terminal return old red: Sidebar return failed to restore A's active inspector canvas");

            Go(b);
            vm.SelectThreadCommand.Execute(a);
            Require(vm.ActiveThread?.ThreadId == a.ThreadId && search.Focus() && search.IsFocused,
                "the sidebar search acquires a newer actual focus before the restoration callback");
            Pump(140);
            Require(search.IsFocused && !canvas.IsFocused && !drawerCanvas.IsFocused,
                "the original inspector target cannot steal a newer search focus");
            Go(b);
            vm.IsRightPanelOpen = false;
            Pump(160);
            Go(a);
            Require(!vm.IsRightPanelOpen && !canvas.IsFocused && !drawerCanvas.IsFocused &&
                reader.ReadComposerDraft(a.ThreadId) == draftA && reader.ReadComposerDraft(b.ThreadId) == draftB &&
                reader.ReadComposerQueue().Count == 0,
                "sidebar return does not reopen a hidden inspector, select the drawer, or mutate drafts");
            Console.WriteLine("Native inspector terminal return accepted: same owned inspector seat restored, newer search and hidden panel preserved.");
        }
        finally { window.Close(); }
    }
}
