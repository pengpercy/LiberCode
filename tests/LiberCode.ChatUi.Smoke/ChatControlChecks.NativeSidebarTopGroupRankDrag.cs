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
    internal static void NativeSidebarTopGroupRankDrag()
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string Project = "sidebar-top-rank-drag";
        const string Peer = "sidebar-top-rank-peer";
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
        Require(SidebarActiveGroupDocument.TryRead(document, out var grouped), "exact named group membership document");
        var groupProject = grouped.Projects.Single();
        var gKey = new SidebarActiveGroupFoldKey(Project, groupProject.Groups.Single(group => group.Name == "G").Id);
        var hKey = new SidebarActiveGroupFoldKey(Project, groupProject.Groups.Single(group => group.Name == "H").Id);
        string? fold = SidebarActiveGroupFold.Change(null, Guid.Empty, gKey, collapsed: true)!;
        Require(SidebarActiveGroupFold.TryRead(fold, out var gFold), "seed durable collapsed G");
        store.WriteSetting(SidebarActiveGroupFold.Key, fold);
        var before = new[] { a, pin, b, g1, g2, foreign, h1, settled, c };
        var after = new[] { a, pin, b, h1, g1, foreign, g2, settled, c };
        var top = new[] { g1, pin, g2, a, b, foreign, h1, settled, c };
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
                Header("G") is { IsChecked: false } gHeader && Header("H") is { IsChecked: true } hHeader &&
                OwnsHit(gHeader, Center(gHeader)) && OwnsHit(hHeader, Center(hHeader)) &&
                Grip("G") is not null && Grip("H") is not null &&
                SidebarActiveGroupFold.TryRead(reader.ReadSetting(SidebarActiveGroupFold.Key), out var persistedFold) &&
                persistedFold.Collapsed.SequenceEqual([gKey]) && !VisibleRow(g1.ThreadId) && !VisibleRow(g2.ThreadId) &&
                VisibleRow(h1.ThreadId) && OwnsHit(Row(a.ThreadId), Center(Row(a.ThreadId))) &&
                OwnsHit(Row(pin.ThreadId), Center(Row(pin.ThreadId))) &&
                vm.SidebarActiveGroupSections.Where(section => section.Name is not null).Select(section => section.Name).SequenceEqual(["G", "H"]) &&
                vm.SidebarActiveGroupSections.Single(section => section.Name == "G").Rows.Select(row => row.Thread.ThreadId)
                    .SequenceEqual([g1.ThreadId, g2.ThreadId]) &&
                vm.SidebarActiveGroupSections.Single(section => section.Name == "H").Rows.Select(row => row.Thread.ThreadId)
                    .SequenceEqual([h1.ThreadId]) &&
                vm.SidebarActiveGroupSections.SelectMany(section => section.Rows)
                    .SequenceEqual(vm.VisibleRecentThreads, ReferenceEqualityComparer.Instance) &&
                vm.SidebarActiveGroupSections.First(section => !section.Rows[0].Thread.IsPinned).Rows.Single().Thread.ThreadId == a.ThreadId &&
                Global(before) && Durable(states),
                "exact mounted folded G and expanded H, first ordinary a below pin, complete logical members and durable ranks/folds/drafts");
            Console.WriteLine("native sidebar top marker preflight: existing actual G/H grips and exact first ordinary a beneath pin, ranks/folds/drafts intact");
            Require(Marker() is not null, "native sidebar top marker red: no physical Active top bound above first ordinary row");
            Require(Marker()!.DataContext is SidebarActiveGroupSection first && first.Rows.Single().Thread.ThreadId == a.ThreadId &&
                OwnsHit(Marker()!, Center(Marker()!)) && Center(Row(pin.ThreadId)).Y < Center(Marker()!).Y &&
                Center(Marker()!).Y < Center(Row(a.ThreadId)).Y, "exact mounted marker is after pin and before first ordinary a");

            Drag("G", Marker()!, () =>
            {
                Require(SidebarActiveGroupFold.TryRead(fold, out var held), "exact durable fold at top gesture");
                var changed = SidebarActiveGroupFold.Change(fold, held.Revision, hKey, collapsed: true);
                Require(changed is not null, "valid peer fold revision");
                reader.WriteSetting(SidebarActiveGroupFold.Key, changed!);
                reader.WriteSetting(SidebarActiveGroupFold.Key, fold!);
            }, topPreview: true);
            Require(Global(before) && Durable(states), "peer fold ABA at actual top marker refuses exact ranks");
            Drag("G", Row(pin.ThreadId), null, topPreview: false);
            Require(Global(before) && Durable(states), "actual pinned row is never the Active top marker");
            Drag("G", Row(a.ThreadId), null, topPreview: false);
            Require(Global(before) && Durable(states), "actual ordinary row is never an implicit top marker");

            var topStates = states.ToDictionary(pair => pair.Key, pair => pair.Value);
            topStates[g1.ThreadId] = topStates[g1.ThreadId] with { SortIndex = 0 };
            topStates[g2.ThreadId] = topStates[g2.ThreadId] with { SortIndex = 10 };
            topStates[a.ThreadId] = topStates[a.ThreadId] with { SortIndex = 20 };
            topStates[b.ThreadId] = topStates[b.ThreadId] with { SortIndex = 30 };
            Drag("G", Marker()!, null, topPreview: true);
            Require(Global(top) && Durable(topStates) && Header("G") is { IsChecked: false } && Header("H") is { IsChecked: true } &&
                ReferenceEquals(vm.ActiveThread, active) && vm.ComposerText == "draft:a" && !VisibleRow(g1.ThreadId) && !VisibleRow(g2.ThreadId) &&
                Marker()!.DataContext is SidebarActiveGroupSection firstGroup && firstGroup.Name == "G" &&
                Center(Row(pin.ThreadId)).Y < Center(Marker()!).Y && Center(Marker()!).Y < Center(Header("G")!).Y,
                "real marker drops folded G ahead of first ordinary a, keeps complete hidden order and outsider slots with raw folds/drafts intact");
            Drag("G", Marker()!, null, topPreview: false);
            Require(Global(top) && Durable(topStates), "drag already-first whole group to exact top is a no-op");
            var afterStates = states.ToDictionary(pair => pair.Key, pair => pair.Value);
            afterStates[h1.ThreadId] = afterStates[h1.ThreadId] with { SortIndex = 20 };
            afterStates[g1.ThreadId] = afterStates[g1.ThreadId] with { SortIndex = 30 };
            afterStates[g2.ThreadId] = afterStates[g2.ThreadId] with { SortIndex = 40 };
            Drag("G", Header("H")!, null, topPreview: false, groupPreview: true);
            Require(Global(after) && Durable(afterStates) && Marker()!.DataContext is SidebarActiveGroupSection restoredBound &&
                restoredBound.Rows.Single().Thread.ThreadId == a.ThreadId, "normal named-header move still moves group as one block and restores a as top bound");
            Drag("G", Header("H")!, null, topPreview: false, groupPreview: true);
            Require(Global(before) && Durable(states) && ReferenceEquals(vm.ActiveThread, active) && vm.ComposerText == "draft:a" &&
                Header("G") is { IsChecked: false } && Header("H") is { IsChecked: true },
                "normal reverse restores original exact ranks, fold and draft");
            ClickHeader("G");
            fold = reader.ReadSetting(SidebarActiveGroupFold.Key);
            Require(SidebarActiveGroupFold.TryRead(fold, out var expanded) && expanded.Collapsed.Length == 0 &&
                Header("G") is { IsChecked: true } && Header("H") is { IsChecked: true } &&
                VisibleRow(g1.ThreadId) && VisibleRow(g2.ThreadId) && Center(Row(g1.ThreadId)).Y < Center(Row(g2.ThreadId)).Y &&
                Global(before) && Durable(states), "explicit fold toggle reveals exact original member order after top and reverse");
            Console.WriteLine("Native sidebar group top marker: exact first ordinary bound, physical folded block move, already-first/pinned/row/peer ABA refusal and normal header reverse.");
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
        Border? Marker() => sidebar.GetVisualDescendants().OfType<Border>().SingleOrDefault(border =>
            border.Name == "SidebarActiveGroupTopRankTarget" && border.IsEffectivelyVisible);
        bool VisibleRow(string id) => sidebar.GetVisualDescendants().OfType<Button>().Any(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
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
        void Drag(string group, Control targetControl, Action? beforeRelease, bool topPreview, bool groupPreview = false)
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
            var middle = new Point(source.X, source.Y + (target.Y < source.Y ? -12 : 12));
            Require(Math.Abs(middle.Y - source.Y) >= 8, "real vertical midpoint exceeds threshold even when marker is immediately above source");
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
            Require(clickCount == 1 && sourceOwned && observedPointer is not null && ReferenceEquals(observedPointer.Captured, grip),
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
            var marker = Marker()!;
            var topAvailable = !ReferenceEquals(marker.DataContext, grip.DataContext);
            Console.WriteLine($"native group top target: sourceClass={grip.Classes.Contains("dragSource")} markerAvailable={marker.Classes.Contains("dragAvailable")} markerClass={marker.Classes.Contains("dragTarget")} markerBrush={marker.Background} headerClass={otherGrip.Classes.Contains("dragTarget")} exactTarget={OwnsHit(targetControl, target)}");
            Require(grip.Classes.Contains("dragSource") && Math.Abs(grip.Opacity - 0.45) < 0.01 &&
                marker.Classes.Contains("dragAvailable") == topAvailable &&
                marker.Classes.Contains("dragTarget") == topPreview &&
                (!topPreview || marker.Background is ISolidColorBrush topBrush && topBrush.Color.A != 0) &&
                otherGrip.Classes.Contains("dragTarget") == groupPreview &&
                (otherGrip.BorderBrush is ISolidColorBrush brush && brush.Color.A != 0) == groupPreview,
                "physical threshold paints only the exact Active top marker or named-header target preview");
            beforeRelease?.Invoke();
            Require(Center(targetControl) == target && OwnsHit(targetControl, target),
                "actual same mounted target is still hit immediately before physical release");
            window.MouseUp(target, MouseButton.Left, RawInputModifiers.None); Pump(180);
            Require(!sidebar.GetVisualDescendants().OfType<Border>().Any(item =>
                item.Classes.Contains("dragSource") || item.Classes.Contains("dragTarget") || item.Classes.Contains("dragAvailable")), "release retires preview classes");
        }

        bool OwnsHit(Control control, Point point) => window.InputHitTest(point) is Visual hit &&
            (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));
    }
}
