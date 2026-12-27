using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen cycleThreadTerminal.test.ts:20: the two currently presented
    // ordinary native drawer split panes, not T3's independent tab topology.
    internal static void NativeDrawerSplitCycle()
    {
        Require(OperatingSystem.IsLinux(), "Linux local terminal split cycle");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-drawer-split-cycle", draft = "Independent saved draft";
        const RawInputModifiers chord = RawInputModifiers.Control | RawInputModifiers.Alt;
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout").FullName;
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.sqlite"));
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("project.location:" + project, root);
        var owner = store.CreateThread(project, "Fixture", "Local native split", Selection);
        store.WriteComposerDraft(owner.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { IsRightPanelOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        vm.ActiveThread = owner;
        var route = new ProjectActionRoute(project, owner.ThreadId, root, null);
        var current = ((ProjectActionRoute Route, long Visit))typeof(MainWindowViewModel)
            .GetMethod("CaptureInspectorTerminalFocusOwner", hidden)!.Invoke(vm, null)!;
        Require(current.Route == route, "exact registered ordinary local owner");
        using var first = new TerminalTab("drawer-cycle-a", "First", "First inert output");
        using var second = new TerminalTab("drawer-cycle-c", "Split", "Second inert output");
        using var foreign = new TerminalTab("drawer-cycle-foreign", "Foreign", "Foreign inert output");
        var routeProperty = typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!;
        routeProperty.SetValue(first, route); routeProperty.SetValue(second, route);
        routeProperty.SetValue(foreign, route with { ThreadId = "foreign-owner" });
        foreach (var tab in new[] { first, second, foreign }) vm.Terminals.Add(tab);
        vm.ActiveTerminal = first; vm.SecondaryTerminal = second;
        vm.IsTerminalSplitHorizontal = true; vm.IsTerminalSplitVertical = false;
        vm.IsTerminalOpen = true;
        var firstSelected = first.IsSelected; var secondSelected = second.IsSelected;
        using var firstSink = new PasteFrameRecorder(); using var secondSink = new PasteFrameRecorder();
        using var firstSession = Attach(first, firstSink); using var secondSession = Attach(second, secondSink);
        var window = new MainWindow { Width = 1370, Height = 850, DataContext = vm };
        try
        {
            window.Show(); window.Activate();
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!.FindControl<TerminalDrawer>("InspectorTerminalView")!;
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var primary = Focus(first);
            var secondary = Pane(second) ?? throw new InvalidOperationException("Missing exact mounted secondary");
            Require(Owns(primary) && !inspector.IsEffectivelyVisible && Durable() && firstSink.Frames.IsEmpty && secondSink.Frames.IsEmpty,
                "actual bottom split owns two ordinary inert endpoints and physical first focus");

            // Prove an ordinary terminal key is actually wired to the inert
            // endpoint before asking the default pane chord to consume input.
            window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            WaitFor(() => firstSink.Frames.Count == 1, "actual ordinary Ctrl+A delivered once to first endpoint");
            Require(Frames() && Owns(primary) && Durable(), "ordinary terminal input does not change its ownership or durable draft");
            var observed = 0;
            void Observe(object? sender, KeyEventArgs args)
            {
                if (ReferenceEquals(args.Source, primary) && args.PhysicalKey == PhysicalKey.BracketRight &&
                    args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt)) observed++;
            }
            window.AddHandler(InputElement.KeyDownEvent, Observe, RoutingStrategies.Tunnel, handledEventsToo: true);
            try { Press(next: true); }
            finally { window.RemoveHandler(InputElement.KeyDownEvent, Observe); }
            Require(observed > 0 && Durable(), "physical default chord originated on exact registered first bottom canvas");
            Console.WriteLine("Native drawer split cycle preflight: actual ordinary Ctrl+A delivered once, exact registered bottom pair and physical bracket route, unchanged draft.");
            Require(Owns(secondary) && Frames(),
                "native drawer split cycle red: physical Ctrl+Alt+right bracket must focus the exact other bottom split pane without terminal input");

            Down(next: true); Pump(75);
            Require(Owns(primary) && Frames(), "fresh next wraps to the original bottom pane");
            Down(next: true); Pump(75);
            Require(Owns(primary) && Frames(), "held repeat must not cycle again");
            Up(next: true); Press(next: false);
            Require(Owns(secondary) && Frames(), "previous wraps in reverse display order");
            Press(next: false);
            Require(Owns(primary) && Frames(), "fresh reverse wraps back to original pane");

            routeProperty.SetValue(second, route with { ThreadId = "different-thread-same-checkout" });
            try
            {
                Require(Owns(primary) && ReferenceEquals(Pane(second), secondary), "actual foreign target is still visibly mounted");
                Press(next: true);
                Require(Owns(primary) && Frames(), "same-checkout foreign target cannot acquire focus");
            }
            finally { routeProperty.SetValue(second, route); }
            var ownedProject = vm.Projects.Single(p => p.Id == project);
            var original = ownedProject.Configuration;
            ownedProject.Configuration = original with
            {
                Actions = [new ProjectAction("duplicate-a", "A", "", Shortcut: "Ctrl+Alt+" + Logical(true)),
                    new ProjectAction("duplicate-b", "B", "", Shortcut: "Ctrl+Alt+" + Logical(true))]
            };
            try
            {
                var witnessed = false;
                void ObserveClaim(object? sender, KeyEventArgs args)
                {
                    if (ReferenceEquals(args.Source, primary) && args.PhysicalKey == PhysicalKey.BracketRight &&
                        args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt))
                        witnessed |= !(bool)typeof(MainWindowViewModel).GetMethod("IsLocalShortcutUnclaimed", hidden)!.Invoke(vm, [args])!;
                }
                window.AddHandler(InputElement.KeyDownEvent, ObserveClaim, RoutingStrategies.Tunnel, handledEventsToo: true);
                try { Press(next: true); }
                finally { window.RemoveHandler(InputElement.KeyDownEvent, ObserveClaim); }
                Require(witnessed && Owns(primary) && Frames(), "an actual colliding project shortcut retains refusal without launching or moving focus");
            }
            finally { ownedProject.Configuration = original; }
            window.KeyPress(Key.ImeProcessed, chord, PhysicalKey.BracketRight, null);
            window.KeyRelease(Key.ImeProcessed, chord, PhysicalKey.BracketRight, null); Pump(75);
            Require(Owns(primary) && Frames(), "IME-processed bracket cannot acquire the ordinary app shortcut");

            vm.IsTerminalSplitHorizontal = false; vm.IsTerminalSplitVertical = true;
            primary = Focus(first);
            secondary = Pane(second) ?? throw new InvalidOperationException("Missing exact vertical secondary");
            Press(next: true);
            Require(Owns(secondary) && Frames() && Durable(), "vertical split next focuses the exact bottom secondary without changing tab identity");
            Press(next: false);
            Require(Owns(primary) && Frames() && Durable(), "vertical reverse focuses only the original bottom primary");
            Console.WriteLine("Native drawer split cycle vectors: physical horizontal/vertical next, previous, wrap, held repeat and foreign/collision/IME refusals.");

            Require(editor.Focus(), "unrelated actual composer takes focus");
            vm.IsTerminalOpen = false;
            WaitFor(() => !drawer.IsEffectivelyVisible || Pane(first) is null ||
                window.FindControl<Border>("TerminalPane")!.Bounds.Height <= 0,
                "actual ordinary drawer is clipped/hidden");
            Press(next: true);
            Require(editor.IsFocused && editor.Text == draft && Frames() && Durable(),
                "hidden bottom drawer and unrelated editor must not acquire or defer terminal cycle focus");
            vm.IsTerminalOpen = true;
            primary = Focus(first);
            secondary = Pane(second) ?? throw new InvalidOperationException("Missing exact reopened secondary");
            Press(next: true);
            Require(Owns(secondary) && Frames() && Durable() && !inspector.IsEffectivelyVisible,
                "fresh actual reopened same split cycles once, no session replacement or delayed foreign focus");
            Console.WriteLine("Native drawer split cycle accepted: exact bottom split focus, silent inert endpoints, both orientations, hidden/editor/owner/shortcut refusals and original durable state.");

            TerminalCanvas? Pane(TerminalTab tab) => drawer.GetVisualDescendants().OfType<TerminalCanvas>()
                .SingleOrDefault(canvas => canvas.IsEffectivelyVisible && canvas.IsEffectivelyEnabled &&
                    canvas.Bounds.Width > 0 && canvas.Bounds.Height > 0 && ReferenceEquals(canvas.Session, tab));
            TerminalCanvas Focus(TerminalTab tab)
            {
                WaitFor(() => window.IsActive && vm.IsTerminalOpen && Pane(tab) is not null &&
                    window.FindControl<Border>("TerminalPane")!.Bounds.Height > 0, "registered bottom pane mounts at visible size");
                var canvas = Pane(tab)!;
                var point = Center(canvas, window);
                WaitFor(() => window.InputHitTest(point = Center(canvas, window)) is Visual hit &&
                    (ReferenceEquals(hit, canvas) || canvas.IsVisualAncestorOf(hit)), "actual bottom canvas physically owns pointer hit");
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                Pump(90);
                Require(Owns(canvas), "physical focus belongs only to exact mounted bottom pane");
                return canvas;
            }
            bool Owns(TerminalCanvas canvas) => window.IsActive && canvas.IsFocused && canvas.IsEffectivelyVisible &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas) &&
                drawer.GetVisualDescendants().OfType<TerminalCanvas>().Count(pane => pane.IsFocused) == 1 &&
                !inspector.GetVisualDescendants().OfType<TerminalCanvas>().Any(pane => pane.IsFocused);
            bool Durable() => vm.Terminals.SequenceEqual([first, second, foreign]) &&
                ReferenceEquals(vm.ActiveTerminal, first) && ReferenceEquals(vm.SecondaryTerminal, second) &&
                first.IsSelected == firstSelected && second.IsSelected == secondSelected &&
                Equals(routeProperty.GetValue(first), route) && Equals(routeProperty.GetValue(second), route) &&
                Equals(routeProperty.GetValue(foreign), route with { ThreadId = "foreign-owner" }) &&
                first.WorkingDirectory is null && second.WorkingDirectory is null && foreign.WorkingDirectory is null &&
                first.RemoteHost is null && second.RemoteHost is null && foreign.RemoteHost is null &&
                typeof(TerminalTab).GetField("_session", hidden)!.GetValue(first) is null &&
                typeof(TerminalTab).GetField("_session", hidden)!.GetValue(second) is null &&
                typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(first) is Task<InteractivePtySession> a &&
                a.IsCompletedSuccessfully && ReferenceEquals(a.Result, firstSession) &&
                typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(second) is Task<InteractivePtySession> b &&
                b.IsCompletedSuccessfully && ReferenceEquals(b.Result, secondSession) &&
                typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(foreign) is null &&
                Row(first) == "First inert output" && Row(second) == "Second inert output" && Row(foreign) == "Foreign inert output" &&
                reader.ReadComposerDraft(owner.ThreadId) == draft && reader.ReadComposerQueue().Count == 0 &&
                reader.GetThread(owner.ThreadId)?.Turns.Count == 0;
            bool Frames() => firstSink.Frames.ToArray() is [var only] && only.SequenceEqual(new byte[] { 1 }) && secondSink.Frames.IsEmpty;
            void Press(bool next) { Down(next); Up(next); Pump(90); }
            void Down(bool next) => window.KeyPress(Logical(next), chord, Physical(next), null);
            void Up(bool next) => window.KeyRelease(Logical(next), chord, Physical(next), null);
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
        static Key Logical(bool next) => Enum.TryParse<Key>(next ? "OemCloseBrackets" : "OemOpenBrackets", out var key) ? key : Key.None;
        static PhysicalKey Physical(bool next) => next ? PhysicalKey.BracketRight : PhysicalKey.BracketLeft;
        static string Row(TerminalTab tab) => new string(tab.ScreenBuffer.GetSnapshot(0).Lines[0]
            .Select(cell => cell.Char == '\0' ? ' ' : cell.Char).ToArray()).TrimEnd(' ');
        static InteractivePtySession Attach(TerminalTab tab, PasteFrameRecorder recorder)
        {
            // Same explicitly inert constructor as NativeTerminalNormalNavigation.
            // No external process/transport is started; writes enter this recorder only.
            var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
                "offline-fixture", "/fixture", registered: true)!;
            var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
                [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
            var session = (InteractivePtySession)ctor.Invoke([tab.Id, plan, recorder, Array.Empty<byte>(), tab.ScreenBuffer]);
            typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));
            return session;
        }
    }
}
