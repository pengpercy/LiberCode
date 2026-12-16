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
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSettledDropToActive()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-native-settled-drop-");
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.CreateSubdirectory("empty").FullName);
            var db = Path.Combine(fixture.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(db);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            store.WriteSetting("project.location:local", fixture.CreateSubdirectory("local").FullName);
            store.WriteSetting("project.location:other", fixture.CreateSubdirectory("other").FullName);
            var settled = store.CreateThread("local", "Local", "Settled source", Selection);
            var a = store.CreateThread("local", "Local", "A", Selection);
            var b = store.CreateThread("local", "Local", "B", Selection);
            var kept = store.CreateThread("other", "Other", "Unrelated", Selection);
            ThreadUiState State(int rank, bool isSettled = false) => new(false, isSettled, false, null, false, rank, "keep", null);
            store.WriteThreadUiStates([new(settled.ThreadId, State(35, true) with { SettledAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero) }), new(a.ThreadId, State(20)),
                new(b.ThreadId, State(30)), new(kept.ThreadId, State(40))]);
            store.WriteComposerDraft(settled.ThreadId, "Keep the settled draft");
            var initial = peer.ReadThreadUiStates();
            var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, IsSettledSectionOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var sidebar = new WorkspaceSidebar { DataContext = vm };
            var window = new Window { Width = 390, Height = 900, Content = sidebar };
            IDataTransfer? transfer = null;
            TaskCompletionSource<DragDropEffects>? drag = null;
            Point last = default;
            typeof(WorkspaceSidebar).GetProperty("SessionDragTransport", hidden)!.SetValue(sidebar,
                (Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>>)((_, data, _) =>
                {
                    transfer = data;
                    drag = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    return drag.Task;
                }));
            try
            {
                window.Show();
                Pump(250);
                // Frozen T3 Sidebar.drag.test.ts, case 5b090293e78f406c.
                var shelf = sidebar.FindControl<ItemsControl>("SettledShelfRows")!;
                var footer = sidebar.FindControl<ToggleButton>("SettledShelfHeader")!;
                WaitFor(() => vm.VisibleSettledThreads.Any(x => x.Thread.ThreadId == settled.ThreadId) &&
                    shelf.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                        button.Bounds.Height > 0 && button.Classes.Contains("threadRow") &&
                        button.DataContext is ThreadRow row && row.Thread.ThreadId == settled.ThreadId),
                    "the actual expanded Settled shelf contains the real slim source row");
                var target = Row(a.ThreadId);
                var follower = Row(b.ThreadId);
                var pitch = Y(follower) - Y(target);
                Require(pitch > Row(settled.ThreadId).Bounds.Height + 10,
                    "the frozen target is the first full Active row, not a slim shelf row");
                var fixedY = (BoundsInHost(target), BoundsInHost(follower), BoundsInHost(footer));
                var activeScroll = sidebar.FindControl<ScrollViewer>("RecentThreadScroll")!;
                var scrollViewport = activeScroll.Viewport;
                var activeClip = activeScroll.Clip;
                var headerClip = footer.Clip;
                Require(HeaderHit(), "the actual Settled shelf header owns its original pointer surface");
                var initialPaint = (Y(Paint(target)), Y(Paint(follower)), Y(Paint(footer)));

                var canceled = Begin();
                var preview = Dispatch(DragDrop.DragOverEvent, target, canceled, after: false);
                Require(preview.Handled && preview.DragEffects == DragDropEffects.Move,
                    "the real slim Settled drag is accepted over the first Active card");
                Pump(100);
                Require((BoundsInHost(target), BoundsInHost(follower), BoundsInHost(footer)) == fixedY &&
                    activeScroll.Viewport == scrollViewport && ReferenceEquals(activeScroll.Clip, activeClip) &&
                    ReferenceEquals(footer.Clip, headerClip) && HeaderHit() &&
                    ReferenceEquals(HitRow(DropPoint(target, after: false)), target) &&
                    ReferenceEquals(HitRow(DropPoint(follower, after: true)), follower),
                    "opening a slot changes only paint, not real Active or shelf hit surfaces");
                Require(Shift(target, initialPaint.Item1) && Shift(follower, initialPaint.Item2) &&
                    Shift(footer, initialPaint.Item3),
                    "a1, a2 and its subsequent Settled header move exactly one measured full Active-card pitch");
                Require(Unchanged(initial), "the actual hover never writes rank or shelf state");
                Release();
                WaitFor(() => ZeroShift(target) && ZeroShift(follower) && ZeroShift(footer),
                    "cancel restores painted card and header positions");
                Require((BoundsInHost(target), BoundsInHost(follower), BoundsInHost(footer)) == fixedY &&
                    activeScroll.Viewport == scrollViewport && ReferenceEquals(activeScroll.Clip, activeClip) &&
                    ReferenceEquals(footer.Clip, headerClip) && HeaderHit() && Unchanged(initial) &&
                    Dispatch(DragDrop.DropEvent, target, canceled, after: false).DragEffects == DragDropEffects.None,
                    "cancel and stale replay leave both real hit plane and all row persistence unchanged");

                target = Row(a.ThreadId);
                var detached = Begin();
                Require(Dispatch(DragDrop.DragOverEvent, target, detached, after: false).DragEffects == DragDropEffects.Move &&
                    drag is { Task.IsCompleted: false }, "a genuine accepted preview owns a still-live platform receipt");
                window.Content = null;
                WaitFor(() => !sidebar.IsAttachedToVisualTree() && TopLevel.GetTopLevel(sidebar) is null,
                    "the actual sidebar detaches without changing workspace or completing the transport");
                Require(ReferenceEquals(sidebar.DataContext, vm) && drag is { Task.IsCompleted: false },
                    "the same workspace and live transport make remount a genuine stale receipt check");
                window.Content = sidebar;
                WaitFor(() => ReferenceEquals(TopLevel.GetTopLevel(sidebar), window) &&
                    activeScroll.IsArrangeValid && activeScroll.Viewport.Height > 0 &&
                    sidebar.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                        button.IsEffectivelyEnabled && button.IsArrangeValid && button.Bounds.Width > 0 &&
                        button.Bounds.Height > 12 && button.Classes.Contains("threadRow") &&
                        button.DataContext is ThreadRow row && row.Thread.ThreadId == a.ThreadId &&
                        button.TranslatePoint(new Point(button.Bounds.Width / 2, 6), window) is { } upper &&
                        ReferenceEquals(HitRow(upper), button)),
                    "the original remounted Active row owns the exact native stale-drop hit");
                target = Row(a.ThreadId);
                follower = Row(b.ThreadId);
                Require(ZeroShift(target) && ZeroShift(follower) && ZeroShift(footer) &&
                    drag is { Task.IsCompleted: false } && Unchanged(initial),
                    "detaching clears paint but neither changes rank nor completes the transport");
                Require(Dispatch(DragDrop.DragOverEvent, target, detached, after: false).DragEffects == DragDropEffects.None &&
                    Dispatch(DragDrop.DropEvent, target, detached, after: false).DragEffects == DragDropEffects.None &&
                    ZeroShift(target) && ZeroShift(follower) && ZeroShift(footer) &&
                    Unchanged(initial), "the still-live receipt from before actual remount cannot preview, authorize a drop or write ranks");
                Release();

                target = Row(a.ThreadId);
                var accepted = Begin();
                Require(Dispatch(DragDrop.DragOverEvent, target, accepted, after: false).DragEffects == DragDropEffects.Move,
                    "a fresh captured Settled drag previews the exact before-a1 destination");
                WaitFor(() => target.IsArrangeValid && ReferenceEquals(HitRow(DropPoint(target, after: false)), target),
                    "the painted fresh preview completes its frame without changing the native drop hit");
                Require(Dispatch(DragDrop.DropEvent, target, accepted, after: false).DragEffects == DragDropEffects.Move,
                    "a legitimate native drop moves the existing source into the Active slot");
                Release();
                WaitFor(() => vm.VisibleRecentThreads.Take(3).Select(r => r.Thread.ThreadId)
                    .SequenceEqual([settled.ThreadId, a.ThreadId, b.ThreadId]) &&
                    vm.VisibleSettledThreads.All(row => row.Thread.ThreadId != settled.ThreadId),
                    "the same conversation becomes first in the real Active collection and leaves Settled");
                var applied = peer.ReadThreadUiStates();
                Require((applied[settled.ThreadId] with
                    { IsSettled = true, SortIndex = initial[settled.ThreadId].SortIndex, SettledAt = initial[settled.ThreadId].SettledAt })
                    == initial[settled.ThreadId] && !applied[settled.ThreadId].IsSettled &&
                    applied[settled.ThreadId].SettledAt is null &&
                    applied[settled.ThreadId].SortIndex == initial[a.ThreadId].SortIndex &&
                    applied[a.ThreadId].SortIndex == initial[b.ThreadId].SortIndex &&
                    applied[b.ThreadId].SortIndex == initial[settled.ThreadId].SortIndex &&
                    (applied[a.ThreadId] with { SortIndex = initial[a.ThreadId].SortIndex }) == initial[a.ThreadId] &&
                    (applied[b.ThreadId] with { SortIndex = initial[b.ThreadId].SortIndex }) == initial[b.ThreadId] &&
                    applied[kept.ThreadId] == initial[kept.ThreadId] &&
                    peer.ReadComposerDraft(settled.ThreadId) == "Keep the settled draft" &&
                    peer.GetThread(settled.ThreadId)!.Turns.Count == 0 && peer.ReadComposerQueue().Count == 0,
                    "durable move only unsets the source and preserves metadata, unrelated row, unsent draft and no dispatch");
                var reopened = new MainWindowViewModel(peer);
                try
                {
                    Require(reopened.VisibleRecentThreads.Take(3).Select(r => r.Thread.ThreadId)
                        .SequenceEqual([settled.ThreadId, a.ThreadId, b.ThreadId]) &&
                        reopened.VisibleSettledThreads.All(row => row.Thread.ThreadId != settled.ThreadId),
                        "native ordering and removal from Settled survive reopening from SQLite");
                }
                finally { typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(reopened, null); }
                Console.WriteLine("Native settled-to-active drag: full measured card paint, fixed hit plane, canceled replay and durable ordering.");

                bool Shift(Button button, double before) =>
                    button.Classes.Contains("settledDropShift") && Paint(button).RenderTransform is TranslateTransform { X: 0 } move &&
                    Math.Abs(move.Y - pitch) < 1 && Math.Abs(Y(Paint(button)) - before - pitch) < 1 &&
                    !Paint(button).IsHitTestVisible;
                static bool ZeroShift(Button button) =>
                    Paint(button).RenderTransform is null or TranslateTransform { X: 0, Y: 0 };
                Rect BoundsInHost(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
                bool HeaderHit() => window.InputHitTest(Center(footer, window)) is Visual hit &&
                    (ReferenceEquals(hit, footer) || footer.IsVisualAncestorOf(hit));
            }
            finally
            {
                drag?.TrySetResult(DragDropEffects.None);
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
            static ContentPresenter Paint(Button button) => button.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(p => ReferenceEquals(p.TemplatedParent, button) && p.Name == "PART_ContentPresenter");
            double Y(Control control) => control.TranslatePoint(default, window)!.Value.Y;
            bool Unchanged(IReadOnlyDictionary<string, ThreadUiState> snapshot) =>
                peer.ReadThreadUiStates().OrderBy(pair => pair.Key).SequenceEqual(snapshot.OrderBy(pair => pair.Key));
            IDataTransfer Begin()
            {
                transfer = null;
                // A new gesture starts with a deliberate source aim, not a second
                // click at the previous gesture's down point on the active row.
                window.MouseMove(new Point(window.ClientSize.Width - 6, 10));
                Pump(40);
                var previous = drag is null ? (Point?)null : new Point(last.X + 24, last.Y);
                var platform = Application.Current?.PlatformSettings ?? throw new InvalidOperationException("The mounted window must expose mouse gesture settings.");
                var doubleSize = platform.GetDoubleTapSize(PointerType.Mouse);
                for (var attempt = 0; attempt < 30; attempt++)
                {
                    var source = Row(settled.ThreadId);
                    if (!source.IsEffectivelyEnabled || source.DataContext is not ThreadRow owner ||
                        !owner.Thread.IsSettled || !vm.VisibleSettledThreads.Any(row => ReferenceEquals(owner, row)))
                    {
                        Pump(25);
                        continue;
                    }
                    var midpoint = Center(source, window);
                    var point = midpoint;
                    if (previous is { } lastDown)
                    {
                        // Trailing hover actions are independent Buttons; retrying
                        // the same fraction may keep hitting an action, never its row.
                        var fraction = new[] { .38, .24, .49, .14, .55, .30 }[attempt % 6];
                        var vertical = new[] { .5, .32, .68 }[(attempt / 6) % 3];
                        if (source.TranslatePoint(new Point(source.Bounds.Width * fraction,
                            source.Bounds.Height * vertical), window) is not { } candidate ||
                            (Math.Abs(candidate.X - lastDown.X) <= doubleSize.Width &&
                             Math.Abs(candidate.Y - lastDown.Y) <= doubleSize.Height))
                            continue;
                        point = candidate;
                    }
                    window.MouseMove(point);
                    Pump(35);
                    var pressedButton = (window.InputHitTest(point) as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
                    if (!ReferenceEquals(pressedButton, source) || !ReferenceEquals(Row(settled.ThreadId), source) ||
                        !ReferenceEquals(source.DataContext, owner) || Center(source, window) != midpoint)
                        continue;

                    PointerPressedEventArgs? press = null;
                    void ObservePress(object? _, PointerPressedEventArgs args) => press = args;
                    sidebar.AddHandler(InputElement.PointerPressedEvent, ObservePress, RoutingStrategies.Tunnel, handledEventsToo: true);
                    try { window.MouseDown(point, MouseButton.Left); }
                    finally { sidebar.RemoveHandler(InputElement.PointerPressedEvent, ObservePress); }
                    Require(press is { ClickCount: 1 } &&
                        ReferenceEquals((press.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true), source),
                        $"the raw press reaches the exact owned row as a single click (actual {press?.ClickCount})");
                    var capturedSource = ReferenceEquals(press!.Pointer.Captured, source);
                    last = new Point(point.X - 24, point.Y);
                    window.MouseMove(last, RawInputModifiers.LeftMouseButton);
                    for (var tick = 0; tick < 12 && (transfer is null || !source.Classes.Contains("dragging")); tick++) Pump(25);
                    Require(transfer is not null, "W1033 red: the real slim Settled row must start the existing native drag transport");
                    Require(capturedSource && source.Classes.Contains("dragging"),
                        "the exact source row owned the real capture and maintains its live drag state");
                    return transfer!;
                }
                throw new InvalidOperationException("the mounted settled row never becomes a stable ordinary window hit");
            }
            void Release()
            {
                window.MouseUp(last, MouseButton.Left);
                Require(drag?.TrySetResult(DragDropEffects.None) == true, "end the native gesture once");
                WaitFor(() => sidebar.GetVisualDescendants().OfType<Button>().All(button => !button.Classes.Contains("dragging")),
                    "the cancelled platform transport ends the mounted row drag");
                Pump(100);
            }
            Point DropPoint(Button target, bool after) => target.TranslatePoint(
                new Point(target.Bounds.Width / 2, after ? target.Bounds.Height - 6 : 6), window)!.Value;
            Button? HitRow(Point point) => (window.InputHitTest(point) as Visual)?.GetSelfAndVisualAncestors()
                .OfType<Button>().FirstOrDefault(button => button.Classes.Contains("threadRow"));
            DragEventArgs Dispatch(RoutedEvent<DragEventArgs> routed, Button target, IDataTransfer data, bool after = true)
            {
                // Headless substitutes the platform transport, not window hit testing or the mounted route.
                var point = DropPoint(target, after);
                var hit = window.InputHitTest(point) as Interactive;
                Require(hit is not null && ReferenceEquals(HitRow(point), target),
                    "the actual window must hit the exact intended drop row");
                var position = window.TranslatePoint(point, hit!)!.Value;
                var constructor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Single(c => c.GetParameters().Any(p => p.ParameterType == typeof(IDataTransfer)));
                var args = constructor.GetParameters().Select<ParameterInfo, object>(p => p.ParameterType switch
                {
                    var type when type.IsInstanceOfType(routed) => routed,
                    var type when type.IsInstanceOfType(data) => data,
                    var type when type.IsInstanceOfType(hit) => hit!,
                    var type when type == typeof(Point) => position,
                    var type when type == typeof(KeyModifiers) => KeyModifiers.None,
                    var type when type == typeof(DragDropEffects) => DragDropEffects.Move,
                    _ => throw new InvalidOperationException("Unexpected installed Avalonia drag constructor.")
                }).ToArray();
                var e = (DragEventArgs)constructor.Invoke(args);
                hit!.RaiseEvent(e);
                return e;
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            fixture.Delete(recursive: true);
        }
    }
}
