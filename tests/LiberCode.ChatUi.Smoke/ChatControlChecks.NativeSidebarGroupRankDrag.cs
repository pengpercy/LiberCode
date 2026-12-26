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
    internal static void NativeSidebarGroupRankDrag()
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string Project = "sidebar-rank-drag";
        const string Peer = "sidebar-rank-peer";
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
            Console.WriteLine("Native sidebar group rank drag: pointer short/row/Escape/peer ABA refuse; whole block moves and reverses with exact outsider slots and drafts.");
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
        void Drag(string group, Control targetControl, Action? beforeRelease, bool preview)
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
            Console.WriteLine($"native group drag target: sourceClass={grip.Classes.Contains("dragSource")} opacity={grip.Opacity} targetClass={otherGrip.Classes.Contains("dragTarget")} targetBrush={otherGrip.BorderBrush} exactTarget={OwnsHit(targetControl, target)} preview={preview}");
            Require(grip.Classes.Contains("dragSource") && Math.Abs(grip.Opacity - 0.45) < 0.01 &&
                otherGrip.Classes.Contains("dragTarget") == preview &&
                (otherGrip.BorderBrush is ISolidColorBrush brush && brush.Color.A != 0) == preview,
                "physical threshold activates only source and exact named-header target preview");
            beforeRelease?.Invoke();
            Require(Center(targetControl) == target && OwnsHit(targetControl, target),
                "actual same mounted target is still hit immediately before physical release");
            window.MouseUp(target, MouseButton.Left, RawInputModifiers.None); Pump(180);
            Require(!sidebar.GetVisualDescendants().OfType<Border>().Any(item =>
                item.Classes.Contains("dragSource") || item.Classes.Contains("dragTarget")), "release retires preview classes");
        }

        bool OwnsHit(Control control, Point point) => window.InputHitTest(point) is Visual hit &&
            (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));
    }
}
