using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen terminalFocus.test.ts:95. Both actual close operations target
    // the same mounted, registered local terminal's inspector, not the drawer.
    internal static void NativePanelTerminalFocusFrozen95()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-panel-terminal-focus-frozen";
        const string draft = "Leave the local draft intact.";
        const string terminalText = "Owned inert focus terminal";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("owned").FullName;
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("project.location:" + project, root);
        var owner = store.CreateThread(project, "Fixture", "Panel focus owner", Selection);
        store.WriteComposerDraft(owner.ThreadId, draft);
        using var terminal = new TerminalTab("panel-focus-frozen-a", "Exact inert terminal a", terminalText);
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        if (!vm.Projects.Any(p => p.Id == project))
            vm.Projects.Add(new ProjectOption(project, "Exact local owner", "Local", root));
        vm.ActiveThread = owner;
        var route = new ProjectActionRoute(project, owner.ThreadId, root, null);
        var actual = ((ProjectActionRoute Route, long Visit))typeof(MainWindowViewModel)
            .GetMethod("CaptureInspectorTerminalFocusOwner", hidden)!.Invoke(vm, null)!;
        Require(actual.Route == route && vm.Projects.Single(p => p.Id == project).Location == root,
            "actual VM creates exact registered local focus route and visit");
        var routeProperty = typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!;
        routeProperty.SetValue(terminal, route);
        typeof(TerminalTab).GetProperty("KeepCompletedInspectorTranscript", hidden)!.SetValue(terminal, true);
        vm.Terminals.Add(terminal);
        vm.ActiveTerminal = terminal;
        vm.IsRightPanelOpen = true;
        vm.ActiveRightPanelTab = "Terminal";
        vm.ActiveRightPanelTab = "Diff";
        var window = new MainWindow { Width = 1550, Height = 820, DataContext = vm };
        try
        {
            window.Show(); window.Activate();
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var pane = inspector.FindControl<TerminalDrawer>("InspectorTerminalView")!;
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var pending = typeof(RightPanelTabs).GetField("_pendingInspectorTerminalFocus", hidden)!;
            WaitFor(() => window.IsActive && vm.ActiveRightPanelTab == "Diff" &&
                vm.InspectorTabs.Select(tab => tab.Id).SequenceEqual(["Terminal", "Diff"]) &&
                editor.IsEffectivelyVisible && !pane.IsEffectivelyVisible && Unchanged(),
                "actual local main window owns exactly the two expected inspector surfaces and one inert terminal");

            // Frozen first vector: activate Terminal, then close inactive Diff.
            ClickChip("Terminal", MouseButton.Left);
            WaitFor(() => vm.ActiveRightPanelTab == "Terminal" && Pane() is { IsFocused: true } &&
                pending.GetValue(inspector) is null && Unchanged(),
                "explicit actual terminal chip uses the exact existing inert terminal and completes focus");
            var canvas = Pane()!;
            var focusCount = 0;
            canvas.GotFocus += (_, args) =>
            {
                if (ReferenceEquals(args.Source, canvas)) focusCount++;
            };
            MouseFocusEditor();
            Require(!canvas.IsFocused && focusCount == 0 && pending.GetValue(inspector) is null && Unchanged(),
                "a separate actual composer owns focus before the inactive close");
            Console.WriteLine("Native panel terminal close preflight: exact local registered inert terminal and two mounted tab owners, composer focused.");
            ClickChip("Diff", MouseButton.Middle);
            WaitFor(() => vm.InspectorTabs.Select(tab => tab.Id).SequenceEqual(["Terminal"]) &&
                vm.ActiveRightPanelTab == "Terminal" && ReferenceEquals(Pane(), canvas), "physical inactive close removes only Diff");
            Pump(180);
            Require(editor.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor) &&
                !canvas.IsFocused && focusCount == 0 && pending.GetValue(inspector) is null && Unchanged(),
                "inactive close cannot take terminal focus or alter the exact retained owner");
            Console.WriteLine("Native panel terminal close vector: inactive Diff close leaves terminal focus count zero.");

            // Frozen second vector reopens Diff as the active surface, then
            // physically closes it. No new terminal open operation occurs.
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => vm.ActiveRightPanelTab == "Diff" &&
                vm.InspectorTabs.Select(tab => tab.Id).SequenceEqual(["Terminal", "Diff"]) &&
                !pane.IsEffectivelyVisible && Unchanged(), "ordinary reopened Diff is the active surface");
            MouseFocusEditor();
            Require(focusCount == 0 && pending.GetValue(inspector) is null,
                "reopening Diff does not count as terminal focus");
            ClickChip("Diff", MouseButton.Middle);
            WaitFor(() => vm.ActiveRightPanelTab == "Terminal" &&
                vm.InspectorTabs.Select(tab => tab.Id).SequenceEqual(["Terminal"]) &&
                ReferenceEquals(Pane(), canvas) && canvas.IsFocused && focusCount == 1 &&
                pending.GetValue(inspector) is null && Unchanged(),
                "physical active close returns to the same mounted terminal and focuses it once");
            Pump(180);
            Require(focusCount == 1 && ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas) &&
                drawer.GetVisualDescendants().OfType<TerminalCanvas>().All(other => !other.IsFocused) && Unchanged(),
                "active close has precisely one observed native focus admission to the original inspector");
            MouseFocusEditor();
            Pump(220);
            Require(focusCount == 1 && editor.IsFocused && !canvas.IsFocused && pending.GetValue(inspector) is null &&
                Unchanged(), "later layout and user input cannot replay the consumed terminal-focus request");
            Console.WriteLine("Native panel terminal close vector: active Diff close returns to the same mounted terminal exactly once; later editor focus remains.");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            Require(reopened.ReadComposerDraft(owner.ThreadId) == draft &&
                reopened.GetThread(owner.ThreadId)?.Turns.Count == 0 && reopened.ReadComposerQueue().Count == 0 &&
                Unchanged(), "a new durable reader confirms unchanged draft/turn/queue with original inert terminal");
            Console.WriteLine("Native panel terminal close accepted: both frozen inactive/active close focus vectors with exact terminal identity, unchanged draft and no transport/session creation.");

            TerminalCanvas? Pane() => pane.GetVisualDescendants().OfType<TerminalCanvas>().SingleOrDefault(candidate =>
                candidate.IsEffectivelyVisible && candidate.IsEffectivelyEnabled && candidate.Bounds.Width > 0 &&
                candidate.Bounds.Height > 0 && ReferenceEquals(candidate.Session, terminal));

            bool Unchanged() => vm.ActiveThread?.ThreadId == owner.ThreadId &&
                ((ProjectActionRoute Route, long Visit))typeof(MainWindowViewModel)
                    .GetMethod("CaptureInspectorTerminalFocusOwner", hidden)!.Invoke(vm, null)! == actual &&
                vm.Terminals.Count == 1 && ReferenceEquals(vm.Terminals[0], terminal) &&
                ReferenceEquals(vm.ActiveTerminal, terminal) && vm.SecondaryTerminal is null &&
                routeProperty.GetValue(terminal) is ProjectActionRoute current && current == route &&
                typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(terminal) is null &&
                typeof(TerminalTab).GetField("_session", hidden)!.GetValue(terminal) is null &&
                new string(terminal.ScreenBuffer.GetSnapshot(0).Lines[0]
                    .Select(cell => cell.Char == '\0' ? ' ' : cell.Char).ToArray()).TrimEnd(' ') == terminalText &&
                vm.ComposerText == draft && reader.ReadComposerDraft(owner.ThreadId) == draft &&
                reader.GetThread(owner.ThreadId)?.Turns.Count == 0 && reader.ReadComposerQueue().Count == 0;

            void MouseFocusEditor()
            {
                var point = Center(editor, window);
                Require(window.InputHitTest(point) is Visual hit && (hit == editor || editor.IsVisualAncestorOf(hit)),
                    "actual mounted composer owns physical focus point");
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                WaitFor(() => editor.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor) &&
                    editor.Text == draft && Unchanged(), "actual composer takes exact independent focus");
            }

            void ClickChip(string id, MouseButton mouse)
            {
                Border? chip = null;
                TextBlock? label = null;
                Point point = default;
                WaitFor(() =>
                {
                    chip = window.GetVisualDescendants().OfType<Border>().SingleOrDefault(candidate =>
                        candidate.Classes.Contains("inspectorTabChip") && candidate.IsEffectivelyVisible &&
                        candidate.DataContext is InspectorTab tab && tab.Id == id &&
                        vm.InspectorTabs.Any(current => ReferenceEquals(current, tab)));
                    label = chip?.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text => text.Classes.Contains("tabLabel"));
                    if (chip is null || label is not { IsEffectivelyVisible: true } ||
                        label.Bounds.Width <= 0 || label.Bounds.Height <= 0) return false;
                    chip.BringIntoView();
                    point = Center(label, window);
                    return OwnsChipHit(chip, point);
                }, "actual current inspector tab label owns physical close/select point");
                window.MouseMove(point);
                Pump(55);
                Require(chip!.DataContext is InspectorTab tab && vm.InspectorTabs.Any(current => ReferenceEquals(current, tab)) &&
                    OwnsChipHit(chip!, point),
                    "same actual current non-button label still owns the pointer hit");
                window.MouseDown(point, mouse); window.MouseUp(point, mouse); Pump(90);
            }

            bool OwnsChipHit(Border chip, Point point) => window.InputHitTest(point) is Visual hit &&
                (ReferenceEquals(hit, chip) || chip.IsVisualAncestorOf(hit)) &&
                hit is not Button && !hit.GetVisualAncestors().OfType<Button>().Any();
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
    }
}
