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
    internal static void NativeSidebarCollapsedGroupRankDrag()
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string Project = "sidebar-collapsed-rank-drag";
        const string Peer = "sidebar-collapsed-rank-peer";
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
        fold = SidebarActiveGroupFold.Change(fold, gFold.Revision, hKey, collapsed: true)!;
        store.WriteSetting(SidebarActiveGroupFold.Key, fold);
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
                Header("G") is { IsChecked: false } gHeader && Header("H") is { IsChecked: false } hHeader &&
                ReferenceEquals(TopLevel.GetTopLevel(gHeader), window) && ReferenceEquals(TopLevel.GetTopLevel(hHeader), window) &&
                OwnsHit(gHeader, Center(gHeader)) && OwnsHit(hHeader, Center(hHeader)) &&
                SidebarActiveGroupFold.TryRead(reader.ReadSetting(SidebarActiveGroupFold.Key), out var persistedFold) &&
                persistedFold.Collapsed.SequenceEqual([gKey, hKey]) && !VisibleRow(g1.ThreadId) && !VisibleRow(g2.ThreadId) && !VisibleRow(h1.ThreadId) &&
                vm.SidebarActiveGroupSections.Where(section => section.Name is not null).Select(section => section.Name).SequenceEqual(["G", "H"]) &&
                vm.SidebarActiveGroupSections.Single(section => section.Name == "G").Rows.Select(row => row.Thread.ThreadId)
                    .SequenceEqual([g1.ThreadId, g2.ThreadId]) &&
                vm.SidebarActiveGroupSections.Single(section => section.Name == "H").Rows.Select(row => row.Thread.ThreadId)
                    .SequenceEqual([h1.ThreadId]) &&
                vm.SidebarActiveGroupSections.SelectMany(section => section.Rows)
                    .SequenceEqual(vm.VisibleRecentThreads, ReferenceEqualityComparer.Instance) &&
                Global(before) && Durable(states),
                "collapsed group rank preflight: physical closed headers, hidden members remain exact logical rows, ranks/drafts/folds durable");
            Console.WriteLine("native collapsed group rank preflight: both actual group headers closed, logical members retained, independent ranks/drafts/folds exact");
            Require(Grip("G") is not null && Grip("H") is not null,
                "native collapsed group rank drag red: complete folded named groups have no mounted grips");

            // A second real SQLite writer changes the exact fold revision and
            // returns its original bytes while a physical rank drag is held.
            Drag("G", Header("H")!, () =>
            {
                Require(SidebarActiveGroupFold.TryRead(fold, out var current), "observe exact persisted folds during held drag");
                var changed = SidebarActiveGroupFold.Change(fold, current.Revision, hKey, collapsed: false);
                Require(changed is not null, "valid peer fold revision with H temporarily expanded");
                reader.WriteSetting(SidebarActiveGroupFold.Key, changed!);
                reader.WriteSetting(SidebarActiveGroupFold.Key, fold!);
            }, true);
            Require(Global(before) && Durable(states) && Header("G") is { IsChecked: false } && Header("H") is { IsChecked: false },
                "peer fold ABA after actual grip threshold refuses rank writes without reopening or selecting");

            var moved = states.ToDictionary(pair => pair.Key, pair => pair.Value);
            moved[h1.ThreadId] = moved[h1.ThreadId] with { SortIndex = 20 };
            moved[g1.ThreadId] = moved[g1.ThreadId] with { SortIndex = 30 };
            moved[g2.ThreadId] = moved[g2.ThreadId] with { SortIndex = 40 };

            Drag("G", Header("H")!, null, true);
            Require(Global(after) && Durable(moved) && Header("G") is { IsChecked: false } && Header("H") is { IsChecked: false } &&
                !VisibleRow(g1.ThreadId) && !VisibleRow(g2.ThreadId) && !VisibleRow(h1.ThreadId) &&
                vm.SidebarActiveGroupSections.Where(section => section.Name is not null).Select(section => section.Name).SequenceEqual(["H", "G"]) &&
                ReferenceEquals(vm.ActiveThread, active) && vm.ComposerText == "draft:a",
                "physical collapsed G after collapsed H moves whole logical members without materializing rows, changing fold bytes or selecting");
            Drag("G", Header("H")!, null, true);
            Require(Global(before) && Durable(states) && Header("G") is { IsChecked: false } && Header("H") is { IsChecked: false } &&
                vm.SidebarActiveGroupSections.Where(section => section.Name is not null).Select(section => section.Name).SequenceEqual(["G", "H"]),
                "reverse physical collapsed drag restores whole exact rank slots and leaves both persisted folds untouched");

            // Explicitly open only H. The different actual source/target fold
            // states must be retained through the movement and its reversal.
            ClickHeader("H");
            fold = reader.ReadSetting(SidebarActiveGroupFold.Key);
            Require(SidebarActiveGroupFold.TryRead(fold, out var hOpen) && hOpen.Collapsed.SequenceEqual([gKey]) &&
                Header("G") is { IsChecked: false } && Header("H") is { IsChecked: true } && VisibleRow(h1.ThreadId) &&
                !VisibleRow(g1.ThreadId) && !VisibleRow(g2.ThreadId) && Grip("G") is not null && Grip("H") is not null,
                "only H disclosure opens; complete folded G remains a valid permitted source");
            Drag("G", Header("H")!, null, true);
            Require(Global(after) && Durable(moved) && Header("G") is { IsChecked: false } && Header("H") is { IsChecked: true } &&
                !VisibleRow(g1.ThreadId) && !VisibleRow(g2.ThreadId) && VisibleRow(h1.ThreadId),
                "folded source crosses expanded target without touching either fold");
            Drag("H", Header("G")!, null, true);
            Require(Global(before) && Durable(states) && Header("G") is { IsChecked: false } && Header("H") is { IsChecked: true } &&
                ReferenceEquals(vm.ActiveThread, active) && vm.ComposerText == "draft:a",
                "expanded source crosses folded target and restores exact order/drafts");

            ClickHeader("G");
            fold = reader.ReadSetting(SidebarActiveGroupFold.Key);
            Require(SidebarActiveGroupFold.TryRead(fold, out var bothOpen) && bothOpen.Collapsed.Length == 0 &&
                Header("G") is { IsChecked: true } && Header("H") is { IsChecked: true } && VisibleRow(g1.ThreadId) && VisibleRow(g2.ThreadId) &&
                Center(Row(g1.ThreadId)).Y < Center(Row(g2.ThreadId)).Y && Global(before) && Durable(states),
                "opening G after real moves shows exact original physical member order and unchanged durable ranks");
            ClickHeader("G");
            fold = reader.ReadSetting(SidebarActiveGroupFold.Key);
            Require(Header("G") is { IsChecked: false } && !VisibleRow(g1.ThreadId), "close exact G again for temporary reveal");
            // Explicit navigation of a folded member intentionally reveals its
            // presentation without updating durable G fold. This projection
            // mismatch has no group-rank authority until reconciled.
            vm.SelectThreadCommand.Execute(vm.Threads.Single(thread => thread.ThreadId == g1.ThreadId));
            Pump(300);
            Require(vm.ActiveThread?.ThreadId == g1.ThreadId && vm.ComposerText == "draft:g1" &&
                Header("G") is { IsChecked: true } && VisibleRow(g1.ThreadId) && VisibleRow(g2.ThreadId) &&
                Grip("G") is null && Grip("H") is null && Global(before) && Durable(states),
                "temporarily revealed folded membership cannot obtain rank gesture authority or change durable folds/ranks");
            Console.WriteLine("Native collapsed sidebar group rank drag: peer fold ABA refusal; folded/folded and mixed whole blocks move/reverse with durable folds and drafts; temporary reveal refuses.");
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
