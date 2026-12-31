using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarZeroRelease56Guards()
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string Project = "sidebar-zero-release-56-guards";
        const string Peer = "sidebar-zero-release-peer-56-guards";
        using var fixture = new TempInspectorFindDirectory();
        var path = Path.Combine(fixture.Root.FullName, "rank.sqlite");
        using var store = new SqliteOrchestrationEngine(path);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + Project, fixture.Root.CreateSubdirectory("project").FullName);
        store.WriteSetting("project.location:" + Peer, fixture.Root.CreateSubdirectory("peer").FullName);
        store.WriteSetting(SidebarProjectScope.SettingKey, Project);
        var a = Make("a"); var b = Make("b"); var g1 = Make("g1"); var g2 = Make("g2");
        var h1 = Make("h1"); var c = Make("c"); var pin = Make("pin"); var settled = Make("settled");
        var foreign = store.CreateThread(Peer, "Peer", "foreign", Selection);
        var all = new[] { a, b, g1, g2, h1, c, pin, settled, foreign };
        var states = all.Select((thread, i) => KeyValuePair.Create(thread.ThreadId,
            new ThreadUiState(thread == pin, thread == settled, false, null, true, i * 10, "literal-branch", null)
            { SettledAt = thread == settled ? DateTimeOffset.UtcNow : null })).ToDictionary(pair => pair.Key, pair => pair.Value);
        states[pin.ThreadId] = states[pin.ThreadId] with { SortIndex = 5 };
        states[foreign.ThreadId] = states[foreign.ThreadId] with { SortIndex = 35 };
        states[settled.ThreadId] = states[settled.ThreadId] with { SortIndex = 45 };
        store.WriteThreadUiStates(states);
        foreach (var thread in all) store.WriteComposerDraft(thread.ThreadId, "draft:" + thread.Title);
        var document = SidebarActiveGroupDocument.SetEnabled(null, Guid.Empty, true)!;
        AddGroup(g1.ThreadId, "G"); AddGroup(g2.ThreadId, "G"); AddGroup(h1.ThreadId, "H");
        store.WriteSetting(SidebarActiveGroupDocument.Key, document);
        var fold = reader.ReadSetting(SidebarActiveGroupFold.Key);
        var before = new[] { a, pin, b, g1, g2, foreign, h1, settled, c };
        var after = new[] { a, pin, b, h1, g1, foreign, g2, settled, c };
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", Hidden)!.Invoke(vm.Settings, null);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 650, Height = 920, Content = sidebar };
        try
        {
            vm.SelectThreadCommand.Execute(vm.Threads.Single(thread => thread.ThreadId == a.ThreadId));
            window.Show(); window.Activate(); Pump(300);
            var active = vm.ActiveThread;
            Require(active?.ThreadId == a.ThreadId && vm.ComposerText == "draft:a" &&
                Header("G") is { IsChecked: true } && Header("H") is { IsChecked: true } &&
                vm.SidebarActiveGroupSections.Where(section => section.Name is not null).Select(section => section.Name).SequenceEqual(["G", "H"]) &&
                vm.SidebarActiveGroupSections.Single(section => section.Name == "G").Rows.Select(row => row.Thread.ThreadId)
                    .SequenceEqual([g1.ThreadId, g2.ThreadId]) && Global(before) && Durable(states),
                "physical group drag preflight: mounted exact ordinary expanded G/H, global interspersed outsiders and untouched durable drafts");
            Console.WriteLine("native sidebar group rank drag preflight: mounted G/H and independent exact ranks/drafts");
            Require(Grip("G") is not null && Grip("H") is not null,
                "native sidebar group rank drag red: actual mounted named-group grips absent");

            // Real short press and release, no move.
            var start = Center(Grip("G")!);
            window.MouseMove(start, RawInputModifiers.None); Pump(30);
            window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(start, MouseButton.Left, RawInputModifiers.None); Pump(80);
            Require(Global(before) && Durable(states), "short grip press does not reorder, select or fold");
            // Real drag onto ordinary member, never a group header.
            Drag("G", Row(c.ThreadId), null, false);
            Require(Global(before) && Durable(states), "ordinary conversation row is not a target");
            // Real threshold + preview then Escape cancels before release.
            Drag("G", Header("H")!, () =>
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump(50);
            }, true);
            Require(Global(before) && Durable(states), "Escape retires capture and clears preview without writing");
            // Peer writer ABA after physical threshold/preview must retire the capability.
            Drag("G", Header("H")!, () =>
            {
                reader.WriteThreadUiStates([KeyValuePair.Create(g2.ThreadId, states[g2.ThreadId] with { SortIndex = 31 })]);
                reader.WriteThreadUiStates([KeyValuePair.Create(g2.ThreadId, states[g2.ThreadId])]);
            }, true);
            Require(Global(before) && Durable(states), "peer rank ABA during actual drag cannot reorder");

            Drag("G", Header("H")!, null, true);
            var moved = states.ToDictionary(pair => pair.Key, pair => pair.Value);
            moved[h1.ThreadId] = moved[h1.ThreadId] with { SortIndex = 20 };
            moved[g1.ThreadId] = moved[g1.ThreadId] with { SortIndex = 30 };
            moved[g2.ThreadId] = moved[g2.ThreadId] with { SortIndex = 40 };
            Require(Global(after) && Durable(moved) &&
                vm.SidebarActiveGroupSections.Where(section => section.Name is not null).Select(section => section.Name).SequenceEqual(["H", "G"]),
                "actual G header drag after H moves only ranked active slots; pinned, settled, peer and durable fields unchanged");
            Drag("G", Header("H")!, null, true);
            Require(Global(before) && Durable(states) &&
                vm.SidebarActiveGroupSections.Where(section => section.Name is not null).Select(section => section.Name).SequenceEqual(["G", "H"]) &&
                ReferenceEquals(vm.ActiveThread, active) && vm.ComposerText == "draft:a",
                "reverse actual header drag restores exact global ranks, membership, drafts and selected record");
            // Frozen Sidebar.pointer.browser.test.tsx:56 uses a terminal
            // zero-button move and a distinct same-point Left release.
            // Headless supplies real mounted pointer input; the native
            // witness below verifies actual routed button state and identity.
            // Separate real negative gestures must preserve every rank and
            // non-rank field. No synthetic handler invocation or fake pointer.
            foreach (var guard in new[] { "wrong-button", "changed-position", "later-move", "capture-loss", "owner-aba", "visibility", "fresh-press", "modifier" })
            {
                Drag("G", Header("H")!, null, true, zeroButtonLastMove: true, finalGuard: guard);
                Require(Global(before) && Durable(states) && ReferenceEquals(vm.ActiveThread, active) && vm.ComposerText == "draft:a",
                    "retired zero-button receipt does not commit: " + guard);
            }
            Drag("G", Header("H")!, null, true, zeroButtonLastMove: true);
            // A later free movement must not duplicate the completed drop.
            var exactMoved = Global(after) && Durable(moved) &&
                vm.SidebarActiveGroupSections.Where(section => section.Name is not null).Select(section => section.Name).SequenceEqual(["H", "G"]);
            var unchanged = Global(before) && Durable(states);
            Require(ReferenceEquals(vm.ActiveThread, active) && vm.ComposerText == "draft:a" &&
                (exactMoved || unchanged), "zero-button final move and physical release cannot modify non-rank durable state");
            if (unchanged)
                Console.WriteLine("Native sidebar pointer 56 mismatch: captured zero-button final move then same-point left release did not commit the exact rank-only reorder.");
            Require(exactMoved, "frozen sidebar final zero-button move permits one subsequent same-point physical left release to commit existing exact rank-only target");
            Drag("G", Header("H")!, null, true);
            Require(Global(before) && Durable(states), "ordinary reverse gesture restores exact baseline after zero-button drop");
            vm.IsSidebarOpen = false; Pump(100);
            Require(Grip("G") is null && Grip("H") is null && Global(before) && Durable(states),
                "sidebar close retires availability without changing ranks or group documents");
            vm.IsSidebarOpen = true; Pump(100);
            Require(Grip("G") is not null && Grip("H") is not null && Global(before) && Durable(states),
                "sidebar reopen restores grip availability without a projection rebuild");
            ClickHeader("G");
            Require(Header("G") is { IsChecked: false } && Header("H") is { IsChecked: true } &&
                Grip("G") is not null && Grip("H") is not null && ReferenceEquals(vm.ActiveThread, active),
                "ordinary disclosure still folds only G; complete logical membership keeps both named grips");
            ClickHeader("G");
            Require(Header("G") is { IsChecked: true } && Header("H") is { IsChecked: true } &&
                Grip("G") is not null && Grip("H") is not null && ReferenceEquals(vm.ActiveThread, active),
                "ordinary disclosure reopens exact G with complete shelf, no selection or rank changes");
            Require(reader.ReadThreadUiStates().All(pair => states.TryGetValue(pair.Key, out var wanted) && wanted == pair.Value)
                && Global(before), "fold/unfold leaves complete global rank order unchanged");
            Console.WriteLine("Native sidebar pointer 56 guards accepted: wrong button, changed position, later move, capture loss, owner ABA, visibility, fresh press and transient modifier retire; true same-point release remains captured and commits only exact ranks.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", Hidden)!.Invoke(vm, null);
        }
        ThreadRecord Make(string title) => store.CreateThread(Project, "Fixture", title, Selection);
        void AddGroup(string id, string name)
        {
            Require(SidebarActiveGroupDocument.TryRead(document, out var state), "fixture group document");
            document = SidebarActiveGroupDocument.Move(document, state.Revision, Project, id, null, name, null)!;
        }
        bool Global(ThreadRecord[] expected) =>
            vm.Threads.Select(thread => thread.ThreadId).SequenceEqual(expected.Select(thread => thread.ThreadId)) &&
            reader.ListThreads().OrderBy(thread => reader.ReadThreadUiStates()[thread.ThreadId].SortIndex)
                .Select(thread => thread.ThreadId).SequenceEqual(expected.Select(thread => thread.ThreadId));
        bool Durable(IReadOnlyDictionary<string, ThreadUiState> expected)
        {
            var actual = reader.ReadThreadUiStates();
            return expected.All(pair => actual.TryGetValue(pair.Key, out var value) && value == pair.Value) &&
                reader.ReadSetting(SidebarActiveGroupDocument.Key) == document && reader.ReadSetting(SidebarActiveGroupFold.Key) == fold &&
                all.All(thread => reader.ReadComposerDraft(thread.ThreadId) == "draft:" + thread.Title) &&
                reader.ReadComposerQueue().Count == 0 && reader.ListThreads().All(thread => thread.Turns.Count == 0);
        }
        ToggleButton? Header(string name) => sidebar.GetVisualDescendants().OfType<ToggleButton>().SingleOrDefault(button =>
            button.Name == "SidebarActiveGroupDisclosure" && button.IsEffectivelyVisible && button.DataContext is SidebarActiveGroupSection section && section.Name == name);
        Border? Grip(string name) => sidebar.GetVisualDescendants().OfType<Border>().SingleOrDefault(grip =>
            grip.Name == "SidebarActiveGroupRankGrip" && grip.IsEffectivelyVisible && grip.DataContext is SidebarActiveGroupSection section && section.Name == name);
        Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
        Point Center(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        void ClickHeader(string name)
        {
            var header = Header(name)!;
            var point = Center(header);
            window.MouseMove(point, RawInputModifiers.None); Pump(30);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None); Pump(180);
        }
        void Drag(string group, Control targetControl, Action? beforeRelease, bool preview, bool zeroButtonLastMove = false, string? finalGuard = null)
        {
            // A distinct physical mouse gesture must not be interpreted as a
            // subsequent click of the immediately preceding short press/drag.
            // Use the actual headless platform's configured double-tap interval.
            var interval = Application.Current!.PlatformSettings!.GetDoubleTapTime(PointerType.Mouse);
            Require(interval.TotalMilliseconds is > 0 and <= 5000, "actual platform double-click interval is bounded");
            Pump(checked((int)Math.Ceiling(interval.TotalMilliseconds) + 80));
            var grip = Grip(group)!;
            Require(targetControl.IsEffectivelyVisible && ReferenceEquals(TopLevel.GetTopLevel(targetControl), window),
                "actual mounted recipient still belongs to the same native window");
            var source = Center(grip);
            var target = Center(targetControl);
            var middle = new Point(source.X, source.Y + (target.Y - source.Y) / 2);
            Require(Math.Abs(target.Y - source.Y) >= 16 && Math.Abs(middle.Y - source.Y) >= 8,
                "actual vertical intermediate displacement exceeds hardware-independent product threshold");
            window.MouseMove(source, RawInputModifiers.None); Pump(30);
            Require(window.InputHitTest(source) is Visual hit && (ReferenceEquals(hit, grip) || grip.IsVisualAncestorOf(hit)),
                "actual mounted grip hit before physical press");
            Require(OwnsHit(targetControl, target), "actual target control hit before physical press");

            IPointer? observedPointer = null;
            var clickCount = 0;
            var sourceOwned = false;
            void ObserveDown(object? sender, PointerPressedEventArgs args)
            {
                observedPointer = args.Pointer;
                clickCount = args.ClickCount;
                sourceOwned = args.Source is Visual original && (ReferenceEquals(original, grip) || grip.IsVisualAncestorOf(original));
            }
            window.AddHandler(InputElement.PointerPressedEvent, ObserveDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            try { window.MouseDown(source, MouseButton.Left, RawInputModifiers.None); }
            finally { window.RemoveHandler(InputElement.PointerPressedEvent, ObserveDown); }
            Console.WriteLine($"native group drag press: doubleTapMs={interval.TotalMilliseconds} clickCount={clickCount} exactSource={sourceOwned} captured={ReferenceEquals(observedPointer?.Captured, grip)} source={source} middle={middle} target={target}");
            Require(clickCount == 1 && sourceOwned && observedPointer is not null && ReferenceEquals(observedPointer!.Captured, grip),
                "distinct actual single physical press is owned and captured by the exact mounted grip");

            // A user first drags along the grip's vertical axis, then across
            // the header/row. Directly jumping diagonally toward the row
            // center could violate the intended vertical-gesture threshold.
            window.MouseMove(middle, RawInputModifiers.LeftMouseButton); Pump(30);
            Console.WriteLine($"native group drag threshold: sourceClass={grip.Classes.Contains("dragSource")} opacity={grip.Opacity} captured={ReferenceEquals(observedPointer!.Captured, grip)}");
            Require(ReferenceEquals(observedPointer!.Captured, grip) && grip.Classes.Contains("dragSource") &&
                Math.Abs(grip.Opacity - 0.45) < 0.01, "pure vertical physical intermediate starts and paints only the owned group drag");
            Require(Center(targetControl) == target && OwnsHit(targetControl, target),
                "actual target geometry remains settled after threshold");
            window.MouseMove(target, RawInputModifiers.LeftMouseButton); Pump(40);
            var otherGrip = Grip(group == "G" ? "H" : "G")!;
            Console.WriteLine($"native group drag target: sourceClass={grip.Classes.Contains("dragSource")} opacity={grip.Opacity} targetClass={otherGrip.Classes.Contains("dragTarget")} targetBrush={otherGrip.BorderBrush} exactTarget={OwnsHit(targetControl, target)} preview={preview}");
            Require(grip.Classes.Contains("dragSource") && Math.Abs(grip.Opacity - 0.45) < 0.01 &&
                otherGrip.Classes.Contains("dragTarget") == preview &&
                (otherGrip.BorderBrush is ISolidColorBrush brush && brush.Color.A != 0) == preview,
                "physical threshold activates only source and exact named-header target preview");
            beforeRelease?.Invoke();
            Require(Center(targetControl) == target && OwnsHit(targetControl, target),
                "actual same mounted target is still hit immediately before physical release");
            if (zeroButtonLastMove)
            {
                // The frozen final move differs from the preceding move;
                // retain the already admitted same mounted target hit region.
                var finalPoint = new Point(target.X + 1, target.Y + 2);
                Require(OwnsHit(targetControl, finalPoint), "distinct final movement remains on the exact admitted mounted target");
                static bool SamePoint(Point actual, Point expected) =>
                    Math.Abs(actual.X - expected.X) < .5 && Math.Abs(actual.Y - expected.Y) < .5;
                static bool NoMouseButtons(PointerPointProperties properties) =>
                    !properties.IsLeftButtonPressed && !properties.IsRightButtonPressed && !properties.IsMiddleButtonPressed &&
                    !properties.IsXButton1Pressed && !properties.IsXButton2Pressed;
                var movedPoints = 0;
                Point? actualMove = null;
                void ObserveMove(object? sender, PointerEventArgs evt)
                {
                    var properties = evt.GetCurrentPoint(window).Properties;
                    var position = evt.GetPosition(window);
                    if (!ReferenceEquals(evt.Pointer, observedPointer) || evt.Pointer.Type != PointerType.Mouse ||
                        !NoMouseButtons(properties) || !SamePoint(position, finalPoint)) return;
                    Require(ReferenceEquals(evt.Pointer.Captured, grip) && evt.KeyModifiers == KeyModifiers.None,
                        "actual zero-button final movement is delivered while exact original captured gesture still exists");
                    actualMove = position;
                    movedPoints++;
                }
                window.AddHandler(InputElement.PointerMovedEvent, ObserveMove, RoutingStrategies.Tunnel, handledEventsToo: true);
                try { window.MouseMove(finalPoint, RawInputModifiers.None); }
                finally { window.RemoveHandler(InputElement.PointerMovedEvent, ObserveMove); }
                Require(movedPoints == 1 && Global(before) && Durable(states),
                    "exact routed zero-button last move alone is not a durable commit");
                Require(ReferenceEquals(observedPointer!.Captured, grip),
                    "retained exact original capture awaits a real release without committing");
                var releasePoint = finalPoint;
                var releaseButton = MouseButton.Left;
                var updateKind = PointerUpdateKind.LeftButtonReleased;
                switch (finalGuard)
                {
                    case "wrong-button":
                        releaseButton = MouseButton.Right;
                        updateKind = PointerUpdateKind.RightButtonReleased;
                        break;
                    case "changed-position":
                        releasePoint = new Point(finalPoint.X + 1, finalPoint.Y + 1);
                        Require(OwnsHit(targetControl, releasePoint), "changed physical coordinate still hits exact same named header");
                        break;
                    case "later-move":
                        var laterPoint = new Point(finalPoint.X + 2, finalPoint.Y + 2);
                        var laterMoves = 0;
                        void ObserveLater(object? sender, PointerEventArgs evt)
                        {
                            if (ReferenceEquals(evt.Pointer, observedPointer) && NoMouseButtons(evt.GetCurrentPoint(window).Properties) &&
                                SamePoint(evt.GetPosition(window), laterPoint)) laterMoves++;
                        }
                        window.AddHandler(InputElement.PointerMovedEvent, ObserveLater, RoutingStrategies.Tunnel, handledEventsToo: true);
                        try { window.MouseMove(laterPoint, RawInputModifiers.None); }
                        finally { window.RemoveHandler(InputElement.PointerMovedEvent, ObserveLater); }
                        Require(laterMoves == 1 && !ReferenceEquals(observedPointer!.Captured, grip) && Global(before) && Durable(states),
                            "a subsequent actual unpressed move without release retires the exact pending gesture");
                        break;
                    case "capture-loss":
                        // Real native pointer capture API on the physically
                        // acquired mouse, not a fabricated capture-lost event.
                        observedPointer!.Capture(null);
                        Require(!ReferenceEquals(observedPointer!.Captured, grip) && Global(before) && Durable(states),
                            "actual capture loss retires without commit");
                        break;
                    case "owner-aba":
                        reader.WriteThreadUiStates([KeyValuePair.Create(g2.ThreadId, states[g2.ThreadId] with { SortIndex = 31 })]);
                        reader.WriteThreadUiStates([KeyValuePair.Create(g2.ThreadId, states[g2.ThreadId])]);
                        Require(Global(before) && Durable(states), "peer ABA restores all values before actual release");
                        break;
                    case "visibility":
                        vm.IsSidebarOpen = false; Pump(100);
                        Require(!ReferenceEquals(observedPointer!.Captured, grip) && Grip("G") is null, "sidebar visibility retires exact native capture");
                        vm.IsSidebarOpen = true; Pump(100);
                        Require(Grip("G") is not null && Global(before) && Durable(states), "visibility ABA retains original durable baseline");
                        break;
                    case "modifier":
                        var competingKeys = 0;
                        void ObserveModifier(object? sender, KeyEventArgs evt)
                        {
                            if (evt.Key == Key.LeftShift) competingKeys++;
                        }
                        window.AddHandler(InputElement.KeyDownEvent, ObserveModifier, RoutingStrategies.Tunnel, handledEventsToo: true);
                        try
                        {
                            window.KeyPress(Key.LeftShift, RawInputModifiers.Shift, PhysicalKey.ShiftLeft, null);
                            window.KeyRelease(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
                        }
                        finally { window.RemoveHandler(InputElement.KeyDownEvent, ObserveModifier); }
                        Require(competingKeys == 1 && !ReferenceEquals(observedPointer!.Captured, grip) &&
                            Global(before) && Durable(states), "actual transient modifier retires pending capture before an otherwise exact release");
                        break;
                    case "fresh-press":
                        var competingPresses = 0;
                        void ObserveCompetingPress(object? sender, PointerPressedEventArgs evt)
                        {
                            if (ReferenceEquals(evt.Pointer, observedPointer) &&
                                evt.GetCurrentPoint(window).Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed &&
                                SamePoint(evt.GetPosition(window), finalPoint)) competingPresses++;
                        }
                        window.AddHandler(InputElement.PointerPressedEvent, ObserveCompetingPress, RoutingStrategies.Tunnel, handledEventsToo: true);
                        try { window.MouseDown(finalPoint, MouseButton.Right, RawInputModifiers.None); }
                        finally { window.RemoveHandler(InputElement.PointerPressedEvent, ObserveCompetingPress); }
                        Require(competingPresses == 1 && !ReferenceEquals(observedPointer!.Captured, grip) &&
                            Global(before) && Durable(states), "actual competing press retires pending capture");
                        window.MouseUp(finalPoint, MouseButton.Right, RawInputModifiers.None); Pump(80);
                        break;
                }
                var releasedPoints = 0;
                var capturedRelease = false;
                void ObserveUp(object? sender, PointerReleasedEventArgs evt)
                {
                    var properties = evt.GetCurrentPoint(window).Properties;
                    var position = evt.GetPosition(window);
                    if (ReferenceEquals(evt.Pointer, observedPointer) && evt.Pointer.Type == PointerType.Mouse &&
                        properties.PointerUpdateKind == updateKind && NoMouseButtons(properties) &&
                        evt.KeyModifiers == KeyModifiers.None && SamePoint(position, releasePoint))
                    {
                        releasedPoints++;
                        capturedRelease = ReferenceEquals(evt.Pointer.Captured, grip) &&
                            evt.InitialPressMouseButton == MouseButton.Left && actualMove is { } moved && position == moved;
                    }
                }
                window.AddHandler(InputElement.PointerReleasedEvent, ObserveUp, RoutingStrategies.Tunnel, handledEventsToo: true);
                try { window.MouseUp(releasePoint, releaseButton, RawInputModifiers.None); }
                finally { window.RemoveHandler(InputElement.PointerReleasedEvent, ObserveUp); }
                Pump(180);
                Require(releasedPoints == 1, "actual physical release update routed through mounted native window exactly once: " + (finalGuard ?? "positive"));
                if (finalGuard is null)
                    Require(capturedRelease, "successful physical Left release is still on the original exact capture and exact zero-move point");
                else
                {
                    Require(!ReferenceEquals(observedPointer!.Captured, grip) && Global(before) && Durable(states),
                        "negative gesture retires before any rank mutation: " + finalGuard);
                    if (releaseButton != MouseButton.Left)
                        window.MouseUp(finalPoint, MouseButton.Left, RawInputModifiers.None);
                }
                var postRelease = reader.ReadThreadUiStates().ToDictionary(pair => pair.Key, pair => pair.Value);
                var postOrder = vm.Threads.Select(thread => thread.ThreadId).ToArray();
                var later = new Point(finalPoint.X + 4, finalPoint.Y + 4);
                window.MouseMove(later, RawInputModifiers.None); Pump(80);
                Require(vm.Threads.Select(thread => thread.ThreadId).SequenceEqual(postOrder) && Durable(postRelease),
                    "later actual unpressed movement cannot duplicate or mutate committed ranks");

            }
            else window.MouseUp(target, MouseButton.Left, RawInputModifiers.None);
            Pump(180);
            Require(!sidebar.GetVisualDescendants().OfType<Border>().Any(item =>
                item.Classes.Contains("dragSource") || item.Classes.Contains("dragTarget")), "release retires preview classes");
            if (finalGuard == "fresh-press")
            {
                // The verified competing right press legitimately opens the
                // ordinary native context menu. Its real light-dismiss plane
                // must be retired before the next independent gesture.
                var popups = window.OpenedPopups.ToArray();
                var menu = popups.Select(popup => popup.Child).OfType<ContextMenu>().SingleOrDefault();
                Require(popups.Length == 1 && menu is { IsOpen: true } &&
                    observedPointer!.Captured is null && Global(before) && Durable(states),
                    "exact sole actual native context menu remains after the fresh-press guard has retired its capture");
                var exactMenu = menu!;
                var host = TopLevel.GetTopLevel(exactMenu) ?? window;
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                (exactMenu.IsOpen ? host : window).KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                WaitFor(() => !exactMenu.IsOpen && window.OpenedPopups.Count() == 0 &&
                    ReferenceEquals(Grip(group), grip) && ReferenceEquals(Header("H"), targetControl) &&
                    OwnsHit(grip, source) && OwnsHit(targetControl, target),
                    "real Escape dismisses exact context menu and restores original mounted source and target hit planes");
                Require(observedPointer!.Captured is null && Global(before) && Durable(states),
                    "ordinary physical menu dismissal preserves the already retired gesture and every durable field");
                Console.WriteLine("Native sidebar pointer 56 fresh-press guard cleanup: actual menu dismissed by physical Escape; original hits, released capture and durable baseline restored.");
            }
        }

        bool OwnsHit(Control control, Point point) => window.InputHitTest(point) is Visual hit &&
            (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));
    }
}
