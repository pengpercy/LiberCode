using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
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
    // Frozen Sidebar.logic.test.ts:640 case "under a heading": an ordinary
    // immediately preceding a named group becomes its first member, without
    // moving existing ranks even though the visual heading changes position.
    internal static void NativeSidebarAdjacentHeadingJoin()
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "sidebar-adjacent-heading";
        const string peerProject = "sidebar-adjacent-heading-peer";
        using var fixture = new TempInspectorFindDirectory();
        var path = Path.Combine(fixture.Root.FullName, "heading.sqlite");
        using var store = new SqliteOrchestrationEngine(path);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, fixture.Root.CreateSubdirectory("project").FullName);
        store.WriteSetting("project.location:" + peerProject, fixture.Root.CreateSubdirectory("peer").FullName);
        store.WriteSetting(SidebarProjectScope.SettingKey, project);
        ThreadRecord Make(string title) => store.CreateThread(project, "Heading fixture", title, Selection);
        var a = Make("a"); var g1 = Make("g1"); var g2 = Make("g2"); var b = Make("b");
        var h1 = Make("h1"); var c = Make("c"); var pin = Make("pin"); var settled = Make("settled");
        var foreign = store.CreateThread(peerProject, "Foreign fixture", "foreign", Selection);
        var all = new[] { a, pin, g1, g2, foreign, b, settled, h1, c };
        var states = all.Select((thread, index) => KeyValuePair.Create(thread.ThreadId,
            new ThreadUiState(thread == pin, thread == settled, false, null, true, index * 10, "literal-branch", null)
            { SettledAt = thread == settled ? DateTimeOffset.UtcNow : null })).ToDictionary(pair => pair.Key, pair => pair.Value);
        store.WriteThreadUiStates(states);
        foreach (var thread in all) store.WriteComposerDraft(thread.ThreadId, "draft:" + thread.Title);
        var initial = SidebarActiveGroupDocument.SetEnabled(null, Guid.Empty, true)!;
        Add(g1.ThreadId, "G"); Add(g2.ThreadId, "G"); Add(h1.ThreadId, "H");
        store.WriteSetting(SidebarActiveGroupDocument.Key, initial);
        Require(SidebarActiveGroupDocument.TryRead(initial, out var initialDocument), "actual durable grouping fixture");
        var group = initialDocument.Projects.Single();
        var g = group.Groups.Single(item => item.Name == "G").Id;
        var h = group.Groups.Single(item => item.Name == "H").Id;
        var fold = SidebarActiveGroupFold.Change(null, Guid.Empty, new SidebarActiveGroupFoldKey(project, h), true)!;
        store.WriteSetting(SidebarActiveGroupFold.Key, fold);
        var baselineOrder = new[] { a, g1, g2, b, h1, c }.Select(record => record.ThreadId).ToArray();
        var vm = new MainWindowViewModel(store) { IsSidebarOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", Hidden)!.Invoke(vm.Settings, null);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 650, Height = 940, Content = sidebar };
        IDataTransfer? payload = null;
        TaskCompletionSource<DragDropEffects>? pending = null;
        Point? priorPress = null;
        Point last = default;
        typeof(WorkspaceSidebar).GetProperty("SessionDragTransport", Hidden)!.SetValue(sidebar,
            (Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>>)((_, transfer, _) =>
            {
                payload = transfer;
                pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return pending.Task;
            }));
        try
        {
            vm.SelectThreadCommand.Execute(vm.Threads.Single(record => record.ThreadId == b.ThreadId));
            window.Show(); window.Activate(); Pump(300);
            var active = vm.ActiveThread;
            Require(active?.ThreadId == b.ThreadId && vm.ComposerText == "draft:b" &&
                vm.CanReorderSidebarActiveGroups && Header("G") is { IsChecked: true } gHeader &&
                Header("H") is { IsChecked: false } && OwnsHit(gHeader, Center(gHeader)) &&
                OwnsHit(Row(a.ThreadId), Center(Row(a.ThreadId))) &&
                vm.SidebarActiveGroupSections.SelectMany(section => section.Rows).Where(row => !row.Thread.IsPinned)
                    .Select(row => row.Thread.ThreadId).SequenceEqual(baselineOrder) &&
                vm.SidebarActiveGroupSections.Single(section => section.Name == "G").Rows.Select(row => row.Thread.ThreadId)
                    .SequenceEqual([g1.ThreadId, g2.ThreadId]) &&
                vm.SidebarActiveGroupSections.Single(section => section.Name == "H").Rows.Select(row => row.Thread.ThreadId)
                    .SequenceEqual([h1.ThreadId]) && Durable(initial),
                "preflight complete ranked one-project shelf, real G/H headings, independent ranks/folds/member/draft bytes");
            var first = Begin(a.ThreadId);
            Require(OwnsHit(Header("G"), Center(Header("G"))) && pending is { Task.IsCompleted: false } && Durable(initial),
                "preflight physical row press and captured native transport own exact target disclosure without a write");
            Console.WriteLine("native sidebar adjacent heading join preflight: exact ranked local ordinary a, uncollapsed G, folded H, live pointer transport, independent SQLite unchanged");
            var over = Dispatch(DragDrop.DragOverEvent, Header("G"), first);
            Require(over.Handled && over.DragEffects == DragDropEffects.Move,
                "native sidebar adjacent heading join red: the exact preceding ordinary row has no group-heading drop target");
            Require(Header("G").Classes.Contains("sidebarGroupJoinTarget") && Durable(initial), "preview paints only target heading");
            var unrelated = new DataTransfer();
            unrelated.Add(DataTransferItem.Create(DataFormat.Text, "Unrelated synthetic text drag"));
            var unrelatedOver = Dispatch(DragDrop.DragOverEvent, Header("G"), unrelated, traceUnrelated: true);
            var unrelatedDrop = Dispatch(DragDrop.DropEvent, Header("G"), unrelated, traceUnrelated: true);
            Require(!unrelatedOver.Handled && unrelatedOver.DragEffects == DragDropEffects.Move &&
                !unrelatedDrop.Handled && unrelatedDrop.DragEffects == DragDropEffects.Move &&
                Header("G").Classes.Contains("sidebarGroupJoinTarget") && Durable(initial),
                "ordinary unrelated text is not claimed by app-session heading handlers or allowed to retire the actual preview");
            Console.WriteLine("native sidebar adjacent heading join incoming effects: unrelated mounted over/drop retain seeded Move and unhandled; actual preview unchanged.");
            Dispatch(DragDrop.DragLeaveEvent, Header("G"), first);
            Require(!Header("G").Classes.Contains("sidebarGroupJoinTarget") && Durable(initial), "leave clears preview and preserves membership");
            Require(Dispatch(DragDrop.DragOverEvent, Header("G"), first).DragEffects == DragDropEffects.Move,
                "same exact mounted target can preview again");
            End();
            Require(!Header("G").Classes.Contains("sidebarGroupJoinTarget") && Durable(initial), "cancel clears preview and never writes");
            var endedOver = Dispatch(DragDrop.DragOverEvent, Header("G"), first);
            var endedDrop = Dispatch(DragDrop.DropEvent, Header("G"), first);
            Require(endedOver.Handled && endedOver.DragEffects == DragDropEffects.None &&
                endedDrop.Handled && endedDrop.DragEffects == DragDropEffects.None && Durable(initial),
                "ended app-session drag explicitly refuses Move and cannot mutate membership");

            // A native drag transport may survive a visual ABA. Reusing the
            // same target/header instance and same durable document cannot
            // restore that earlier receipt, even with a fresh DragOver.
            var detached = Begin(a.ThreadId);
            Require(Dispatch(DragDrop.DragOverEvent, Header("G"), detached).DragEffects == DragDropEffects.Move &&
                Header("G").Classes.Contains("sidebarGroupJoinTarget"), "exact pending heading offer before sidebar detach");
            window.Content = null; Pump(80);
            Require(!sidebar.IsAttachedToVisualTree() && pending is { Task.IsCompleted: false },
                "physical sidebar detached while original drag transport remains pending");
            window.Content = sidebar; window.Activate(); Pump(180);
            Require(sidebar.IsAttachedToVisualTree() && window.IsActive && vm.CanReorderSidebarActiveGroups &&
                pending is { Task.IsCompleted: false }, "same sidebar and same durable owners remount before native transport returns");
            RefuseRetired(detached, "whole sidebar detach/remount");
            End();

            var headerVisit = Begin(a.ThreadId);
            var exactHeader = Header("G");
            Require(Dispatch(DragDrop.DragOverEvent, exactHeader, headerVisit).DragEffects == DragDropEffects.Move &&
                exactHeader.GetVisualParent() is Grid && exactHeader.Classes.Contains("sidebarGroupJoinTarget"),
                "exact pending heading offer before target alone detaches");
            var parent = (Grid)exactHeader.GetVisualParent()!;
            var position = parent.Children.IndexOf(exactHeader);
            var headerOwner = exactHeader.DataContext;
            parent.Children.Remove(exactHeader); Pump(80);
            Require(!exactHeader.IsAttachedToVisualTree() && sidebar.IsAttachedToVisualTree() &&
                pending is { Task.IsCompleted: false }, "only exact target detached while owner/transport remain");
            parent.Children.Insert(position, exactHeader); Pump(180);
            Require(ReferenceEquals(Header("G"), exactHeader) && ReferenceEquals(exactHeader.DataContext, headerOwner) &&
                exactHeader.IsAttachedToVisualTree() && pending is { Task.IsCompleted: false },
                "same exact target header with identical data context remounts while gesture still pending");
            RefuseRetired(headerVisit, "target header detach/remount");
            End();

            var hiddenVisit = Begin(a.ThreadId);
            var hidden = Header("G");
            Require(Dispatch(DragDrop.DragOverEvent, hidden, hiddenVisit).DragEffects == DragDropEffects.Move,
                "exact pending heading offer before effective visibility ABA");
            // Hide the actual mounted parent, not the header itself. The
            // same header's own IsVisible stays true throughout, proving that
            // retiring the ancestor visibility claim is essential.
            var visibilityParent = (Grid)hidden.GetVisualParent()!;
            var visibilityOwner = hidden.DataContext;
            Require(hidden.IsVisible && visibilityParent.IsEffectivelyVisible &&
                ReferenceEquals(visibilityParent.DataContext, visibilityOwner), "exact ancestor starts mounted and visible");
            visibilityParent.SetCurrentValue(Visual.IsVisibleProperty, false); Pump(60);
            Require(hidden.IsVisible && !hidden.IsEffectivelyVisible && !visibilityParent.IsVisible &&
                ReferenceEquals(hidden.GetVisualParent(), visibilityParent) && hidden.IsAttachedToVisualTree() &&
                pending is { Task.IsCompleted: false }, "same heading is effectively hidden by its mounted ancestor while transport is pending");
            visibilityParent.SetCurrentValue(Visual.IsVisibleProperty, true); Pump(140);
            Require(ReferenceEquals(hidden, Header("G")) && ReferenceEquals(hidden.GetVisualParent(), visibilityParent) &&
                ReferenceEquals(hidden.DataContext, visibilityOwner) && hidden.IsVisible && hidden.IsEffectivelyVisible &&
                pending is { Task.IsCompleted: false }, "same ancestor and header visible again before transport ends");
            RefuseRetired(hiddenVisit, "mounted ancestor visibility ABA");
            End();
            Console.WriteLine("native sidebar adjacent heading join retired effects: ended and remounted app-session routes handled None; unrelated text untouched.");

            // Read the actual native complete-shelf scope (no manufactured
            // DB witness). The old executable compiles without the new API;
            // purpose separation is a final-only assertion after real red.
            var scope = typeof(MainWindowViewModel).GetMethod("ReadSidebarGroupRankScope", Hidden)!.Invoke(vm, null)!;
            object Scope(string name) => scope.GetType().GetProperty(name)!.GetValue(scope)!;
            var activeRows = (SidebarSnoozeTarget[])Scope("Active");
            var globalRanks = (SqliteOrchestrationEngine.SidebarGroupRankOrderEntry[])Scope("GlobalRanks");
            var foldState = (SidebarActiveGroupFoldState)Scope("Folds");
            var location = (string)((ProjectOption)Scope("Project")).Location;
            var joinCapture = typeof(SqliteOrchestrationEngine).GetMethod("CaptureAdjacentSidebarGroupHeadingJoin")!;
            var joinCommit = typeof(SqliteOrchestrationEngine).GetMethod("TryCommitAdjacentSidebarGroupHeadingJoin")!;
            SqliteOrchestrationEngine.SidebarGroupRankDrag? CaptureJoin(string id, Guid target) =>
                (SqliteOrchestrationEngine.SidebarGroupRankDrag?)joinCapture.Invoke(store,
                    [project, location, initialDocument, target, id, activeRows, globalRanks, foldState.Revision, foldState.Collapsed]);
            bool CommitJoin(SqliteOrchestrationEngine.SidebarGroupRankDrag receipt, string id) =>
                (bool)joinCommit.Invoke(store, [receipt, id])!;
            using (var nonAdjacent = CaptureJoin(b.ThreadId, g))
            using (var foldedTarget = CaptureJoin(b.ThreadId, h))
                Require(nonAdjacent is null && foldedTarget is null,
                    "Core independently refuses a nonadjacent source and adjacent-but-folded target");
            using (var rankReceipt = store.CaptureSidebarGroupRankDrag(project, location, initialDocument, g,
                       activeRows, globalRanks, foldState.Revision, foldState.Collapsed))
                Require(rankReceipt is not null && !CommitJoin(rankReceipt, a.ThreadId) &&
                    store.TryCommitSidebarGroupRankDrag(rankReceipt, h) is null,
                    "rank-only intent cannot be turned into membership authority or replayed");
            using (var joinReceipt = CaptureJoin(a.ThreadId, g))
                Require(joinReceipt is not null && store.TryCommitSidebarGroupRankDrag(joinReceipt, h) is null &&
                    !CommitJoin(joinReceipt, a.ThreadId), "membership-only intent cannot be used for rank writes or replayed");
            using (var wrongMember = CaptureJoin(a.ThreadId, g))
                Require(wrongMember is not null && !CommitJoin(wrongMember, b.ThreadId) &&
                    !CommitJoin(wrongMember, a.ThreadId) && Durable(initial), "membership intent binds exact source ID and is single-use");

            var stale = Begin(a.ThreadId);
            var wrong = Dispatch(DragDrop.DragOverEvent, Header("H"), stale);
            Require(wrong.DragEffects == DragDropEffects.None && !Header("H").Classes.Contains("sidebarGroupJoinTarget") &&
                Durable(initial), "nonadjacent folded heading cannot adopt preceding row");
            Require(Dispatch(DragDrop.DragOverEvent, Header("G"), stale).DragEffects == DragDropEffects.Move,
                "correct exact named target still previews");
            var altered = SidebarActiveGroupDocument.Rename(initial, initialDocument.Revision, project, g, "Peer renamed")!;
            reader.WriteSetting(SidebarActiveGroupDocument.Key, altered);
            reader.WriteSetting(SidebarActiveGroupDocument.Key, initial);
            Require(Dispatch(DragDrop.DropEvent, Header("G"), stale).DragEffects == DragDropEffects.None && Durable(initial),
                "real two-connection document ABA retires this gesture without a partial write");
            End();

            var fresh = Begin(a.ThreadId);
            Require(Dispatch(DragDrop.DragOverEvent, Header("G"), fresh).DragEffects == DragDropEffects.Move && Durable(initial),
                "fresh real drag previsualizes only adjacent group membership");
            Require(Dispatch(DragDrop.DropEvent, Header("G"), fresh).DragEffects == DragDropEffects.Move,
                "exact dropped row joins G through native header route");
            End();
            var updated = reader.ReadSetting(SidebarActiveGroupDocument.Key)!;
            Require(SidebarActiveGroupDocument.TryRead(updated, out var result) && result.Revision != initialDocument.Revision &&
                result.Projects.Single().Groups.SequenceEqual(group.Groups) &&
                result.Projects.Single().Members.Where(member => member.ThreadId != a.ThreadId).SequenceEqual(group.Members) &&
                result.Projects.Single().Members.Single(member => member.ThreadId == a.ThreadId).GroupId == g &&
                vm.SidebarActiveGroupSections.Single(section => section.Name == "G").Rows.Select(row => row.Thread.ThreadId)
                    .SequenceEqual([a.ThreadId, g1.ThreadId, g2.ThreadId]) &&
                vm.SidebarActiveGroupSections.SelectMany(section => section.Rows).Where(row => !row.Thread.IsPinned)
                    .Select(row => row.Thread.ThreadId).SequenceEqual(baselineOrder) &&
                !Header("G").Classes.Contains("sidebarGroupJoinTarget") && Header("G").IsChecked == true &&
                Header("H").IsChecked == false && ReferenceEquals(active, vm.ActiveThread) && vm.ComposerText == "draft:b" &&
                Durable(updated), "actual membership-only change keeps exact rank slots, folds, original groups, unrelated rows, all drafts and active editor intact");
            Console.WriteLine("native sidebar adjacent heading join accepted: physical row drag, exact mounted expanded adjacent heading, cancel and peer ABA refusal, only group membership committed with ranks/folds/drafts unchanged");
        }
        finally
        {
            pending?.TrySetResult(DragDropEffects.None);
            Pump(50);
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", Hidden)!.Invoke(vm, null);
        }

        void Add(string id, string name)
        {
            Require(SidebarActiveGroupDocument.TryRead(initial, out var document), "fixture grouping state");
            initial = SidebarActiveGroupDocument.Move(initial, document.Revision, project, id, null, name, null)!;
        }
        bool Durable(string document) => reader.ReadSetting(SidebarActiveGroupDocument.Key) == document &&
            reader.ReadSetting(SidebarActiveGroupFold.Key) == fold &&
            all.Select(record => record.ThreadId).SequenceEqual(vm.Threads.Select(record => record.ThreadId)) &&
            reader.ReadThreadUiStates().Count == states.Count && states.All(pair =>
                reader.ReadThreadUiStates().TryGetValue(pair.Key, out var actual) && actual == pair.Value) &&
            reader.ListThreads().Count == all.Length && reader.ListThreads().All(record => record.Turns.Count == 0 &&
                reader.ReadComposerDraft(record.ThreadId) == "draft:" + record.Title) &&
            reader.ReadComposerQueue().Count == 0;
        ToggleButton Header(string name) => sidebar.GetVisualDescendants().OfType<ToggleButton>().Single(header =>
            header.Name == "SidebarActiveGroupDisclosure" && header.IsEffectivelyVisible &&
            header.DataContext is SidebarActiveGroupSection section && section.Name == name);
        Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
            button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
        Point Center(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        bool OwnsHit(Control control, Point point) => window.InputHitTest(point) is Visual visual &&
            visual.GetSelfAndVisualAncestors().Contains(control);
        void RefuseRetired(IDataTransfer data, string reason)
        {
            var target = Header("G");
            var preview = Dispatch(DragDrop.DragOverEvent, target, data);
            var drop = Dispatch(DragDrop.DropEvent, target, data);
            Require(preview.Handled && preview.DragEffects == DragDropEffects.None &&
                drop.Handled && drop.DragEffects == DragDropEffects.None &&
                !target.Classes.Contains("sidebarGroupJoinTarget") && Durable(initial) &&
                pending is { Task.IsCompleted: false }, reason + " cannot reacquire old heading grant");
        }
        IDataTransfer Begin(string id)
        {
            payload = null; pending = null;
            var row = Row(id);
            row.BringIntoView(); Pump(100);
            row = Row(id);
            var center = Center(row);
            var x = priorPress is { } previous && previous.X > center.X ? -0.25 : 0.25;
            var point = center + new Vector(row.Bounds.Width * x, 0);
            priorPress = point;
            window.MouseMove(point, RawInputModifiers.None); Pump(40);
            Require(OwnsHit(row, point) && row.DataContext is ThreadRow owner && owner.Thread.ThreadId == id,
                "real exact row is the native pointer press owner");
            // Track the actual press, not a manufactured drag receipt.
            PointerPressedEventArgs? press = null;
            void Observe(object? _, PointerPressedEventArgs args) => press = args;
            sidebar.AddHandler(InputElement.PointerPressedEvent, Observe, RoutingStrategies.Tunnel, handledEventsToo: true);
            try { window.MouseDown(point, MouseButton.Left, RawInputModifiers.None); }
            finally { sidebar.RemoveHandler(InputElement.PointerPressedEvent, Observe); }
            Require(press is { ClickCount: 1 } && ReferenceEquals(press.Pointer.Captured, row),
                "single physical left press captures the actual source card");
            last = point + new Vector(-24, 0);
            window.MouseMove(last, RawInputModifiers.LeftMouseButton);
            for (var i = 0; i < 80 && (payload is null || !row.Classes.Contains("dragging")); i++) Pump(25);
            Require(payload is not null && pending is { Task.IsCompleted: false } && row.Classes.Contains("dragging"),
                "actual captured move enters the live private transport");
            return payload!;
        }
        void End()
        {
            window.MouseUp(last, MouseButton.Left, RawInputModifiers.None);
            Require(pending?.TrySetResult(DragDropEffects.None) == true, "retire same transport once");
            var label = sidebar.FindControl<Grid>("PinnedDragLabel")!;
            for (var i = 0; i < 80 && label.IsVisible; i++) Pump(25);
            Require(!label.IsVisible, "native drag completely settles before next press");
            Pump(100);
        }
        DragEventArgs Dispatch(RoutedEvent<DragEventArgs> routed, ToggleButton target, IDataTransfer data,
            bool traceUnrelated = false)
        {
            var point = Center(target);
            var hit = window.InputHitTest(point) as Interactive;
            Require(hit is not null && OwnsHit(target, point), "actual pointer position must hit exact mounted heading");
            var position = window.TranslatePoint(point, hit!)!.Value;
            var constructor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(item => item.GetParameters().Any(parameter => parameter.ParameterType == typeof(IDataTransfer)));
            var values = constructor.GetParameters().Select<ParameterInfo, object>(parameter => parameter.ParameterType switch
            {
                var type when type.IsInstanceOfType(routed) => routed,
                var type when type.IsInstanceOfType(data) => data,
                var type when type.IsInstanceOfType(hit) => hit!,
                var type when type == typeof(Point) => position,
                var type when type == typeof(KeyModifiers) => KeyModifiers.None,
                var type when type == typeof(DragDropEffects) => DragDropEffects.Move,
                _ => throw new InvalidOperationException("Unexpected installed Avalonia drag constructor.")
            }).ToArray();
            var args = (DragEventArgs)constructor.Invoke(values);
            // Avalonia 12.2's constructor initializes DataTransfer and
            // target/position/key modifiers, not DragEffects. Explicitly
            // seed the incoming platform effect so a rejected owned route
            // must truly replace Move with None and unrelated routing must
            // leave the incoming effect alone.
            args.DragEffects = DragDropEffects.Move;
            Require(!args.Handled && args.DragEffects == DragDropEffects.Move,
                "actual fresh routed drag event carries the explicit incoming Move before delivery");
            if (traceUnrelated)
                Console.WriteLine($"native sidebar heading unrelated {(ReferenceEquals(routed, DragDrop.DragOverEvent) ? "over" : "drop")} before: handled={args.Handled}; effects={args.DragEffects}");
            hit!.RaiseEvent(args);
            if (traceUnrelated)
                Console.WriteLine($"native sidebar heading unrelated {(ReferenceEquals(routed, DragDrop.DragOverEvent) ? "over" : "drop")} after: handled={args.Handled}; effects={args.DragEffects}; preview={target.Classes.Contains("sidebarGroupJoinTarget")}");
            return args;
        }
    }
}
