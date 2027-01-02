using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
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
    internal static void NativeInspectorTerminalSplitCycle(bool checkScrollBar = false, bool checkLabels = false, bool checkSelectAllShortcut = false)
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
            if (checkSelectAllShortcut)
            {
                MouseFocus(primary);
                Require(SoleFocused(primary, panel) && !AnyFocused(drawer) && NoTransportOrMutation() &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), primary) && !vm.IsModelPickerOpen,
                    "actual main-window inspector current terminal canvas owns the physical chord");
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("missing isolated clipboard");
                const RawInputModifiers modifiers = RawInputModifiers.Control | RawInputModifiers.Shift;
                clipboard.SetTextAsync("untouched inspector clipboard").GetAwaiter().GetResult();
                window.KeyPress(Key.A, modifiers, PhysicalKey.A, "A");
                window.KeyRelease(Key.A, modifiers, PhysicalKey.A, "A");
                Pump(80);
                Require(SoleFocused(primary, panel) && !vm.IsModelPickerOpen &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "untouched inspector clipboard" &&
                    NoTransportOrMutation(),
                    "inspector terminal select all does not open the main permission picker or copy/send");
                window.KeyPress(Key.C, modifiers, PhysicalKey.C, "C");
                window.KeyRelease(Key.C, modifiers, PhysicalKey.C, "C");
                Pump(80);
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == firstText &&
                    SoleFocused(primary, panel) && !vm.IsModelPickerOpen && NoTransportOrMutation(),
                    "explicit copy reads only the selected real inspector terminal output");
                MouseFocus(secondary);
                clipboard.SetTextAsync("peer untouched").GetAwaiter().GetResult();
                window.KeyPress(Key.C, modifiers, PhysicalKey.C, "C");
                window.KeyRelease(Key.C, modifiers, PhysicalKey.C, "C");
                Pump(80);
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "peer untouched" &&
                    SoleFocused(secondary, panel) && NoTransportOrMutation(),
                    "the sibling canvas never inherits the selected inspector terminal text");
                // The same visible focused seat can briefly retain a
                // foreign route during reconciliation. Neither terminal
                // selection nor a fall-through main picker is authorized.
                routeProperty.SetValue(second, route with { ThreadId = "foreign-select-all-owner" });
                try
                {
                    Require(SoleFocused(secondary, panel) && ReferenceEquals(secondary.Session, second) &&
                        ReferenceEquals(window.FocusManager?.GetFocusedElement(), secondary),
                        "actual stale displayed route retains the original focused canvas");
                    RefuseStaleSelection("foreign route");
                }
                finally { routeProperty.SetValue(second, route); }
                Require(NoTransportOrMutation(), "restoring exact registered route preserves all original owner data");

                using (var unregistered = new TerminalTab("unregistered-select-all", "Unregistered inert terminal", "foreign literal output"))
                {
                    routeProperty.SetValue(unregistered, route);
                    secondary.SetCurrentValue(TerminalCanvas.SessionProperty, unregistered);
                    try
                    {
                        Pump(90);
                        Require(SoleFocused(secondary, panel) && ReferenceEquals(secondary.Session, unregistered) &&
                            ReferenceEquals(vm.SecondaryTerminal, second) && !vm.Terminals.Contains(unregistered),
                            "actual focused canvas temporarily owns an unregistered same-route session, not its current workspace seat");
                        RefuseStaleSelection("unregistered same-route session");
                    }
                    finally { secondary.SetCurrentValue(TerminalCanvas.SessionProperty, second); }
                }
                Require(NoTransportOrMutation(), "stale keyboard refusals leave both registered terminal owners unchanged");

                vm.ActiveRightPanelTab = "Files";
                WaitFor(() => !panel.IsEffectivelyVisible && Pane(drawer, first) is not null && Pane(drawer, second) is not null,
                    "same exact retained terminal sessions return to the normal drawer");
                var bottom = Pane(drawer, first)!;
                MouseFocus(bottom);
                clipboard.SetTextAsync("bottom untouched").GetAwaiter().GetResult();
                window.KeyPress(Key.A, modifiers, PhysicalKey.A, "A");
                window.KeyRelease(Key.A, modifiers, PhysicalKey.A, "A");
                Pump(80);
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "bottom untouched" && !vm.IsModelPickerOpen &&
                    SoleFocused(bottom, drawer) && !AnyFocused(panel) && NoTransportOrMutation(),
                    "bottom drawer keyboard selection stays local and does not copy or open a picker");
                window.KeyPress(Key.C, modifiers, PhysicalKey.C, "C");
                window.KeyRelease(Key.C, modifiers, PhysicalKey.C, "C");
                Pump(80);
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == firstText &&
                    SoleFocused(bottom, drawer) && NoTransportOrMutation(),
                    "explicit copy from the normal drawer reads its own exact terminal");
                var edit = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                var editPoint = Center(edit, window);
                Require(window.InputHitTest(editPoint) is Visual editHit &&
                    (ReferenceEquals(editHit, edit) || edit.IsVisualAncestorOf(editHit)),
                    "the real composer owns the separate physical edit hit");
                window.MouseMove(editPoint);
                window.MouseDown(editPoint, MouseButton.Left);
                window.MouseUp(editPoint, MouseButton.Left);
                Pump(110);
                Pump(80);
                Require(edit.IsFocused && edit.Text == draft, "actual main composer takes focus without changing draft");
                clipboard.SetTextAsync("main untouched").GetAwaiter().GetResult();
                window.KeyPress(Key.A, modifiers, PhysicalKey.A, "A");
                window.KeyRelease(Key.A, modifiers, PhysicalKey.A, "A");
                WaitFor(() => vm.IsModelPickerOpen, "the separate actual main composer keeps its original permission picker shortcut");
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "main untouched" && NoTransportOrMutation(),
                    "the main chord is not stolen by a terminal and does not send or copy");
                vm.IsModelPickerOpen = false;
                Console.WriteLine("native terminal inspector keyboard select all accepted: exact local canvas, no main permission picker or input, explicit copy only");
                return;

                void RefuseStaleSelection(string label)
                {
                    clipboard.SetTextAsync(label).GetAwaiter().GetResult();
                    window.KeyPress(Key.A, modifiers, PhysicalKey.A, "A");
                    window.KeyRelease(Key.A, modifiers, PhysicalKey.A, "A");
                    Pump(80);
                    Require(!vm.IsModelPickerOpen && SoleFocused(secondary, panel) &&
                        clipboard.TryGetTextAsync().GetAwaiter().GetResult() == label,
                        "stale focused terminal chord cannot acquire main composer focus or copy");
                    window.KeyPress(Key.C, modifiers, PhysicalKey.C, "C");
                    window.KeyRelease(Key.C, modifiers, PhysicalKey.C, "C");
                    Pump(80);
                    Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == label &&
                        !vm.IsModelPickerOpen && SoleFocused(secondary, panel),
                        "stale focused terminal cannot acquire any selection for later explicit copy");
                }
            }
            if (checkLabels)
            {
                MouseFocus(primary);
                Require(SoleFocused(primary, panel) && !AnyFocused(drawer) && NoTransportOrMutation(),
                    "the live production split starts with its original primary focused and two inert exact sessions");
                Button? Label(string name) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(
                    button => button.Name == name && button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
                var aLabel = Label("HorizontalActiveTerminalLabel");
                var bLabel = Label("HorizontalSecondaryTerminalLabel");
                Require(aLabel?.Content is string aTitle && aTitle == first.Title &&
                    bLabel?.Content is string bTitle && bTitle == second.Title,
                    "native split terminal labels red: the actual two-pane terminal surface provides both visible pane labels");
                ClickLabel(bLabel!);
                Require(SoleFocused(secondary, panel) && !AnyFocused(drawer) && NoTransportOrMutation(),
                    "clicking the real secondary label focuses just its initial canvas with no transport or mutation");
                // Simulate a stale child binding without swapping either owned VM slot.
                primary.SetCurrentValue(TerminalCanvas.SessionProperty, second);
                try
                {
                    Require(ReferenceEquals(primary.Session, second) && ReferenceEquals(vm.ActiveTerminal, first),
                        "the still-mounted primary label keeps its intended slot while its child temporarily shows the wrong session");
                    ClickLabel(aLabel!);
                    Require(ReferenceEquals(primary.Session, second) && ReferenceEquals(vm.ActiveTerminal, first) &&
                        !primary.IsFocused && NoTransportOrMutation(),
                        "a real click cannot focus or repair the still mismatched canvas or change the intended terminal");
                }
                finally { primary.SetCurrentValue(TerminalCanvas.SessionProperty, first); }
                ClickLabel(aLabel!);
                Require(SoleFocused(primary, panel) && !AnyFocused(drawer) && NoTransportOrMutation(),
                    "clicking back restores focus without changing pane identity, content, or draft");

                vm.IsTerminalSplitHorizontal = false;
                vm.IsTerminalSplitVertical = true;
                WaitFor(() => Label("VerticalActiveTerminalLabel")?.Content is string titleA && titleA == first.Title &&
                    Label("VerticalSecondaryTerminalLabel")?.Content is string titleB && titleB == second.Title &&
                    Pane(panel, first) is not null && Pane(panel, second) is not null,
                    "the real vertical presentation shows two labels of the same unchanged terminal sessions");
                ClickLabel(Label("VerticalSecondaryTerminalLabel")!);
                Require(SoleFocused(Pane(panel, second)!, panel) && NoTransportOrMutation(),
                    "vertical split also focuses only its exact secondary canvas");
                return;

                void ClickLabel(Button button)
                {
                    var point = Center(button, window);
                    Require(window.InputHitTest(point) is Visual hit &&
                        (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                        "the actual terminal label physically owns its hit point");
                    Click(window, button);
                    Pump(80);
                }
            }
            if (checkScrollBar)
            {
                first.ScreenBuffer.FeedText("\u001b[2J\u001b[H" + string.Join("\r\n", Enumerable.Range(0, 300).Select(i => $"history {i:D3}")));
                Pump(120);
                int history = first.ScreenBuffer.ScrollbackCount;
                Require(history > 200 && second.ScreenBuffer.ScrollbackCount == 0 &&
                    Pane(panel, first) == primary && Pane(panel, second) == secondary && BackendAbsent(first) && BackendAbsent(second),
                    "the real inspector split has isolated safe local scrollback and no owned process");
                ScrollBar[] Bars() => panel.GetVisualDescendants().OfType<ScrollBar>()
                    .Where(bar => bar.Name == "TerminalScrollbackBar" && bar.IsEffectivelyVisible).ToArray();
                Require(Bars().Length == 1,
                    "native terminal scrollback bar red: owned primary history has one visible scrollback control");
                var bar = Bars()[0];
                var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single(t => t.IsEffectivelyVisible);
                var start = Center(thumb, window);
                Require(window.InputHitTest(start) is Visual hit && (ReferenceEquals(hit, thumb) || thumb.IsVisualAncestorOf(hit)),
                    "the real scrollback thumb owns the pointer");
                var end = bar.TranslatePoint(new Point(bar.Bounds.Width / 2, -20), window)!.Value;
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                window.MouseUp(end, MouseButton.Left);
                Pump(150);
                var offset = (int)typeof(TerminalCanvas).GetField("_scrollOffset", hidden)!.GetValue(primary)!;
                var otherOffset = (int)typeof(TerminalCanvas).GetField("_scrollOffset", hidden)!.GetValue(secondary)!;
                var top = new string(first.ScreenBuffer.GetSnapshot(offset).Lines.First().Select(cell => cell.Char).ToArray()).TrimEnd();
                Console.WriteLine($"Terminal scrollbar drag receipt: value={bar.Value}, offset={offset}/{history}, sibling={otherOffset}, top={top}.");
                Require(offset == history && otherOffset == 0 && top == "history 000",
                    "physical thumb movement reaches the oldest viewport only in its own terminal");
                first.ScreenBuffer.FeedText("\u001b[?1049h");
                WaitFor(() => Bars().Length == 0, "the native history control is hidden in the alternate screen");
                Require(BackendAbsent(first) && BackendAbsent(second), "the scrollback UI does not launch a backend");
                return;
            }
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
            Require(Pane(drawer, second) is { } bottomSecondary && SoleFocused(bottomSecondary, drawer) &&
                !AnyFocused(panel) && NoTransportOrMutation(),
                "the ordinary bottom canvas uses only its own retained split cycle, not inspector focus traversal");
            Console.WriteLine("Native inspector split cycle isolation: the ordinary drawer chord focuses only its exact bottom sibling.");
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            Require(editor.Focus() || editor.IsFocused, "the real unrelated composer can receive keyboard focus");
            Press(next: false);
            Require(editor.IsFocused && editor.Text == draft && NoTransportOrMutation(),
                "the unrelated composer retains its focus and exact draft outside the inspector route");
            Console.WriteLine("Native inspector split cycle accepted: physical next/previous/wrap, held repeat once, foreign owner and other panes unchanged; no shell or input.");

            // Select the real existing inspector tab before closing its surface.
            // Unlike the layout shortcut, this also closes the ordinary bottom drawer.
            vm.SelectInspectorTabCommand.Execute("Terminal");
            WaitFor(() => vm.IsRightPanelOpen && vm.ActiveRightPanelTab == "Terminal" &&
                !vm.IsTerminalOpen && Pane(panel, first) is not null && Pane(panel, second) is not null,
                "the normal tab route shows the same exact split in the inspector with the bottom drawer closed");
            var closeInspector = window.FindControl<Button>("CloseInspectorButton")!;
            var closeAt = Center(closeInspector, window);
            Require(closeInspector.IsEffectivelyVisible && closeInspector.IsEffectivelyEnabled &&
                window.InputHitTest(closeAt) is Visual closeHit &&
                (ReferenceEquals(closeHit, closeInspector) || closeInspector.IsVisualAncestorOf(closeHit)),
                "the actual main-window inspector close button owns its physical pointer hit");
            Click(window, closeInspector);
            WaitFor(() => !vm.IsRightPanelOpen && !panel.IsEffectivelyVisible &&
                !vm.IsTerminalOpen && Pane(drawer, first) is null && Pane(drawer, second) is null &&
                NoTransportOrMutation(), "closing the right surface leaves exact retained sessions without opening either drawer");

            routeProperty.SetValue(second, route with { ThreadId = "foreign-same-checkout-owner" });
            vm.SelectTerminalCommand.Execute(second);
            Pump(120);
            Require(!vm.IsRightPanelOpen && !vm.IsTerminalOpen &&
                ReferenceEquals(vm.ActiveTerminal, first) && ReferenceEquals(vm.SecondaryTerminal, second) &&
                vm.Terminals.SequenceEqual([first, second]) && !AnyFocused(panel) && !AnyFocused(drawer),
                "the retained secondary from another conversation in the exact same directory cannot reveal or focus");
            routeProperty.SetValue(second, route);

            Require(editor.IsFocused || editor.Focus(), "the real composer owns the explicit palette shortcut");
            window.KeyPress(Key.P, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.P, "p");
            window.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
            Window? palette = null;
            TextBox? paletteInput = null;
            WaitFor(() => (palette = window.OwnedWindows.SingleOrDefault(candidate => candidate.IsVisible &&
                    candidate.GetVisualDescendants().OfType<TextBox>().Any(control => control.Name == "PaletteSearchBox"))) is not null &&
                (paletteInput = palette.GetVisualDescendants().OfType<TextBox>()
                    .Single(control => control.Name == "PaletteSearchBox")).IsFocused,
                "the actual command palette opens on the mounted composer and obtains keyboard focus");
            if (palette is null)
                throw new InvalidOperationException("Missing exact mounted palette after successful native open.");
            const string revealQuery = ">show second terminal pane";
            palette.KeyTextInput(revealQuery);
            var paletteResults = palette.GetVisualDescendants().OfType<ListBox>()
                .Single(control => control.Name == "PaletteResults");
            WaitFor(() => paletteInput!.Text == revealQuery && paletteInput.IsFocused,
                "the physical palette input receives the requested action");
            WaitFor(() => paletteResults.Items.Cast<object>().Any(IsReveal),
                "native secondary reveal semantic red: the real palette must offer an explicit existing second-pane action");
            for (var attempts = 0; !IsReveal(paletteResults.SelectedItem) && attempts < paletteResults.ItemCount; attempts++)
            {
                palette.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                palette.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                Pump(55);
            }
            Require(IsReveal(paletteResults.SelectedItem) && paletteInput!.IsFocused, "the real keyboard selects the second-pane action");
            palette.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            if (palette.IsVisible) palette.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            WaitFor(() => !palette.IsVisible && vm.IsRightPanelOpen && vm.ActiveRightPanelTab == "Terminal" &&
                panel.IsEffectivelyVisible && Pane(panel, first) is not null &&
                Pane(panel, second) is { } exactSecondary && SoleFocused(exactSecondary, panel) &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), exactSecondary),
                "native secondary reveal semantic red: selecting the retained secondary must reopen the real inspector and focus its exact canvas");
            Require(vm.IsTerminalSplitHorizontal && !vm.IsTerminalSplitVertical &&
                !vm.IsTerminalOpen && Pane(drawer, first) is null && Pane(drawer, second) is null &&
                !AnyFocused(drawer) && NoTransportOrMutation(),
                "revealing the owned secondary preserves both split attachments, orientation, inert output and independent draft");
            Click(window, closeInspector);
            WaitFor(() => !vm.IsRightPanelOpen && !panel.IsEffectivelyVisible && !vm.IsTerminalOpen,
                "the same right inspector can close normally again before the direct target reveal");
            // Frozen revealThreadTerminal.test.ts:19 calls the target-ID
            // helper directly. The physical palette action above exercises
            // a separate native entry; now exercise the actual existing
            // target-specific VM command on the physically closed surface.
            // Keep the inert pair, exact owner, and ordinary drawer unchanged.
            WaitFor(() => Pane(panel, first) is null && Pane(panel, second) is null &&
                Pane(drawer, first) is null && Pane(drawer, second) is null &&
                !AnyFocused(panel) && !AnyFocused(drawer) && NoTransportOrMutation(),
                "direct reveal preflight: physically closed inspector, same exact registered pair, no visible terminal or backend");
            Console.WriteLine("Native direct secondary reveal preflight: actual physically closed inspector, exact retained pair, drawer empty/inert.");
            vm.SelectTerminalCommand.Execute(second);
            WaitFor(() => vm.IsRightPanelOpen && vm.ActiveRightPanelTab == "Terminal" &&
                panel.IsEffectivelyVisible && Pane(panel, first) is not null &&
                Pane(panel, second) is { } directSecondary && SoleFocused(directSecondary, panel) &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), directSecondary),
                "the existing target-specific SelectTerminal command reveals the exact retained secondary");
            Require(vm.IsTerminalSplitHorizontal && !vm.IsTerminalSplitVertical &&
                !vm.IsTerminalOpen && Pane(drawer, first) is null && Pane(drawer, second) is null &&
                !AnyFocused(drawer) && NoTransportOrMutation(),
                "direct target reveal preserves the exact original split and all independent durable state");
            Console.WriteLine("Native direct secondary reveal accepted: target-specific command reopens exact retained inspector split, secondary focus, no ordinary drawer/session mutation.");
            // The direct retained-pane route can focus its terminal before
            // the titlebar finishes opening/layout. Require the existing
            // close control to own a stable real pointer location first;
            // never retry the actual click or invoke its command directly.
            var readiness = System.Diagnostics.Stopwatch.StartNew();
            Point? stableClosePoint = null;
            long stableSince = 0;
            var closeClicks = 0;
            void WitnessClose(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
            {
                if (ReferenceEquals(sender, closeInspector) && ReferenceEquals(args.Source, closeInspector))
                    closeClicks++;
            }
            bool OwnsClosePoint(Point point) =>
                window.IsActive && window.IsVisible && vm.IsRightPanelOpen && vm.ActiveRightPanelTab == "Terminal" &&
                !vm.IsTerminalOpen && panel.IsEffectivelyVisible && closeInspector.IsAttachedToVisualTree() &&
                closeInspector.IsEffectivelyVisible && closeInspector.IsEffectivelyEnabled &&
                closeInspector.Bounds.Width > 0 && closeInspector.Bounds.Height > 0 &&
                ReferenceEquals(window.FindControl<Button>("CloseInspectorButton"), closeInspector) &&
                ReferenceEquals(TopLevel.GetTopLevel(closeInspector), window) &&
                ReferenceEquals(closeInspector.Command, vm.ToggleRightPanelCommand) &&
                closeInspector.Command?.CanExecute(closeInspector.CommandParameter) == true &&
                Pane(panel, second) is { } mountedSecondary && SoleFocused(mountedSecondary, panel) &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), mountedSecondary) &&
                window.InputHitTest(point) is Visual hit &&
                (ReferenceEquals(hit, closeInspector) || closeInspector.IsVisualAncestorOf(hit)) &&
                NoTransportOrMutation();
            Point? CloseCenter() => closeInspector.TranslatePoint(
                new Point(closeInspector.Bounds.Width / 2, closeInspector.Bounds.Height / 2), window);
            bool ReadyToClose()
            {
                if (CloseCenter() is not { } point || !OwnsClosePoint(point))
                {
                    stableClosePoint = null;
                    return false;
                }
                if (stableClosePoint != point)
                {
                    stableClosePoint = point;
                    stableSince = readiness.ElapsedMilliseconds;
                    return false;
                }
                return readiness.ElapsedMilliseconds - stableSince >= 100;
            }
            string CloseDiagnosis()
            {
                var center = CloseCenter();
                var hit = center is { } point ? window.InputHitTest(point) : null;
                var currentFocus = window.FocusManager?.GetFocusedElement();
                return $"active={window.IsActive}, right={vm.IsRightPanelOpen}, tab={vm.ActiveRightPanelTab}, " +
                    $"panelVisible={panel.IsEffectivelyVisible}, drawerOpen={vm.IsTerminalOpen}, " +
                    $"closeAttached={closeInspector.IsAttachedToVisualTree()}, closeVisible={closeInspector.IsEffectivelyVisible}, " +
                    $"closeEnabled={closeInspector.IsEffectivelyEnabled}, closeBounds={closeInspector.Bounds}, " +
                    $"center={center}, hit={hit?.GetType().Name}, exactHit={hit is Visual visual && (ReferenceEquals(visual, closeInspector) || closeInspector.IsVisualAncestorOf(visual))}, " +
                    $"closeCommand={ReferenceEquals(closeInspector.Command, vm.ToggleRightPanelCommand)}, " +
                    $"canExecute={closeInspector.Command?.CanExecute(closeInspector.CommandParameter)}, clicks={closeClicks}, " +
                    $"focus={currentFocus?.GetType().Name}, secondaryFocus={Pane(panel, second) is { } seat && SoleFocused(seat, panel) && ReferenceEquals(currentFocus, seat)}, " +
                    $"sameTabs={vm.Terminals.SequenceEqual([first, second])}, activeRef={ReferenceEquals(vm.ActiveTerminal, first)}, " +
                    $"secondaryRef={ReferenceEquals(vm.SecondaryTerminal, second)}, selected={(first.IsSelected, second.IsSelected)}/{(primarySelected, secondarySelected)}, " +
                    $"routes={(Equals(routeProperty.GetValue(first), route), Equals(routeProperty.GetValue(second), route))}, " +
                    $"backendsAbsent={(BackendAbsent(first), BackendAbsent(second))}, buffers={(Row(first) == firstText, Row(second) == secondText)}, " +
                    $"draft={reader.ReadComposerDraft(owner.ThreadId) == draft}, queue={reader.ReadComposerQueue().Count}, turns={reader.GetThread(owner.ThreadId)?.Turns.Count}.";
            }
            try
            {
                WaitFor(ReadyToClose, "directly revealed right inspector close control owns stable exact physical hit");
                var point = stableClosePoint!.Value;
                window.MouseMove(point);
                Pump(40);
                Require(CloseCenter() == point && OwnsClosePoint(point),
                    "directly revealed right inspector retains exact physical close hit after hover");
                Console.WriteLine("Native direct secondary close preflight: " + CloseDiagnosis());
                closeInspector.Click += WitnessClose;
                try
                {
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                    Pump(110);
                    WaitFor(() => !vm.IsRightPanelOpen && !panel.IsEffectivelyVisible && !vm.IsTerminalOpen &&
                        NoTransportOrMutation(), "directly revealed right inspector closes normally before retired-tab replay");
                    Require(closeClicks == 1, "directly revealed right inspector closes by one exact physical button click");
                }
                finally { closeInspector.Click -= WitnessClose; }
            }
            finally { Console.WriteLine("Native direct secondary close post-state: " + CloseDiagnosis()); }
            using var removed = new TerminalTab("inert-removed-inspector-seat", "Retired exact terminal", "Retired");
            routeProperty.SetValue(removed, route);
            vm.Terminals.Add(removed);
            Require(vm.Terminals.Remove(removed), "the test removed an actually registered inert terminal");
            removed.Dispose();
            vm.SelectTerminalCommand.Execute(removed);
            Pump(120);
            Require(!vm.IsRightPanelOpen && !vm.IsTerminalOpen && !AnyFocused(panel) && !AnyFocused(drawer) &&
                BackendAbsent(removed) && NoTransportOrMutation(),
                "replaying a removed exact-owner tab cannot reopen the inspector, invent a terminal or move focus");

            Console.WriteLine("Native inspector secondary reveal: exact retained pane focus and stale/foreign refusal, no bottom drawer or session creation.");

            static bool IsReveal(object? item) =>
                item?.GetType().GetProperty("Label")?.GetValue(item) as string is "显示第二个终端窗格" or "Show second terminal pane";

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
