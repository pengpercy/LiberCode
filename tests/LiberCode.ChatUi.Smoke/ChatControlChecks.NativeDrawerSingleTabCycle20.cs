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
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Adjacent native single-pane subset of cycleThreadTerminal.test.ts:20:
    // exact a,c,b,z forward/reverse order, not T3's persistent split-group topology.
    internal static void NativeDrawerSingleTabCycle20()
    {
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "",
            "Linux isolated native terminal fixture disables updates and outbound Git");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-drawer-single-tab-cycle20", draft = "Exact independent unsent draft";
        const RawInputModifiers chord = RawInputModifiers.Control | RawInputModifiers.Alt;
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.sqlite"));
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("project.location:" + project, checkout);
        store.WriteSetting(ProjectIconAppearance.SettingKey(project), ProjectIconAppearance.FromProjectName("Fixture").Serialize());
        var config = new ProjectConfiguration { OverridesActions = true };
        store.WriteSetting(ProjectConfiguration.SettingKey(project), config.Serialize());
        var thread = store.CreateThread(project, "Fixture", "Current native drawer", Selection);
        var peer = store.CreateThread(project, "Fixture", "Foreign same-checkout owner", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = false };
        vm.Settings.StopProviderBackgroundRefresh();
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var route = new ProjectActionRoute(project, thread.ThreadId, checkout, null);
        Require(vm.CaptureInspectorTerminalFocusOwner().Route == route, "exact registered ordinary local owner route");
        using var a = Inert("a", 1, route, "a exact inert screen");
        using var c = Inert("c", 2, route, "c exact inert screen");
        using var b = Inert("b", 3, route, "b exact inert screen");
        using var z = Inert("z", 4, route, "z exact inert screen");
        using var foreign = Inert("foreign", 5, route with { ThreadId = peer.ThreadId }, "foreign exact inert screen");
        var order = new[] { z, foreign, c, b, a };
        var display = new[] { a, c, b, z };
        // The ordinary drawer's existing menu orders registered tabs by display
        // number; collection order intentionally differs, as in the frozen vector.
        foreach (var tab in order) vm.Terminals.Add(tab);
        vm.ActiveTerminal = z;
        vm.IsTerminalOpen = true;
        Require(vm.SecondaryTerminal is null && vm.IsTerminalSinglePane,
            "adjacent single-pane case neither creates nor rearranges a split");
        var window = new MainWindow { Width = 1370, Height = 850, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!.FindControl<TerminalDrawer>("InspectorTerminalView")!;
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var pane = window.FindControl<Border>("TerminalPane")!;
            var menuButton = drawer.FindControl<Button>("TerminalSessionMenuButton")!;
            WaitFor(() => window.IsActive && vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft &&
                ReferenceEquals(vm.ActiveTerminal, z) && ReferenceEquals(canvas.Session, z) && canvas.IsEffectivelyVisible &&
                canvas.Bounds.Width > 0 && canvas.Bounds.Height > 0 && pane.Bounds.Height > 0 &&
                menuButton.IsEffectivelyVisible && menuButton.IsEffectivelyEnabled,
                "actual ordinary registered bottom single-pane drawer and existing menu geometry settle");
            var activeOwner = vm.ActiveThread;
            var context = vm.ComposerContextId;
            var visit = vm.ComposerDraftVisit;
            var ownedProject = vm.Projects.Single(p => p.Id == project);
            var events = observer.GetEvents(thread.ThreadId).ToArray();
            var peerEvents = observer.GetEvents(peer.ThreadId).ToArray();
            var flyout = (Flyout)menuButton.Flyout!;
            var list = (StackPanel)((ScrollViewer)flyout.Content!).Content!;
            Require(activeOwner?.ProjectId == project && ownedProject.Location == checkout &&
                !ownedProject.IsRemote && !ownedProject.IsArchived && context == thread.ThreadId && vm.CaptureOwnedDrawerSessionMenu() is { } offer &&
                offer.Sessions.SequenceEqual(display) && ReferenceEquals(offer.Active, z) &&
                AllUnchanged() && NoBackends(),
                "exact four owned current sessions, one foreign peer, immutable buffer/draft/events and no backends");
            OpenMenu();
            var rows = list.Children.OfType<Button>().ToArray();
            Require(rows.Select(row => row.Name).SequenceEqual(new[] { "TerminalSessionMenuSession",
                "TerminalSessionMenuSession", "TerminalSessionMenuSession", "TerminalSessionMenuSession",
                "TerminalSessionMenuNew", "TerminalSessionMenuNoScripts" }) &&
                rows.Take(4).Select(row => row.Tag).SequenceEqual(display.Cast<object>()) &&
                !rows.Any(row => ReferenceEquals(row.Tag, foreign)),
                "actual mounted menu exposes exactly a,c,b,z in display order, not collection or foreign order");
            ClickPopup(rows[0]);
            WaitFor(() => !flyout.IsOpen && Owns(a), "actual existing menu selects a and focuses its exact mounted canvas");
            Require(AllUnchanged() && NoBackends(), "existing physical session selection creates no backend or mutates owner");

            // Existing colliding action/IME guards still own refusal. Neither
            // ambiguous empty action may run; no shell command is supplied.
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
                    if (ReferenceEquals(args.Source, canvas) && args.PhysicalKey == PhysicalKey.BracketRight &&
                        args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt))
                        witnessed |= !vm.IsLocalShortcutUnclaimed(args);
                }
                window.AddHandler(InputElement.KeyDownEvent, ObserveClaim, RoutingStrategies.Tunnel, handledEventsToo: true);
                try { Press(true); }
                finally { window.RemoveHandler(InputElement.KeyDownEvent, ObserveClaim); }
                Require(witnessed && Owns(a) && NoBackends(), "actual conflicting shortcut does not select a session or create a backend");
            }
            finally { ownedProject.Configuration = original; }
            window.KeyPress(Key.ImeProcessed, chord, PhysicalKey.BracketRight, null);
            window.KeyRelease(Key.ImeProcessed, chord, PhysicalKey.BracketRight, null);
            Pump(75);
            Require(Owns(a) && NoBackends() && AllUnchanged(), "actual IME-processed bracket cannot acquire ordinary local cycle");

            using (var duplicate = Inert(a.Id, 6, route with { ThreadId = peer.ThreadId }, "ambiguous exact inert screen"))
            {
                vm.Terminals.Add(duplicate);
                try
                {
                    WaitFor(() => vm.CaptureOwnedDrawerSessionMenu() is null && !menuButton.IsEffectivelyVisible,
                        "foreign duplicate ID retires existing session offer");
                    Press(true);
                    Require(Owns(a) && NoBackends() && NoBackend(duplicate) && Row(duplicate) == "ambiguous exact inert screen",
                        "ambiguous foreign session cannot redirect physical cycle");
                }
                finally { vm.Terminals.Remove(duplicate); }
            }
            WaitFor(() => menuButton.IsEffectivelyVisible, "removing exact ambiguity restores ordinary drawer chooser");
            Require(editor.Focus(), "actual unrelated composer takes keyboard focus");
            vm.IsTerminalOpen = false;
            WaitFor(() => !drawer.IsEffectivelyVisible || pane.Bounds.Height <= 0 || !canvas.IsEffectivelyVisible,
                "actual drawer closes or clips before hidden shortcut control");
            Press(true);
            Require(editor.IsFocused && ReferenceEquals(vm.ActiveTerminal, a) && NoBackends() && AllUnchanged(),
                "hidden drawer and unrelated editor cannot acquire or defer keyboard cycle");
            vm.IsTerminalOpen = true;
            FocusCanvas(a);
            Require(NoBackends() && AllUnchanged() && vm.CaptureOwnedDrawerSessionMenu()?.Sessions.SequenceEqual(display) == true,
                "same registered open drawer offer and exact physical a focus restored");
            Console.WriteLine("Native drawer single-tab cycle :20 preflight: actual existing menu orders a,c,b,z and selects exact mounted a; foreign/duplicate/conflict/IME/hidden/editor refusal, unchanged owner and buffers, no backends.");

            var observed = 0;
            void ObserveTarget(object? sender, KeyEventArgs args)
            {
                if (ReferenceEquals(args.Source, canvas) && args.PhysicalKey == PhysicalKey.BracketRight &&
                    args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt)) observed++;
            }
            window.AddHandler(InputElement.KeyDownEvent, ObserveTarget, RoutingStrategies.Tunnel, handledEventsToo: true);
            try { Press(true); }
            finally { window.RemoveHandler(InputElement.KeyDownEvent, ObserveTarget); }
            WaitFor(() => Owns(a) || Owns(c), "first physical chord settles on original a or intended c");
            Require(observed > 0 && NoBackends() && AllUnchanged(),
                "physical default chord originated on exact registered drawer, no backend or other mutation");
            if (Owns(a))
                Console.WriteLine("Native drawer single-tab cycle :20 old outcome: exact physical Ctrl+Alt+right bracket on a leaves a selected and focused, despite four existing menu-ordered eligible sessions; no backend.");
            Require(Owns(c),
                "native drawer single-tab cycle :20 semantic red: physical Ctrl+Alt+right bracket should select and focus next existing drawer session c, without creating a terminal or backend");

            Down(true);
            WaitFor(() => Owns(b), "fresh next selects exact b");
            Down(true); Pump(90);
            Require(Owns(b) && NoBackends() && AllUnchanged(), "held physical repeat cannot move to z");
            Up(true);
            Press(true); WaitFor(() => Owns(z), "fresh next selects exact z");
            Press(true); WaitFor(() => Owns(a), "forward cycle wraps to exact a");
            Press(false); WaitFor(() => Owns(z), "reverse cycle wraps from a to exact z");
            Require(AllUnchanged() && NoBackends() && !inspector.GetVisualDescendants().OfType<TerminalCanvas>().Any(item => item.IsFocused),
                "frozen single-pane display-order subset completes without creating a terminal/backend or changing project/draft");
            Console.WriteLine("Native drawer single-tab cycle :20 accepted: a,c,b,z forward/reverse wrap through exact existing native drawer sessions, held repeat suppressed; no backend created, original owner unchanged, no byte-delivery or split topology claim.");

            void OpenMenu()
            {
                var point = Center(menuButton, window);
                Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, menuButton) || menuButton.IsVisualAncestorOf(hit)),
                    "physical actual toolbar menu button hit");
                Click(window, menuButton);
                WaitFor(() => flyout.IsOpen && list.Children.OfType<Button>().Any(), "actual existing native session menu mounts");
            }
            void ClickPopup(Button button)
            {
                var popup = TopLevel.GetTopLevel(button) ?? throw new InvalidOperationException("Missing mounted session popup.");
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), popup)!.Value;
                Require(popup.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "actual menu selection owns physical hit");
                popup.MouseMove(point); popup.MouseDown(point, MouseButton.Left); popup.MouseUp(point, MouseButton.Left);
            }
            void FocusCanvas(TerminalTab tab)
            {
                WaitFor(() => window.IsActive && pane.Bounds.Height > 0 && canvas.IsEffectivelyVisible &&
                    canvas.Bounds.Width > 0 && canvas.Bounds.Height > 0 && ReferenceEquals(canvas.Session, tab),
                    "exact current selected drawer physically mounts");
                var point = Center(canvas, window);
                WaitFor(() => window.InputHitTest(point = Center(canvas, window)) is Visual hit &&
                    (ReferenceEquals(hit, canvas) || canvas.IsVisualAncestorOf(hit)), "exact selected canvas owns physical pointer");
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                Pump(90);
                Require(Owns(tab), "physical selected same-owner canvas owns unique actual focus");
            }
            bool Owns(TerminalTab tab) => window.IsActive && vm.IsTerminalOpen && vm.IsTerminalSinglePane &&
                ReferenceEquals(vm.ActiveTerminal, tab) && ReferenceEquals(canvas.Session, tab) &&
                canvas.Bounds.Width > 0 && canvas.Bounds.Height > 0 && pane.Bounds.Height > 0 &&
                canvas.IsEffectivelyVisible && canvas.IsEffectivelyEnabled && canvas.IsFocused &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas) &&
                drawer.GetVisualDescendants().OfType<TerminalCanvas>().Count(item => item.IsFocused) == 1 &&
                !inspector.GetVisualDescendants().OfType<TerminalCanvas>().Any(item => item.IsFocused);
            bool NoBackends() => vm.Terminals.All(NoBackend);
            bool AllUnchanged() => ReferenceEquals(vm.ActiveThread, activeOwner) && vm.ActiveThread?.ProjectId == project && ReferenceEquals(vm.Projects.SingleOrDefault(p => p.Id == project), ownedProject) &&
                vm.ComposerContextId == context && vm.ComposerDraftVisit == visit && vm.ComposerText == draft &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.GetThread(thread.ThreadId)?.Turns.Count == 0 &&
                observer.GetThread(peer.ThreadId)?.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0 &&
                observer.GetEvents(thread.ThreadId).SequenceEqual(events) && observer.GetEvents(peer.ThreadId).SequenceEqual(peerEvents) &&
                vm.Terminals.SequenceEqual(order, ReferenceEqualityComparer.Instance) && vm.SecondaryTerminal is null &&
                !vm.IsTerminalSplitHorizontal && !vm.IsTerminalSplitVertical &&
                display.Count(tab => tab.IsSelected) == 1 && vm.ActiveTerminal?.IsSelected == true && !foreign.IsSelected &&
                display.All(tab => tab.InteractiveRoute == route && tab.WorkingDirectory == checkout && tab.RemoteHost is null &&
                    tab.LifecycleRoute is null && Row(tab) == tab.Id + " exact inert screen") &&
                foreign.InteractiveRoute == (route with { ThreadId = peer.ThreadId }) && Row(foreign) == "foreign exact inert screen" &&
                NoBackends();
            void Press(bool next) { Down(next); Up(next); Pump(90); }
            void Down(bool next) => window.KeyPress(Logical(next), chord, Physical(next), null);
            void Up(bool next) => window.KeyRelease(Logical(next), chord, Physical(next), null);
        }
        finally
        {
            window.Close();
            vm.CloseOrchestration();
        }

        TerminalTab Inert(string id, int number, ProjectActionRoute owner, string output)
        {
            var tab = new TerminalTab(id, "Terminal " + number, output) { DisplayNumber = number, InteractiveRoute = owner };
            Require(tab.WorkingDirectory is null && NoBackend(tab), "fixture terminal constructed without backend");
            // Exact existing metadata-only seam from NativeDrawerSessionMenu.
            typeof(TerminalTab).GetField("<WorkingDirectory>k__BackingField", hidden)!.SetValue(tab, owner.Checkout);
            Require(NoBackend(tab) && tab.WorkingDirectory == owner.Checkout, "only inert owner route metadata assigned");
            return tab;
        }
        static bool NoBackend(TerminalTab tab) => typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab) is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null;
        static Key Logical(bool next) => Enum.TryParse<Key>(next ? "OemCloseBrackets" : "OemOpenBrackets", out var key) ? key : Key.None;
        static PhysicalKey Physical(bool next) => next ? PhysicalKey.BracketRight : PhysicalKey.BracketLeft;
        static string Row(TerminalTab tab) => new string(tab.ScreenBuffer.GetSnapshot(0).Lines[0]
            .Select(cell => cell.Char == '\0' ? ' ' : cell.Char).ToArray()).TrimEnd(' ');
    }
}
