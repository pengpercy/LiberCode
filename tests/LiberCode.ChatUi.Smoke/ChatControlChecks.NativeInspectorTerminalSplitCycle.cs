using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorTerminalSplitCycle()
    {
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-inert-inspector-cycle";
        const string draft = "Leave this owned draft unchanged";
        const string firstText = "Primary inert output";
        const string secondText = "SECOND-ROW";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("owned").FullName;
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("project.location:" + project, root);
        var owner = store.CreateThread(project, "Fixture", "Inert inspector terminal owner", Selection);
        store.WriteComposerDraft(owner.ThreadId, draft);
        using var first = new TerminalTab("inert-inspector-first", "First exact inert terminal", firstText);
        using var second = new TerminalTab("inert-inspector-second", "Second exact inert terminal", secondText);
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        if (!vm.Projects.Any(p => p.Id == project))
            vm.Projects.Add(new ProjectOption(project, "Inert exact owner", "Local", root));
        vm.ActiveThread = owner;
        var route = new ProjectActionRoute(project, owner.ThreadId, root, null);
        var actual = ((ProjectActionRoute Route, long Visit))typeof(MainWindowViewModel)
            .GetMethod("CaptureInspectorTerminalFocusOwner", hidden)!.Invoke(vm, null)!;
        Require(actual.Route == route && vm.Projects.Single(p => p.Id == project).Location == root,
            "the mounted fixture uses the actual VM's exact registered local ownership constructor");
        var routeProperty = typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!;
        routeProperty.SetValue(first, route);
        routeProperty.SetValue(second, route);
        vm.Terminals.Add(first);
        vm.Terminals.Add(second);
        vm.ActiveTerminal = first;
        vm.SecondaryTerminal = second;
        vm.IsTerminalSplitHorizontal = true;
        vm.IsTerminalSplitVertical = false;
        vm.IsRightPanelOpen = true;
        vm.IsTerminalOpen = true;
        vm.ActiveRightPanelTab = "Terminal";
        var primarySelected = first.IsSelected;
        var secondarySelected = second.IsSelected;

        var window = new MainWindow { Width = 1370, Height = 820, DataContext = vm };
        try
        {
            window.Show(); window.Activate();
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var panel = inspector.FindControl<TerminalDrawer>("InspectorTerminalView")!;
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            Pump(180);
            Console.WriteLine($"Native inspector diagnostic: active={window.IsActive}, owner={vm.ActiveThread?.ThreadId == owner.ThreadId}, tab={vm.ActiveRightPanelTab}, right={vm.IsRightPanelOpen}, terminal={vm.IsTerminalOpen}, panel={panel.IsEffectivelyVisible}, panes={(Pane(panel, first) is not null, Pane(panel, second) is not null)}, split={vm.IsTerminalSplitHorizontalView}, tabs={vm.Terminals.Count}, selected={(first.IsSelected, second.IsSelected)}/{(primarySelected, secondarySelected)}, text1={Row(first)}, text2={Row(second)}, backends={(BackendAbsent(first), BackendAbsent(second))}, draft={reader.ReadComposerDraft(owner.ThreadId) == draft}, queue={reader.ReadComposerQueue().Count}.");
            WaitFor(() => window.IsActive && panel.IsEffectivelyVisible && Pane(panel, first) is not null &&
                Pane(panel, second) is not null &&
                vm.ActiveThread?.ThreadId == owner.ThreadId && NoTransportOrMutation(),
                "two owned inert terminal split seats are visibly mounted in the actual main-window inspector");
            var primary = Pane(panel, first)!;
            var secondary = Pane(panel, second)!;
            MouseFocus(primary);
            Require(SoleFocused(primary, panel) && !AnyFocused(drawer) && NoTransportOrMutation(),
                "only the exact physical primary inspector canvas owns focus; ordinary drawer identity is unchanged");
            Console.WriteLine("Native inspector split cycle preflight: actual main-window inspector has two exact owned inert canvases and physical primary focus.");

            Press(next: true);
            Require(SoleFocused(secondary, panel),
                "W1212 red: physical Ctrl+Alt+right bracket must cycle focus only to the other exact native inspector split");
            Require(NoTransportOrMutation() && !AnyFocused(drawer), "the first focus cycle never selects, launches, writes or changes the underlying terminals");
            Down(next: true);
            Pump(75);
            Require(SoleFocused(primary, panel), "a fresh physical press advances again");
            Down(next: true);
            Pump(75);
            Require(SoleFocused(primary, panel), "a held raw auto-repeat does not move focus again");
            Up(next: true);
            Press(next: false);
            Require(SoleFocused(secondary, panel), "the previous physical chord wraps to the other ordinary split");
            Press(next: false);
            Require(SoleFocused(primary, panel), "releasing previous allows fresh reverse traversal");

            routeProperty.SetValue(second, route with { ThreadId = "separate-owner-without-a-route" });
            Press(next: true);
            Require(SoleFocused(primary, panel) && !AnyFocused(drawer) && BackendAbsent(first) && BackendAbsent(second),
                "a physically mounted but foreign owned second seat cannot take focus");
            routeProperty.SetValue(second, route);
            Press(next: true);
            Require(SoleFocused(secondary, panel) && NoTransportOrMutation(),
                "restoring exact local metadata allows only the original seat to regain focus");

            vm.ActiveRightPanelTab = "Files";
            WaitFor(() => !panel.IsEffectivelyVisible && Pane(drawer, first) is not null && Pane(drawer, second) is not null,
                "switching to Files reveals the actual ordinary bottom split and hides the terminal inspector");
            var bottomPrimary = Pane(drawer, first)!;
            MouseFocus(bottomPrimary);
            Press(next: true);
            Require(SoleFocused(bottomPrimary, drawer) && !AnyFocused(panel) && NoTransportOrMutation(),
                "the same physical chord on an ordinary bottom canvas cannot run inspector focus traversal");
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            Require(editor.Focus() || editor.IsFocused, "the real unrelated composer can receive keyboard focus");
            Press(next: false);
            Require(editor.IsFocused && editor.Text == draft && NoTransportOrMutation(),
                "the unrelated composer retains its focus and exact draft outside the inspector route");
            Console.WriteLine("Native inspector split cycle accepted: physical next/previous/wrap, held repeat once, foreign owner and other panes unchanged; no shell or input.");

            bool NoTransportOrMutation() => vm.Terminals.SequenceEqual([first, second]) &&
                ReferenceEquals(vm.ActiveTerminal, first) && ReferenceEquals(vm.SecondaryTerminal, second) &&
                first.IsSelected == primarySelected && second.IsSelected == secondarySelected &&
                routeProperty.GetValue(first) is ProjectActionRoute a && a == route &&
                routeProperty.GetValue(second) is ProjectActionRoute b && b == route &&
                BackendAbsent(first) && BackendAbsent(second) &&
                Row(first) == firstText && Row(second) == secondText &&
                reader.ReadComposerDraft(owner.ThreadId) == draft && reader.ReadComposerQueue().Count == 0 &&
                reader.GetThread(owner.ThreadId)?.Turns.Count == 0;

            void MouseFocus(TerminalCanvas canvas)
            {
                var point = Center(canvas, window);
                Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, canvas) || canvas.IsVisualAncestorOf(hit)),
                    "the real terminal canvas physically owns the focus click");
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump(100);
            }

            void Press(bool next)
            {
                Down(next);
                Up(next);
                Pump(90);
            }

            void Down(bool next) => window.KeyPress(Logical(next), RawInputModifiers.Control | RawInputModifiers.Alt,
                Physical(next), null);
            void Up(bool next) => window.KeyRelease(Logical(next), RawInputModifiers.Control | RawInputModifiers.Alt,
                Physical(next), null);
            static PhysicalKey Physical(bool next) => next ? PhysicalKey.BracketRight : PhysicalKey.BracketLeft;
            static Key Logical(bool next) => Enum.TryParse<Key>(next ? "OemCloseBrackets" : "OemOpenBrackets", out var key)
                ? key : Key.None;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }

        static TerminalCanvas? Pane(TerminalDrawer drawer, TerminalTab tab) => drawer.GetVisualDescendants()
            .OfType<TerminalCanvas>().SingleOrDefault(canvas => canvas.IsEffectivelyVisible && canvas.IsEffectivelyEnabled &&
                canvas.Bounds.Width > 0 && canvas.Bounds.Height > 0 && ReferenceEquals(canvas.Session, tab));
        static bool SoleFocused(TerminalCanvas canvas, TerminalDrawer drawer) => canvas.IsFocused &&
            drawer.GetVisualDescendants().OfType<TerminalCanvas>().Count(other => other.IsFocused) == 1;
        static bool AnyFocused(TerminalDrawer drawer) => drawer.GetVisualDescendants().OfType<TerminalCanvas>().Any(x => x.IsFocused);
        bool BackendAbsent(TerminalTab tab) => typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab) is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null;
        static string Row(TerminalTab tab) => new string(tab.ScreenBuffer.GetSnapshot(0).Lines[0]
            .Select(cell => cell.Char == '\0' ? ' ' : cell.Char).ToArray()).TrimEnd(' ');
    }
}
