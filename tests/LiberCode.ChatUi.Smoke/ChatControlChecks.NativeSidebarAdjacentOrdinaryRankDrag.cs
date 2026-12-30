using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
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
    internal static void NativeSidebarAdjacentOrdinaryRankDrag()
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string Project = "sidebar-adjacent-ordinary-rank";
        const string Peer = "sidebar-adjacent-ordinary-peer";
        using var fixture = new TempInspectorFindDirectory();
        var db = Path.Combine(fixture.Root.FullName, "rank.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + Project, fixture.Root.CreateSubdirectory("project").FullName);
        store.WriteSetting("project.location:" + Peer, fixture.Root.CreateSubdirectory("peer").FullName);
        store.WriteSetting(SidebarProjectScope.SettingKey, Project);
        var a = Make("a"); var b = Make("b");
        var g1 = Make("g1"); var g2 = Make("g2"); var g3 = Make("g3"); var g4 = Make("g4");
        var c = Make("c"); var h1 = Make("h1"); var pin = Make("pin"); var settled = Make("settled");
        var foreign = store.CreateThread(Peer, "Peer", "foreign", Selection);
        var all = new[] { a, b, g1, g2, g3, g4, c, h1, pin, settled, foreign };
        var states = all.Select((thread, i) => KeyValuePair.Create(thread.ThreadId,
            new ThreadUiState(thread == pin, thread == settled, false, null, true, i * 10, "literal-branch", null)
            { SettledAt = thread == settled ? DateTimeOffset.UtcNow : null })).ToDictionary(pair => pair.Key, pair => pair.Value);
        states[pin.ThreadId] = states[pin.ThreadId] with { SortIndex = 5 };
        states[foreign.ThreadId] = states[foreign.ThreadId] with { SortIndex = 25 };
        states[settled.ThreadId] = states[settled.ThreadId] with { SortIndex = 75 };
        store.WriteThreadUiStates(states);
        foreach (var thread in all) store.WriteComposerDraft(thread.ThreadId, "draft:" + thread.Title);
        var document = SidebarActiveGroupDocument.SetEnabled(null, Guid.Empty, true)!;
        foreach (var thread in new[] { g1, g2, g3, g4 }) AddGroup(thread.ThreadId, "G");
        AddGroup(h1.ThreadId, "H"); // Existing complete-shelf gate requires a second named group.
        store.WriteSetting(SidebarActiveGroupDocument.Key, document);
        Require(SidebarActiveGroupDocument.TryRead(document, out var grouped), "exact group membership fixture");
        var hKey = new SidebarActiveGroupFoldKey(Project,
            grouped.Projects.Single().Groups.Single(group => group.Name == "H").Id);
        var fold = SidebarActiveGroupFold.Change(null, Guid.Empty, hKey, collapsed: true)!;
        store.WriteSetting(SidebarActiveGroupFold.Key, fold);
        var before = new[] { a, pin, b, g1, foreign, g2, g3, g4, c, h1, settled };
        var after = new[] { a, pin, g1, g2, foreign, g3, g4, b, c, h1, settled };
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", Hidden)!.Invoke(vm.Settings, null);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 650, Height = 1250, Content = sidebar };
        try
        {
            vm.SelectThreadCommand.Execute(vm.Threads.Single(thread => thread.ThreadId == a.ThreadId));
            window.Show(); window.Activate(); Pump(300);
            var active = vm.ActiveThread;
            Require(active?.ThreadId == a.ThreadId && vm.ComposerText == "draft:a" &&
                vm.CanReorderSidebarActiveGroups && Header("G") is { IsChecked: true } &&
                Header("H") is { IsChecked: false } && vm.SidebarActiveGroupSections.Single(section => section.Name == "G")
                    .Rows.Select(row => row.Thread.ThreadId).SequenceEqual(new[] { g1.ThreadId, g2.ThreadId, g3.ThreadId, g4.ThreadId }) &&
                vm.SidebarActiveGroupSections.SelectMany(section => section.Rows)
                    .SequenceEqual(vm.VisibleRecentThreads, ReferenceEqualityComparer.Instance) &&
                new[] { a, b, g1, g2, g3, g4, c }.All(thread => OwnsHit(Row(thread.ThreadId), Center(Row(thread.ThreadId)))) &&
                Global(before) && Durable(states), "actual expanded four-member G, adjacent ordinary a/b/c, second collapsed H and complete durable owner");
            Console.WriteLine("Native adjacent ordinary rank preflight: actual G with four members, a/b/c and immutable owner/rank witnesses.");

            // A later release cannot write after a real peer commit and restoration.
            Drag(b.ThreadId, expectedTarget: true, releaseAction: () =>
            {
                reader.WriteThreadUiStates([KeyValuePair.Create(b.ThreadId, states[b.ThreadId] with { Branch = "peer-changed" })]);
                reader.WriteThreadUiStates([KeyValuePair.Create(b.ThreadId, states[b.ThreadId])]);
            });
            Require(Global(before) && Durable(states) && ReferenceEquals(vm.ActiveThread, active) &&
                vm.ComposerText == "draft:a", "actual peer byte-for-byte rank witness ABA refuses adjacent drop");
            Console.WriteLine("Native adjacent ordinary rank peer ABA guarded: no rank or draft change.");

            // Own members, nonadjacent and first ordinary have no target claim.
            Drag(g1.ThreadId, expectedTarget: false);
            Drag(a.ThreadId, expectedTarget: false);
            Drag(c.ThreadId, expectedTarget: false);
            Require(Global(before) && Durable(states), "own member, nonadjacent/first row and downward row remain inert");
            Drag(b.ThreadId, expectedTarget: true, cancel: true);
            Require(Global(before) && Durable(states), "actual Escape cancellation retains complete shelf and drafts");
            Drag(b.ThreadId, expectedTarget: true, visibilityAba: true);
            Require(Global(before) && Durable(states), "actual ancestor visibility ABA followed by release cannot reuse the retired target");
            Drag(b.ThreadId, expectedTarget: true, sourceVisibilityAba: true);
            Require(Global(before) && Durable(states), "actual source heading visibility ABA followed by release cannot reuse the retired hold");
            Console.WriteLine("Native adjacent ordinary rank cancel: own member, first/nonadjacent/downward targets, Escape and target/source ancestor visibility ABA refuse.");

            var exact = states.ToDictionary(pair => pair.Key, pair => pair.Value);
            exact[g1.ThreadId] = exact[g1.ThreadId] with { SortIndex = 10 };
            exact[g2.ThreadId] = exact[g2.ThreadId] with { SortIndex = 20 };
            exact[g3.ThreadId] = exact[g3.ThreadId] with { SortIndex = 30 };
            exact[g4.ThreadId] = exact[g4.ThreadId] with { SortIndex = 40 };
            exact[b.ThreadId] = exact[b.ThreadId] with { SortIndex = 50 };
            Drag(b.ThreadId, expectedTarget: true);
            Require(Global(after) && Durable(exact) && ReferenceEquals(vm.ActiveThread, active) && vm.ComposerText == "draft:a" &&
                Header("G") is { IsChecked: true } && Header("H") is { IsChecked: false } &&
                Center(Row(a.ThreadId)).Y < Center(Header("G")!).Y &&
                Center(Row(g4.ThreadId)).Y < Center(Row(b.ThreadId)).Y &&
                Center(Row(b.ThreadId)).Y < Center(Row(c.ThreadId)).Y &&
                vm.SidebarActiveGroupSections.Single(section => section.Name == "G").Rows
                    .Select(row => row.Thread.ThreadId).SequenceEqual(new[] { g1.ThreadId, g2.ThreadId, g3.ThreadId, g4.ThreadId }),
                "physical adjacent ordinary drop moves the complete G block before b and nothing else, including peer/outside slots");
            Console.WriteLine("Native adjacent ordinary rank accepted: leading-edge target b, one rank-only permutation, physical release, independent SQLite and drafts.");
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
            return actual.Count == expected.Count && expected.All(pair => actual.TryGetValue(pair.Key, out var value) && value == pair.Value) &&
                reader.ReadSetting(SidebarActiveGroupDocument.Key) == document && reader.ReadSetting(SidebarActiveGroupFold.Key) == fold &&
                all.All(thread => reader.ReadComposerDraft(thread.ThreadId) == "draft:" + thread.Title) &&
                reader.ReadComposerQueue().Count == 0 && reader.ListThreads().All(thread => thread.Turns.Count == 0);
        }
        ToggleButton? Header(string name) => sidebar.GetVisualDescendants().OfType<ToggleButton>().SingleOrDefault(button =>
            button.Name == "SidebarActiveGroupDisclosure" && button.IsEffectivelyVisible &&
            button.DataContext is SidebarActiveGroupSection section && section.Name == name);
        Border Grip() => sidebar.GetVisualDescendants().OfType<Border>().Single(grip =>
            grip.Name == "SidebarActiveGroupRankGrip" && grip.IsEffectivelyVisible &&
            grip.DataContext is SidebarActiveGroupSection section && section.Name == "G");
        Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row &&
            row.Thread.ThreadId == id);
        Point Center(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        bool OwnsHit(Control control, Point point) => window.InputHitTest(point) is Visual hit &&
            (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));

        void Drag(string id, bool expectedTarget, Action? releaseAction = null, bool cancel = false, bool visibilityAba = false, bool sourceVisibilityAba = false)
        {
            var interval = Application.Current!.PlatformSettings!.GetDoubleTapTime(PointerType.Mouse);
            Require(interval.TotalMilliseconds is > 0 and <= 5000, "actual platform double-click interval");
            Pump(checked((int)Math.Ceiling(interval.TotalMilliseconds) + 85));
            var grip = Grip();
            var recipient = Row(id);
            var header = (Grid)grip.GetVisualParent()!;
            var source = Center(grip);
            var target = Center(recipient);
            var headerTop = header.TranslatePoint(default, window)!.Value.Y;
            var offset = source.Y - headerTop;
            var middle = new Point(source.X, source.Y + (target.Y < source.Y ? -12 : 12));
            Require(OwnsHit(recipient, target) && offset >= 0 && offset <= header.Bounds.Height &&
                ToolTip.GetServiceEnabled(recipient), "actual recipient and source heading geometry");
            window.MouseMove(source, RawInputModifiers.None); Pump(30);
            Require(OwnsHit(grip, source), "physical G grip hit before press");
            IPointer? pointer = null;
            var count = 0;
            var sourceOwned = false;
            void ObserveDown(object? sender, PointerPressedEventArgs args)
            {
                pointer = args.Pointer;
                count = args.ClickCount;
                sourceOwned = args.Source is Visual visual && (ReferenceEquals(visual, grip) || grip.IsVisualAncestorOf(visual));
            }
            window.AddHandler(InputElement.PointerPressedEvent, ObserveDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            try { window.MouseDown(source, MouseButton.Left, RawInputModifiers.None); }
            finally { window.RemoveHandler(InputElement.PointerPressedEvent, ObserveDown); }
            Require(count == 1 && sourceOwned && ReferenceEquals(pointer?.Captured, grip), "one real held group grip press");
            window.MouseMove(middle, RawInputModifiers.LeftMouseButton); Pump(30);
            Require(ReferenceEquals(pointer!.Captured, grip) && grip.Classes.Contains("dragSource") &&
                !ToolTip.GetServiceEnabled(grip) && !ToolTip.GetIsOpen(grip), "real vertical threshold, exact capture and source tooltip suppression");

            if (expectedTarget)
            {
                // The pointer lies in b, but the dragged heading's leading edge
                // has not yet crossed b's midpoint. No target is admitted.
                var below = new Point(target.X, target.Y + offset + 2);
                Require(OwnsHit(recipient, below) && below.Y - offset > target.Y,
                    "measured lower point is within b but heading leading edge has not crossed its midpoint");
                window.MouseMove(below, RawInputModifiers.LeftMouseButton); Pump(30);
                Require(!recipient.Classes.Contains("dragTarget") && ToolTip.GetServiceEnabled(recipient) &&
                    ReferenceEquals(pointer.Captured, grip), "below-midpoint heading does not claim b");
            }
            window.MouseMove(target, RawInputModifiers.LeftMouseButton); Pump(45);
            // OLD must prove the actual mounted missing-target condition,
            // not merely throw an assertion that the strict runner cannot
            // match as an exact standalone marker. No unrelated failure may
            // count as this expected red.
            Require(ReferenceEquals(pointer.Captured, grip) && Center(recipient) == target &&
                OwnsHit(recipient, target) && Global(before) && Durable(states),
                "adjacent rank marker precondition: exact physical hit/capture and unchanged independent rank/durable owner");
            if (expectedTarget && !recipient.Classes.Contains("dragTarget") &&
                ToolTip.GetServiceEnabled(recipient) && ReferenceEquals(pointer.Captured, grip) &&
                Center(recipient) == target && OwnsHit(recipient, target) && Global(before) && Durable(states))
                Console.WriteLine("native adjacent ordinary rank OLD red: the physical G leading edge crossing b's midpoint must admit only b while no rank is written");
            Require(recipient.Classes.Contains("dragTarget") == expectedTarget &&
                ToolTip.GetServiceEnabled(recipient) != expectedTarget &&
                (!expectedTarget || !ToolTip.GetIsOpen(recipient)) && ReferenceEquals(pointer.Captured, grip) &&
                Center(recipient) == target && OwnsHit(recipient, target) && Global(before) && Durable(states),
                "native adjacent ordinary rank OLD red: the physical G leading edge crossing b's midpoint must admit only b while no rank is written");
            if (expectedTarget)
            {
                Pump(750);
                var paint = recipient.GetVisualDescendants().OfType<ContentPresenter>().Single(item =>
                    item.Name == "PART_ContentPresenter" && ReferenceEquals(item.TemplatedParent, recipient));
                Require(recipient.Classes.Contains("dragTarget") && !ToolTip.GetIsOpen(recipient) &&
                    recipient.TryFindResource("HoverBrush", recipient.ActualThemeVariant, out var resource) &&
                    resource is ISolidColorBrush expected && paint.Background is ISolidColorBrush actual &&
                    actual.Color == expected.Color && actual.Color.A != 0 && paint.RenderTransform is null &&
                    OwnsHit(recipient, target) && Center(recipient) == target && ReferenceEquals(pointer.Captured, grip),
                    "held b retains mounted themed highlight and exact hit geometry beyond ordinary tooltip delay");
            }
            releaseAction?.Invoke();
            if (cancel)
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Pump(30);
                Require(!grip.Classes.Contains("dragSource") && !recipient.Classes.Contains("dragTarget") &&
                    ToolTip.GetServiceEnabled(recipient) && !ReferenceEquals(pointer.Captured, grip),
                    "Escape retires actual captured group and adjacent highlight");
            }
            if (visibilityAba)
            {
                var rows = recipient.FindAncestorOfType<ItemsControl>()!;
                Require(rows.IsEffectivelyVisible && recipient.IsVisible, "actual visible target ancestor before ABA");
                rows.SetCurrentValue(Visual.IsVisibleProperty, false);
                Pump(40);
                Require(!recipient.IsEffectivelyVisible && recipient.IsVisible && !grip.Classes.Contains("dragSource") &&
                    !recipient.Classes.Contains("dragTarget") && !ReferenceEquals(pointer.Captured, grip),
                    "hiding only mounted target ancestor synchronously retires captured rank intent");
                rows.SetCurrentValue(Visual.IsVisibleProperty, true);
                Pump(80);
                Require(ReferenceEquals(Row(id), recipient) && Center(recipient) == target && OwnsHit(recipient, target) &&
                    ToolTip.GetServiceEnabled(recipient) && !recipient.Classes.Contains("dragTarget"),
                    "same target returns with the same geometry but no prior drag receipt can be used");
            }
            if (sourceVisibilityAba)
            {
                Require(header.IsEffectivelyVisible && grip.IsVisible, "actual visible source heading ancestor before ABA");
                header.SetCurrentValue(Visual.IsVisibleProperty, false);
                Pump(40);
                Require(!grip.IsEffectivelyVisible && grip.IsVisible && !grip.Classes.Contains("dragSource") &&
                    !recipient.Classes.Contains("dragTarget") && !ReferenceEquals(pointer.Captured, grip),
                    "hiding only mounted source ancestor synchronously retires captured rank intent");
                header.SetCurrentValue(Visual.IsVisibleProperty, true);
                Pump(80);
                Require(ReferenceEquals(Grip(), grip) && Center(grip) == source && Center(recipient) == target &&
                    OwnsHit(grip, source) && OwnsHit(recipient, target) && ToolTip.GetServiceEnabled(grip) &&
                    ToolTip.GetServiceEnabled(recipient) && !recipient.Classes.Contains("dragTarget"),
                    "same source and target return with same geometry but no prior rank hold can be reused");
            }
            window.MouseUp(target, MouseButton.Left, RawInputModifiers.None); Pump(180);
            Require(!sidebar.GetVisualDescendants().OfType<Control>().Any(control =>
                control.Classes.Contains("dragSource") || control.Classes.Contains("dragTarget") || control.Classes.Contains("dragAvailable")) &&
                ToolTip.GetServiceEnabled(Row(id)) && !ReferenceEquals(pointer.Captured, grip),
                "release restores ordinary tooltip service and retires every held preview");
        }
    }
}
