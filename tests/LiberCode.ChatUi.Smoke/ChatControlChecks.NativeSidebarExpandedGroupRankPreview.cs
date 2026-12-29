using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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
    // Frozen Sidebar.drag.test.ts:387–405, the bounded lifted-group case.
    // Native requires a second named group and the existing first-Active
    // top marker. This does not claim browser dnd or member-join geometry.
    internal static void NativeSidebarExpandedGroupRankPreview()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "sidebar-expanded-preview", peerProject = "sidebar-expanded-peer";
        using var fixture = new TempInspectorFindDirectory();
        var path = Path.Combine(fixture.Root.FullName, "rank.sqlite");
        using var store = new SqliteOrchestrationEngine(path);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, fixture.Root.CreateSubdirectory("project").FullName);
        store.WriteSetting("project.location:" + peerProject, fixture.Root.CreateSubdirectory("peer").FullName);
        store.WriteSetting(SidebarProjectScope.SettingKey, project);
        var a = Make("a"); var g1 = Make("g1"); var g2 = Make("g2"); var h1 = Make("h1");
        var pin = Make("pin"); var settled = Make("settled");
        var foreign = store.CreateThread(peerProject, "Peer", "foreign", Selection);
        var all = new[] { a, pin, g1, foreign, g2, settled, h1 };
        var states = all.Select((thread, i) => KeyValuePair.Create(thread.ThreadId,
            new ThreadUiState(thread == pin, thread == settled, false, null, true, i * 5, "keep", null)
            { SettledAt = thread == settled ? DateTimeOffset.UtcNow : null })).ToDictionary(pair => pair.Key, pair => pair.Value);
        store.WriteThreadUiStates(states);
        foreach (var thread in all) store.WriteComposerDraft(thread.ThreadId, "draft:" + thread.Title);
        var document = SidebarActiveGroupDocument.SetEnabled(null, Guid.Empty, true)!;
        AddGroup(g1.ThreadId, "G"); AddGroup(g2.ThreadId, "G"); AddGroup(h1.ThreadId, "H");
        store.WriteSetting(SidebarActiveGroupDocument.Key, document);
        var folds = reader.ReadSetting(SidebarActiveGroupFold.Key);
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 650, Height = 920, Content = sidebar };
        try
        {
            vm.SelectThreadCommand.Execute(vm.Threads.Single(thread => thread.ThreadId == a.ThreadId));
            window.Show(); window.Activate(); Pump(300);
            Require(vm.ActiveThread?.ThreadId == a.ThreadId && vm.ComposerText == "draft:a" &&
                Header("G").IsChecked == true && Header("H").IsChecked == true &&
                vm.SidebarActiveGroupSections.Where(section => !section.Rows[0].Thread.IsPinned)
                    .Select(section => section.Name ?? section.Rows[0].Thread.Title).SequenceEqual(["a", "G", "H"]) &&
                vm.SidebarActiveGroupSections.Single(section => section.Name == "G").Rows.Select(row => row.Thread.ThreadId)
                    .SequenceEqual([g1.ThreadId, g2.ThreadId]) &&
                Global(all) && Durable(states),
                "actual shelf contains pinned, adjacent ordinary a, expanded exact G and unrelated H with independent durable ranks");
            Console.WriteLine("native expanded group paint preflight: exact mounted adjacent a/G, two members, unrelated H and independent durable baseline.");

            Drag(remeasure: true, commit: false);
            Require(Global(all) && Durable(states) && vm.ActiveThread?.ThreadId == a.ThreadId,
                "physical Escape, geometry change and release cause no durable rank/membership/draft changes");
            Drag(remeasure: false, commit: true);
            var moved = states.ToDictionary(pair => pair.Key, pair => pair.Value);
            moved[g1.ThreadId] = moved[g1.ThreadId] with { SortIndex = 0 };
            moved[g2.ThreadId] = moved[g2.ThreadId] with { SortIndex = 10 };
            moved[a.ThreadId] = moved[a.ThreadId] with { SortIndex = 20 };
            var after = new[] { g1, pin, g2, foreign, a, settled, h1 };
            Require(Global(after) && Durable(moved) && vm.ActiveThread?.ThreadId == a.ThreadId &&
                vm.ComposerText == "draft:a" && Header("G").IsChecked == true && Header("H").IsChecked == true &&
                vm.SidebarActiveGroupSections.Where(section => !section.Rows[0].Thread.IsPinned)
                    .Select(section => section.Name ?? section.Rows[0].Thread.Title).SequenceEqual(["G", "a", "H"]) &&
                Y(Header("G")) < Y(Row(g1.ThreadId)) && Y(Row(g1.ThreadId)) < Y(Row(g2.ThreadId)) &&
                Y(Row(g2.ThreadId)) < Y(Row(a.ThreadId)),
                "one exact existing top drop commits only ranked active slots, preserves outsider ranks and whole group membership");
            Console.WriteLine("Native expanded group rank preview accepted: measured heading/members move together, stable hit plane, stale layout/Escape clear, actual rank-only drop with durable outsiders.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        ThreadRecord Make(string title) => store.CreateThread(project, "Fixture", title, Selection);
        void AddGroup(string id, string name)
        {
            Require(SidebarActiveGroupDocument.TryRead(document, out var state), "fixture group document");
            document = SidebarActiveGroupDocument.Move(document, state.Revision, project, id, null, name, null)!;
        }
        bool Global(ThreadRecord[] expected) =>
            vm.Threads.Select(thread => thread.ThreadId).SequenceEqual(expected.Select(thread => thread.ThreadId)) &&
            reader.ListThreads().OrderBy(thread => reader.ReadThreadUiStates()[thread.ThreadId].SortIndex)
                .Select(thread => thread.ThreadId).SequenceEqual(expected.Select(thread => thread.ThreadId));
        bool Durable(IReadOnlyDictionary<string, ThreadUiState> expected)
        {
            var actual = reader.ReadThreadUiStates();
            return expected.All(pair => actual.TryGetValue(pair.Key, out var got) && got == pair.Value) &&
                reader.ReadSetting(SidebarActiveGroupDocument.Key) == document && reader.ReadSetting(SidebarActiveGroupFold.Key) == folds &&
                all.All(thread => reader.ReadComposerDraft(thread.ThreadId) == "draft:" + thread.Title) &&
                reader.ReadComposerQueue().Count == 0 && reader.ListThreads().All(thread => thread.Turns.Count == 0);
        }
        ToggleButton Header(string name) => sidebar.GetVisualDescendants().OfType<ToggleButton>().Single(button =>
            button.Name == "SidebarActiveGroupDisclosure" && button.IsEffectivelyVisible && button.DataContext is SidebarActiveGroupSection section && section.Name == name);
        Border Grip(string name) => sidebar.GetVisualDescendants().OfType<Border>().Single(grip =>
            grip.Name == "SidebarActiveGroupRankGrip" && grip.IsEffectivelyVisible && grip.DataContext is SidebarActiveGroupSection section && section.Name == name);
        Border Marker() => sidebar.GetVisualDescendants().OfType<Border>().Single(marker =>
            marker.Name == "SidebarActiveGroupTopRankTarget" && marker.IsEffectivelyVisible);
        Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
            button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
        static ContentPresenter Paint(Button button) => button.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(p => ReferenceEquals(p.TemplatedParent, button) && p.Name == "PART_ContentPresenter");
        Point CenterOf(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        double Y(Control control) => control.TranslatePoint(default, window)!.Value.Y;
        bool OwnsHit(Control control, Point point) => window.InputHitTest(point) is Visual hit &&
            (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));

        void Drag(bool remeasure, bool commit)
        {
            var interval = Application.Current!.PlatformSettings!.GetDoubleTapTime(PointerType.Mouse);
            Require(interval.TotalMilliseconds is > 0 and <= 5000, "native double-click interval is bounded");
            Pump(checked((int)Math.Ceiling(interval.TotalMilliseconds) + 80));
            var grip = Grip("G");
            var marker = Marker();
            var ordinary = Row(a.ThreadId);
            var header = Header("G");
            var first = Row(g1.ThreadId);
            var second = Row(g2.ThreadId);
            var headerGrid = header.GetVisualParent() as Grid ?? throw new InvalidOperationException("missing native header grid");
            var group = headerGrid.GetVisualParent() as StackPanel ?? throw new InvalidOperationException("missing native group panel");
            var ordinaryPanel = marker.GetVisualParent() as StackPanel ?? throw new InvalidOperationException("missing native ordinary panel");
            var outer = group.FindAncestorOfType<ItemsControl>() ?? throw new InvalidOperationException("missing native grouped shelf");
            var ordinaryItems = ordinary.FindAncestorOfType<ItemsControl>() ?? throw new InvalidOperationException("missing native ordinary items");
            var memberItems = first.FindAncestorOfType<ItemsControl>() ?? throw new InvalidOperationException("missing native group items");
            Require(ReferenceEquals(ordinaryPanel.FindAncestorOfType<ItemsControl>(), outer) &&
                ReferenceEquals(ordinaryItems.GetVisualParent(), ordinaryPanel) &&
                ReferenceEquals(memberItems.GetVisualParent(), group) &&
                ReferenceEquals(second.FindAncestorOfType<ItemsControl>(), memberItems) &&
                ordinaryPanel.GetVisualDescendants().OfType<Button>().Where(IsSessionRow).SequenceEqual([ordinary], ReferenceEqualityComparer.Instance) &&
                group.GetVisualDescendants().OfType<Button>().Where(IsSessionRow).SequenceEqual([first, second], ReferenceEqualityComparer.Instance),
                "actual adjacent outer shelf has exactly A and G's same-parent first/last native rows");
            var controls = new Button[] { ordinary, header, first, second };
            var paints = controls.Select(Paint).ToArray();
            var outsiders = new Button[] { Row(pin.ThreadId), Header("H"), Row(h1.ThreadId), sidebar.FindControl<ToggleButton>("SettledShelfHeader")! };
            var source = CenterOf(grip);
            var target = CenterOf(marker);
            var geometry = new Point(source.X, source.Y - 12);
            var oldHeight = ordinary.Height;
            var oldWidth = ordinary.Width;
            Require(target.Y < source.Y - 12 && marker.DataContext is SidebarActiveGroupSection firstSection &&
                firstSection.Rows.Single().Thread.ThreadId == a.ThreadId && OwnsHit(marker, target),
                "actual first-Active marker is exact ordinary a and below pinned, before G");
            var hitPoints = controls.Select(CenterOf).ToArray();
            var basePaint = paints.Select(Y).ToArray();
            window.MouseMove(source, RawInputModifiers.None); Pump(35);
            Require(OwnsHit(grip, source), "actual native group grip hit");
            IPointer? pointer = null; int clickCount = 0;
            void ObserveDown(object? sender, PointerPressedEventArgs args)
            {
                pointer = args.Pointer; clickCount = args.ClickCount;
            }
            window.AddHandler(InputElement.PointerPressedEvent, ObserveDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            try { window.MouseDown(source, MouseButton.Left, RawInputModifiers.None); }
            finally { window.RemoveHandler(InputElement.PointerPressedEvent, ObserveDown); }
            Require(clickCount == 1 && pointer is not null && ReferenceEquals(pointer!.Captured, grip),
                "physical single down captures the exact source grip");
            window.MouseMove(geometry, RawInputModifiers.LeftMouseButton); Pump(40);
            window.MouseMove(target, RawInputModifiers.LeftMouseButton); Pump(60);
            Require(grip.Classes.Contains("dragSource") && marker.Classes.Contains("dragTarget") &&
                ReferenceEquals(pointer!.Captured, grip) && OwnsHit(marker, target) && Global(all) && Durable(states),
                "existing physical rank preview accepted the exact top marker but no durable writes");
            if (paints.All(paint => paint.RenderTransform is null))
            {
                const string red = "native expanded group paint red: accepted exact top target leaves every heading/member paint stationary";
                Console.WriteLine(red);
                throw new InvalidOperationException(red);
            }
            CheckPaint(basePaint, hitPoints, "first measured top preview");
            var gripTip = ToolTip.GetTip(grip);
            var markerTip = ToolTip.GetTip(marker);
            var tipDelay = Math.Max(ToolTip.GetShowDelay(grip), ToolTip.GetShowDelay(marker));
            Require(gripTip is not null && markerTip is not null && tipDelay is > 0 and <= 5000 &&
                !ToolTip.GetServiceEnabled(grip) && !ToolTip.GetServiceEnabled(marker) &&
                !ToolTip.GetIsOpen(grip) && !ToolTip.GetIsOpen(marker),
                "exact captured grip and accepted top marker suppress only passive tooltip service, not tooltip text");
            if (remeasure)
            {
                RunTooltipDwell();
                Require(!ToolTip.GetIsOpen(grip) && !ToolTip.GetIsOpen(marker) &&
                    !ToolTip.GetServiceEnabled(grip) && !ToolTip.GetServiceEnabled(marker) &&
                    Equals(ToolTip.GetTip(grip), gripTip) && Equals(ToolTip.GetTip(marker), markerTip),
                    "actual held top-marker pointer dwell beyond native show delay cannot cover the fixed hit plane");
                CheckPaint(basePaint, hitPoints, "held native tooltip-delay top preview");
                Console.WriteLine("native expanded group paint tooltip: actual captured marker remains popup-free beyond native tooltip show delay, original tooltip text and fixed hits retained.");
            }
            var transforms = paints.Select(paint => paint.RenderTransform).ToArray();
            window.MouseMove(target + new Vector(2, 0), RawInputModifiers.LeftMouseButton); Pump(50);
            Require(paints.Select(paint => paint.RenderTransform).SequenceEqual(transforms, ReferenceEqualityComparer.Instance),
                "same actual top hit reuses the exact measured transform objects");
            if (remeasure)
            {
                var originalActualWidth = ordinary.Bounds.Width;
                // Change the actual fixed A row pitch while the physical capture
                // and target stay. Old projected paint must retire before a
                // fresh pointer move reads the new measured layout.
                ordinary.Height = oldHeight + 8;
                Pump(120);
                Require(ordinary.Bounds.Height == oldHeight + 8 && paints.All(paint => paint.RenderTransform is null) &&
                    OwnsHit(marker, target) && ReferenceEquals(pointer!.Captured, grip) && Durable(states),
                    "changed actual geometry clears all stale paint while retaining existing gesture and unchanged ranks");
                basePaint = paints.Select(Y).ToArray();
                hitPoints = controls.Select(CenterOf).ToArray();
                window.MouseMove(target, RawInputModifiers.LeftMouseButton); Pump(80);
                CheckPaint(basePaint, hitPoints, "remeasured actual top preview");
                Require(!ReferenceEquals(transforms[1], paints[1].RenderTransform),
                    "same actual target after remeasurement has fresh exact transforms");
                ordinary.Height = oldHeight;
                Pump(120);
                Require(paints.All(paint => paint.RenderTransform is null), "restoring actual row geometry retires remeasured preview");
                CheckRestoredLayout(oldHeight, originalActualWidth, "restored actual row height");
                basePaint = paints.Select(Y).ToArray();
                hitPoints = controls.Select(CenterOf).ToArray();
                window.MouseMove(target + new Vector(2, 0), RawInputModifiers.LeftMouseButton); Pump(80);
                CheckPaint(basePaint, hitPoints, "restored actual top preview");
                Console.WriteLine("native expanded group paint remeasurement: old transforms cleared, exact current hit/capture preserved, fresh full-block measured offsets.");
                // Off-axis row width is not an equivalent paint geometry.
                // Real layout change retires the projection; it cannot be
                // reclaimed by the same still-valid actual target until the
                // complete same-parent row widths align again.
                ordinary.Width = ordinary.Bounds.Width - 16;
                Pump(120);
                Require(Math.Abs(ordinary.Bounds.Width - first.Bounds.Width) >= 8 &&
                    paints.All(paint => paint.RenderTransform is null) && OwnsHit(marker, target) &&
                    ReferenceEquals(pointer!.Captured, grip) && Durable(states),
                    "off-axis actual ordinary row geometry immediately retires aligned block paint");
                window.MouseMove(target, RawInputModifiers.LeftMouseButton); Pump(80);
                Require(paints.All(paint => paint.RenderTransform is null) && marker.Classes.Contains("dragTarget") &&
                    Durable(states), "same authorized top target does not claim paint for mismatched actual member widths");
                ordinary.Width = oldWidth;
                Pump(100);
                CheckRestoredLayout(oldHeight, originalActualWidth, "restored actual row width");
                basePaint = paints.Select(Y).ToArray();
                hitPoints = controls.Select(CenterOf).ToArray();
                window.MouseMove(target + new Vector(2, 0), RawInputModifiers.LeftMouseButton); Pump(80);
                CheckPaint(basePaint, hitPoints, "realigned same-parent preview");
                Console.WriteLine("native expanded group paint alignment: actual off-axis width refuses paint while valid target/capture remain, realignment restores measured preview.");
            }
            if (!commit)
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Pump(60);
                Require(paints.All(paint => paint.RenderTransform is null) && !grip.Classes.Contains("dragSource") &&
                    !marker.Classes.Contains("dragTarget") && !ReferenceEquals(pointer!.Captured, grip),
                    "physical Escape synchronously cancels and retires all painted group transforms");
                Require(controls.Select(CenterOf).SequenceEqual(hitPoints) && controls.All(control => OwnsHit(control, CenterOf(control))) &&
                    Paint(ordinary).IsHitTestVisible && Paint(first).IsHitTestVisible && Paint(second).IsHitTestVisible,
                    "all original interactive hit planes return after cancellation");
                Console.WriteLine("native expanded group paint cancel: Escape restores original visual and hit planes with no durable write.");
            }
            else Require(OwnsHit(marker, target) && ReferenceEquals(pointer!.Captured, grip) && Global(all) && Durable(states),
                "exact unchanged existing target authority immediately before physical release");
            window.MouseUp(target, MouseButton.Left, RawInputModifiers.None); Pump(220);
            Require(!sidebar.GetVisualDescendants().OfType<Border>().Any(border => border.Classes.Contains("dragSource") || border.Classes.Contains("dragTarget")) &&
                paints.All(paint => paint.RenderTransform is null), "physical release retires exact preview even if group rows remounted");
            if (commit)
            {
                // The exact successful rank CAS may remount the two section
                // templates. Detached controls no longer own a passive tip
                // binding, but they must not retain the old scoped classes.
                var passiveGrip = Grip("G");
                var passiveMarker = Marker();
                Console.WriteLine($"native expanded group release observation: oldGripAttached={grip.IsAttachedToVisualTree()}; oldGripService={ToolTip.GetServiceEnabled(grip)}; oldGripTip={Equals(ToolTip.GetTip(grip), gripTip)}; oldGripHeld={grip.Classes.Contains("rankHeld")}; oldMarkerAttached={marker.IsAttachedToVisualTree()}; oldMarkerService={ToolTip.GetServiceEnabled(marker)}; oldMarkerTip={Equals(ToolTip.GetTip(marker), markerTip)}; oldMarkerAvailable={marker.Classes.Contains("dragAvailable")}; newGripService={ToolTip.GetServiceEnabled(passiveGrip)}; newMarkerService={ToolTip.GetServiceEnabled(passiveMarker)}");
                Require(!grip.Classes.Contains("rankHeld") && !grip.Classes.Contains("dragSource") &&
                    !marker.Classes.Contains("dragAvailable") && !marker.Classes.Contains("dragTarget") &&
                    (!grip.IsAttachedToVisualTree() || ToolTip.GetServiceEnabled(grip) && Equals(ToolTip.GetTip(grip), gripTip)) &&
                    (!marker.IsAttachedToVisualTree() || ToolTip.GetServiceEnabled(marker) && Equals(ToolTip.GetTip(marker), markerTip)) &&
                    passiveGrip.IsAttachedToVisualTree() && passiveMarker.IsAttachedToVisualTree() &&
                    passiveGrip.DataContext is SidebarActiveGroupSection { Name: "G" } currentGroup &&
                    ReferenceEquals(passiveMarker.DataContext, currentGroup) && currentGroup.IsFirstUnpinnedSection &&
                    ToolTip.GetServiceEnabled(passiveGrip) && ToolTip.GetServiceEnabled(passiveMarker) &&
                    Equals(ToolTip.GetTip(passiveGrip), gripTip) && Equals(ToolTip.GetTip(passiveMarker), markerTip) &&
                    !passiveGrip.Classes.Contains("rankHeld") && !passiveMarker.Classes.Contains("dragAvailable"),
                    "exact released rank gesture retires old scoped tooltip classes and restores the actual mounted passive grip and top marker");
                Console.WriteLine("native expanded group paint tooltip released: exact old suppression retired, current ranked G grip and first marker retain normal tooltip service and same tips.");
            }
            else Require(ToolTip.GetServiceEnabled(grip) && ToolTip.GetServiceEnabled(marker) &&
                Equals(ToolTip.GetTip(grip), gripTip) && Equals(ToolTip.GetTip(marker), markerTip),
                "exact retiring gesture restores passive tooltip service without replacing the original tips");
            if (!commit)
            {
                // Enter a genuinely hit-owned non-tooltip surface first, so
                // no old captured-pointer hover or competing tooltip remains.
                Point? neutral = null;
                Control? neutralOwner = null;
                for (var y = 14; y < window.Bounds.Height && neutral is null; y += 19)
                    for (var x = 14; x < window.Bounds.Width; x += 31)
                    {
                        var point = new Point(x, y);
                        if (window.InputHitTest(point) is not Control hit ||
                            hit.GetSelfAndVisualAncestors().OfType<Control>().Any(control => ToolTip.GetTip(control) is not null))
                            continue;
                        neutral = point;
                        neutralOwner = hit;
                        break;
                    }
                Require(neutral is not null && neutralOwner is not null, "actual neutral sidebar surface has no tooltip");
                window.MouseMove(neutral!.Value, RawInputModifiers.None);
                WaitFor(() => ReferenceEquals(window.InputHitTest(neutral.Value), neutralOwner) && neutralOwner!.IsPointerOver &&
                    !marker.IsPointerOver && !grip.IsPointerOver && !ToolTip.GetIsOpen(marker) && !ToolTip.GetIsOpen(grip) &&
                    !ReferenceEquals(pointer!.Captured, grip), "real pointer leaves both retired rank tooltip owners");
                window.MouseMove(target, RawInputModifiers.None);
                WaitFor(() => OwnsHit(marker, target) && marker.IsPointerOver && !grip.IsPointerOver &&
                    ToolTip.GetServiceEnabled(marker) && !ReferenceEquals(pointer!.Captured, grip),
                    "real passive hover re-enters the exact enabled top marker without capture");
                RunTooltipDwell();
                if (!ToolTip.GetIsOpen(marker))
                    Console.WriteLine($"native passive marker diagnostic: pointerOver={marker.IsPointerOver}; hit={OwnsHit(marker, target)}; captured={ReferenceEquals(pointer!.Captured, grip)}; service={ToolTip.GetServiceEnabled(marker)}; delay={tipDelay}; sameTip={Equals(ToolTip.GetTip(marker), markerTip)}; actualHit={window.InputHitTest(target)?.GetType().Name}");
                Require(ToolTip.GetIsOpen(marker) && ToolTip.GetServiceEnabled(grip) && ToolTip.GetServiceEnabled(marker) &&
                    marker.GetValue(Avalonia.Controls.Diagnostics.ToolTipDiagnostics.ToolTipProperty) is ToolTip { IsEffectivelyVisible: true } shown &&
                    Equals(shown.Content, markerTip) && Equals(ToolTip.GetTip(marker), markerTip) && Global(all) && Durable(states),
                    "actual passive marker hover after cancel opens the same normal tooltip, with no durable writes");
                window.MouseMove(neutral.Value, RawInputModifiers.None);
                WaitFor(() => !marker.IsPointerOver && !ToolTip.GetIsOpen(marker), "physical neutral departure closes passive marker tip");
                window.MouseMove(source, RawInputModifiers.None); Pump(80);
                Require(!ToolTip.GetIsOpen(marker) && OwnsHit(grip, source),
                    "physical pointer departure closes passive marker tip before the next captured drag");
                Console.WriteLine("native expanded group paint tooltip restored: physical passive marker hover reopens same tip after cancellation, and departure closes it before durable drop.");
            }

            void RunTooltipDwell()
            {
                // Existing native smoke helper uses the real dispatcher
                // MainLoop for toolkit timers; render Pump alone is not a
                // reliable timer simulation. Dwell longer than the maximum
                // actual configured native show delay, without moving input.
                for (var elapsed = 0; elapsed < tipDelay + 150; elapsed += 1500) RunTimerLoop();
            }

            static bool IsSessionRow(Button row) => row.IsEffectivelyVisible && row.Classes.Contains("threadRow");

            void CheckRestoredLayout(double height, double width, string detail)
            {
                bool Ready() => ordinary.Bounds.Height == height && ordinary.Bounds.Width == width &&
                    group.IsArrangeValid && headerGrid.IsArrangeValid && controls.All(control => control.IsArrangeValid) &&
                    paints.All(paint => paint.IsArrangeValid && paint.RenderTransform is null) &&
                    ReferenceEquals(pointer!.Captured, grip) && marker.Classes.Contains("dragTarget") &&
                    OwnsHit(marker, target) && Global(all) && Durable(states);
                for (var attempt = 0; attempt < 8 && !Ready(); attempt++) Pump(25);
                Require(Ready(), detail + ": actual restored dimensions, arranged original paint, fixed target/capture and durable baseline");
            }

            void CheckPaint(double[] before, Point[] hit, string detail)
            {
                var ordinaryPitch = Y(group) - Y(ordinary);
                var groupPitch = group.Bounds.Height;
                var expected = new[] { groupPitch, -ordinaryPitch, -ordinaryPitch, -ordinaryPitch };
                bool GeometryAndOwner() => ReferenceEquals(ordinaryPanel.FindAncestorOfType<ItemsControl>(), outer) &&
                    ReferenceEquals(group.FindAncestorOfType<ItemsControl>(), outer) &&
                    ReferenceEquals(first.FindAncestorOfType<ItemsControl>(), memberItems) &&
                    ReferenceEquals(second.FindAncestorOfType<ItemsControl>(), memberItems) &&
                    ordinaryPanel.GetVisualDescendants().OfType<Button>().Where(IsSessionRow).SequenceEqual([ordinary], ReferenceEqualityComparer.Instance) &&
                    group.GetVisualDescendants().OfType<Button>().Where(IsSessionRow).SequenceEqual([first, second], ReferenceEqualityComparer.Instance) &&
                    Math.Abs(ordinary.Bounds.Width - first.Bounds.Width) < .5 && Math.Abs(first.Bounds.Width - second.Bounds.Width) < .5 &&
                    ordinaryPitch >= ordinary.Bounds.Height && groupPitch > first.Bounds.Height + second.Bounds.Height &&
                    paints.Select(paint => paint.RenderTransform).OfType<TranslateTransform>().Select(transform => transform.Y).SequenceEqual(expected) &&
                    paints.Select((paint, index) => Math.Abs(Y(paint) - before[index] - expected[index]) < .5).All(value => value) &&
                    controls.Select(CenterOf).SequenceEqual(hit) &&
                    paints.All(paint => !paint.IsHitTestVisible) && outsiders.Select(Paint).All(paint => paint.RenderTransform is null) &&
                    ReferenceEquals(pointer!.Captured, grip) && marker.Classes.Contains("dragTarget") && OwnsHit(marker, CenterOf(marker)) &&
                    Global(all) && Durable(states);
                bool FixedHits() => controls.All(control => OwnsHit(control, CenterOf(control)));
                // The row's original transparent hit plane is rendered after
                // InvalidateVisual. Observe the actual mounted scene through
                // normal dispatcher/render frames while holding the already
                // accepted real pointer capture, never re-move the pointer.
                // A geometric/ownership failure is never a readiness wait.
                if (GeometryAndOwner() && !FixedHits())
                {
                    ReportHit("before render barrier");
                    using (var frame = window.CaptureRenderedFrame())
                        Require(frame is not null, "native rendered scene for the exact fixed hit plane");
                    for (var attempt = 0; attempt < 8 && GeometryAndOwner() && !FixedHits(); attempt++) Pump(25);
                    ReportHit("after render barrier");
                }
                if (!GeometryAndOwner() || !FixedHits()) ReportHit("strict assertion failed");
                Require(GeometryAndOwner() && FixedHits(), detail + ": actual group heading and both members shift together; ordinary card shifts by measured full group, fixed hit plane/capture/outside rows unchanged");

                void ReportHit(string phase)
                {
                    Console.WriteLine($"group paint hit observation {detail}/{phase}: owner={typeof(WorkspaceSidebar).GetField("_groupRankPaint", hidden)!.GetValue(sidebar) is not null}; capture={ReferenceEquals(pointer!.Captured, grip)}; target={marker.Classes.Contains("dragTarget")}; markerTip={ToolTip.GetIsOpen(marker)}; gripTip={ToolTip.GetIsOpen(grip)}; pitch={ordinaryPitch},{groupPitch}; widths={ordinary.Bounds.Width},{first.Bounds.Width},{second.Bounds.Width}");
                    for (var i = 0; i < controls.Length; i++)
                    {
                        var hitVisual = window.InputHitTest(CenterOf(controls[i])) as Visual;
                        var chain = hitVisual is null ? "<null>" : string.Join(" <- ", hitVisual.GetSelfAndVisualAncestors().Select(visual =>
                            $"{visual.GetType().Name}:{(visual as Control)?.Name}:{(visual as StyledElement)?.DataContext?.GetType().Name}:{visual.Bounds}"));
                        var hitFlag = controls[i].GetType().GetProperty("PreviewHitPlane", hidden)?.GetValue(controls[i]);
                        Console.WriteLine($"group paint hit observation cell={i}; owned={OwnsHit(controls[i], CenterOf(controls[i]))}; flag={hitFlag}; transform={(paints[i].RenderTransform as TranslateTransform)?.Y}; expected={expected[i]}; chain={chain}");
                    }
                }
            }
        }
    }
}
