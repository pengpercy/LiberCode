using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ThreadTerminalDrawer.browser.test.tsx:425 (a9f636bf6968a1ab).
    // Owned Linux-native default Ctrl+Shift+physical bracket navigation, not
    // browser preview-context keybindings or a real PTY/remote shell.
    internal static void NativeTerminalThreadNavigation()
    {
        if (!OperatingSystem.IsLinux()) throw new InvalidOperationException("This fixture is Linux-native only.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-terminal-thread-navigation";
        const RawInputModifiers chord = RawInputModifiers.Control | RawInputModifiers.Shift;
        var root = Directory.CreateTempSubdirectory("libercode-native-terminal-thread-navigation-");
        var path = Environment.GetEnvironmentVariable("PATH");
        TerminalTab[] terminals = [];
        try
        {
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
                new[] { "GH_TOKEN", "GITHUB_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }
                    .All(key => Environment.GetEnvironmentVariable(key) is null),
                "offline inert terminal fixture disables updates, Git transports and configured credentials");
            Environment.SetEnvironmentVariable("PATH", root.CreateSubdirectory("empty-path").FullName);
            var checkout = root.CreateSubdirectory("checkout").FullName;
            var db = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:" + project, checkout);
            store.WriteSetting("keybindings:thread.next", "ctrl+e");
            store.WriteSetting("keybindings:thread.previous", "ctrl+q");
            var owners = Enumerable.Range(1, 3).Select(i =>
                store.CreateThread(project, "Fixture", $"Owned terminal conversation {i}", Selection)).ToArray();
            var drafts = owners.ToDictionary(thread => thread.ThreadId, thread => "Unsent draft " + thread.Title);
            foreach (var (id, draft) in drafts) store.WriteComposerDraft(id, draft);
            store.WriteThreadUiStates(owners.Select((thread, index) =>
                new KeyValuePair<string, ThreadUiState>(thread.ThreadId,
                    new(false, false, false, null, true, 10 + index * 10, null, null))));

            var vm = new MainWindowViewModel(store)
            {
                IsSidebarOpen = true,
                IsRightPanelOpen = false,
                IsThreadDetailsOpen = false
            };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(vm.Providers.Count == 0, "no provider configured for the isolated fixture");
            var order = vm.VisibleRecentThreads.Select(row => row.Thread).ToArray();
            Require(order.Select(thread => thread.ThreadId).SequenceEqual(owners.Select(thread => thread.ThreadId)),
                "the actual visible active shelf contains exactly three top-level local conversation destinations in the seeded order");
            vm.ActiveThread = order[1];
            var routeProperty = typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!;
            var captureOwner = typeof(MainWindowViewModel).GetMethod("CaptureInspectorTerminalFocusOwner", hidden)!;
            var originalOwner = ((ProjectActionRoute Route, long Visit))captureOwner.Invoke(vm, null)!;
            Require(originalOwner.Route == new ProjectActionRoute(project, order[1].ThreadId, checkout, null),
                "real VM local checkout/thread route is exact before mounting any inert terminal");
            terminals = order.Select((thread, index) => new TerminalTab("inert-thread-" + index,
                $"Inert terminal {index}", $"TRANSCRIPT_{index}")).ToArray();
            for (var index = 0; index < terminals.Length; index++)
            {
                // A registered snapshot-style tab has no WorkingDirectory launch plan.
                routeProperty.SetValue(terminals[index], new ProjectActionRoute(project, order[index].ThreadId, checkout, null));
                vm.Terminals.Add(terminals[index]);
            }
            vm.ActiveTerminal = terminals[1];
            vm.IsTerminalOpen = true;
            var main = new MainWindow { Width = 1370, Height = 860, DataContext = vm };
            try
            {
                main.Show();
                main.Activate();
                var sidebar = main.FindControl<WorkspaceSidebar>("Sidebar")!;
                var drawer = main.FindControl<TerminalDrawer>("Terminal")!;
                var editor = main.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                var clipboard = main.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
                const string sentinel = "original clipboard fixture";
                var control = Focus(1);
                Require(Immutable() && sidebar.IsEffectivelyVisible && vm.IsTerminalOpen &&
                    ReferenceEquals(vm.ActiveTerminal, terminals[1]) && editor.Text == drafts[order[1].ThreadId],
                    "preflight: actual local drawer and exact registered middle-thread canvas are visibly mounted; drafts and all inert terminal outputs unchanged");

                // Frozen Shift+C remains a terminal route. Use real physical
                // drag selection and actual native clipboard rather than a fake backend.
                var cellWidth = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(control)!;
                var cellHeight = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(control)!;
                Point Cell(int column) => control.TranslatePoint(new Point(14 + (column + .5) * cellWidth, 10 + cellHeight / 2), main)!.Value;
                const string middleOutput = "TRANSCRIPT_1";
                var begin = Cell(0);
                var end = Cell(middleOutput.Length - 1);
                Require(main.InputHitTest(begin) is Visual beginHit && (ReferenceEquals(beginHit, control) || control.IsVisualAncestorOf(beginHit)) &&
                    main.InputHitTest(end) is Visual endHit && (ReferenceEquals(endHit, control) || control.IsVisualAncestorOf(endHit)),
                    "both endpoints physically hit the actual focused inert terminal canvas");
                main.MouseMove(begin);
                main.MouseDown(begin, MouseButton.Left);
                main.MouseMove(end, RawInputModifiers.LeftMouseButton);
                main.MouseUp(end, MouseButton.Left);
                Pump(80);
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                main.KeyPress(Key.C, chord, PhysicalKey.C, "C");
                main.KeyRelease(Key.C, chord, PhysicalKey.C, "C");
                WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == middleOutput,
                    "real Ctrl+Shift+C from the terminal still copies the exact selected text");
                Require(control.IsFocused && vm.ActiveThread?.ThreadId == order[1].ThreadId && Immutable(),
                    "terminal Ctrl+Shift+C does not route conversation navigation or dispatch");

                // Observe the actual physical event's routed source, symbol and
                // modifiers. This observer does not mark the event handled.
                var observed = 0;
                void Observe(object? sender, KeyEventArgs args)
                {
                    if (ReferenceEquals(args.Source, control) && args.PhysicalKey == PhysicalKey.BracketRight &&
                        args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) &&
                        args.KeySymbol == "}") observed++;
                }
                main.AddHandler(InputElement.KeyDownEvent, Observe, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
                try { Press(next: true); }
                finally { main.RemoveHandler(InputElement.KeyDownEvent, Observe); }
                Require(observed > 0, "preflight: native physical right bracket chord reached the actual focused terminal source");
                Console.WriteLine("native terminal thread navigation preflight: exact registered inert middle owner, actual Ctrl+Shift+C clipboard, physical Ctrl+Shift+BracketRight routed, no backend");
                WaitFor(() => vm.ActiveThread?.ThreadId == order[2].ThreadId,
                    "native terminal thread navigation red: focused owned terminal default Ctrl+Shift+BracketRight must navigate to the visible next conversation");

                // Navigation uses already-retained exact per-thread terminal tabs
                // and must not create a session. The reverse gesture starts in
                // the newly attached canvas, not a stale object from the old slot.
                var nextCanvas = Focus(2);
                Require(Immutable() && editor.Text == drafts[order[2].ThreadId],
                    "new exact selected conversation and its retained terminal are mounted without a backend");
                Press(next: true);
                Require(vm.ActiveThread?.ThreadId == order[2].ThreadId && nextCanvas.IsFocused && Immutable(),
                    "at the last visible thread there is no app navigation destination");
                Press(next: false);
                WaitFor(() => vm.ActiveThread?.ThreadId == order[1].ThreadId,
                    "focused retained next-thread canvas hands default left bracket back to previous conversation");
                control = Focus(1);

                // Existing configured composer-only Ctrl+E/Q must not become
                // terminal navigation. Browser custom conditions aren't emulated.
                PressKey(Key.E, RawInputModifiers.Control, PhysicalKey.E, "e");
                PressKey(Key.Q, RawInputModifiers.Control, PhysicalKey.Q, "q");
                PressKey(Key.R, RawInputModifiers.Control, PhysicalKey.R, "r");
                PressKey(Key.G, RawInputModifiers.Control, PhysicalKey.G, "g");
                PressKey(Key.ImeProcessed, chord, PhysicalKey.BracketRight, "}");
                PressKey(Logical(next: true), chord | RawInputModifiers.Alt, PhysicalKey.BracketRight, "}");
                Require(vm.ActiveThread?.ThreadId == order[1].ThreadId && control.IsFocused && Immutable() &&
                    reader.ReadSetting("keybindings:thread.next") == "ctrl+e" &&
                    reader.ReadSetting("keybindings:thread.previous") == "ctrl+q",
                    "configured composer-only keys, ordinary terminal input, processed IME and extra modifiers remain non-navigation");

                // Exact ambiguous legacy project chord, proven through the
                // ordinary product resolver on the real terminal KeyDown.
                var ownedProject = vm.Projects.Single(item => item.Id == project);
                var original = ownedProject.Configuration;
                var legacy = "Ctrl+Shift+" + Logical(next: true);
                ownedProject.Configuration = original with
                {
                    Actions = [new ProjectAction("collision-a", "A", "", Shortcut: legacy),
                               new ProjectAction("collision-b", "B", "", Shortcut: legacy)]
                };
                try
                {
                    var claim = typeof(MainWindowViewModel).GetMethod("HasConfiguredProjectShortcut", hidden)!;
                    var collisionWitness = false;
                    void ObserveCollision(object? sender, KeyEventArgs args)
                    {
                        if (ReferenceEquals(args.Source, control) && args.PhysicalKey == PhysicalKey.BracketRight &&
                            args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
                            collisionWitness |= (bool)claim.Invoke(vm, [args])!;
                    }
                    main.AddHandler(InputElement.KeyDownEvent, ObserveCollision, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
                    try { Press(next: true); }
                    finally { main.RemoveHandler(InputElement.KeyDownEvent, ObserveCollision); }
                    Require(collisionWitness && vm.ActiveThread?.ThreadId == order[1].ThreadId && control.IsFocused && Immutable(),
                        "actual matching ambiguous legacy project binding is not reinterpreted as a terminal app navigation action");
                }
                finally { ownedProject.Configuration = original; }

                // The same mounted canvas can temporarily retain a stale route
                // witness. Route mismatch must not act on a real adjacent row.
                var validRoute = (ProjectActionRoute)routeProperty.GetValue(terminals[1])!;
                routeProperty.SetValue(terminals[1], validRoute with { ThreadId = order[0].ThreadId });
                try
                {
                    Require(control.IsFocused && ReferenceEquals(control.Session, terminals[1]),
                        "actual focused canvas remains mounted while its route witness is stale");
                    Press(next: true);
                    Require(vm.ActiveThread?.ThreadId == order[1].ThreadId && control.IsFocused,
                        "same-checkout foreign thread route cannot navigate the current conversation");
                }
                finally { routeProperty.SetValue(terminals[1], validRoute); }
                Require(Immutable(), "restoring the exact inert route does not alter any durable state or terminal output");

                Press(next: false);
                WaitFor(() => vm.ActiveThread?.ThreadId == order[0].ThreadId,
                    "fresh exact owned terminal left bracket still reaches the earlier local visible conversation");
                _ = Focus(0);
                Require(Immutable() && editor.Text == drafts[order[0].ThreadId] &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == middleOutput,
                    "default native navigation leaves all three exact drafts, retained inert outputs, queue and clipboard unchanged");
                Console.WriteLine("native terminal thread navigation accepted: physical default next/previous from exact owned inert canvas, terminal copy and custom/IME/collision/nonowner remain non-navigation, no backend or dispatch");

                TerminalCanvas Focus(int index)
                {
                    TerminalCanvas? canvas = null;
                    WaitFor(() => vm.ActiveThread?.ThreadId == order[index].ThreadId && vm.IsTerminalOpen &&
                        ReferenceEquals(vm.ActiveTerminal, terminals[index]) &&
                        (canvas = drawer.GetVisualDescendants().OfType<TerminalCanvas>().SingleOrDefault(pane =>
                            pane.IsEffectivelyVisible && pane.IsEffectivelyEnabled && pane.Bounds.Width > 0 &&
                            pane.Bounds.Height > 0 && ReferenceEquals(pane.Session, terminals[index]))) is not null,
                        "actual native drawer attaches the exact retained conversation's terminal, not a replacement");
                    var target = canvas!;
                    var point = Center(target, main);
                    WaitFor(() => main.InputHitTest(point = Center(target, main)) is Visual hit &&
                        (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit)),
                        "physical focus click targets the exact mounted native terminal canvas");
                    main.MouseMove(point); main.MouseDown(point, MouseButton.Left); main.MouseUp(point, MouseButton.Left);
                    Pump(90);
                    Require(main.IsActive && target.IsFocused && ReferenceEquals(main.FocusManager?.GetFocusedElement(), target),
                        "the real pointer focus belongs to the active retained terminal");
                    return target;
                }
                bool Immutable() => vm.Terminals.SequenceEqual(terminals) &&
                    terminals.Select((tab, index) => tab.WorkingDirectory is null && tab.RemoteHost is null &&
                        BackendAbsent(tab) && Row(tab) == $"TRANSCRIPT_{index}" &&
                        routeProperty.GetValue(tab) is ProjectActionRoute route &&
                        route == new ProjectActionRoute(project, order[index].ThreadId, checkout, null)).All(value => value) &&
                    drafts.All(pair => reader.ReadComposerDraft(pair.Key) == pair.Value) &&
                    reader.ListThreads().Count == 3 && reader.ListThreads().All(thread => thread.Turns.Count == 0) &&
                    reader.ReadComposerQueue().Count == 0 && !Directory.EnumerateFileSystemEntries(checkout).Any();
                void Press(bool next) => PressKey(Logical(next), chord,
                    next ? PhysicalKey.BracketRight : PhysicalKey.BracketLeft, next ? "}" : "{");
                void PressKey(Key key, RawInputModifiers modifiers, PhysicalKey physical, string symbol)
                {
                    main.KeyPress(key, modifiers, physical, symbol);
                    main.KeyRelease(key, modifiers, physical, symbol);
                    Pump(130);
                }
            }
            finally
            {
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally
        {
            foreach (var tab in terminals) tab.Dispose();
            Environment.SetEnvironmentVariable("PATH", path);
            root.Delete(recursive: true);
        }

        static Key Logical(bool next) => Enum.Parse<Key>(next ? "OemCloseBrackets" : "OemOpenBrackets");
        static bool BackendAbsent(TerminalTab tab) => typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab) is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null;
        static string Row(TerminalTab tab) => new string(tab.ScreenBuffer.GetSnapshot(0).Lines[0]
            .Select(cell => cell.Char == '\0' ? ' ' : cell.Char).ToArray()).TrimEnd(' ');
    }
}
