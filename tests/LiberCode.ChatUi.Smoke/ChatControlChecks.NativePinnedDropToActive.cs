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
    internal static void NativePinnedDropToActive()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-native-pin-drop-");
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.CreateSubdirectory("empty").FullName);
            var db = Path.Combine(fixture.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(db);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            store.WriteSetting("project.location:local", fixture.CreateSubdirectory("local").FullName);
            store.WriteSetting("project.location:other", fixture.CreateSubdirectory("other").FullName);
            var pin = store.CreateThread("local", "Local", "Pinned", Selection);
            var a = store.CreateThread("local", "Local", "A", Selection);
            var b = store.CreateThread("local", "Local", "B", Selection);
            var kept = store.CreateThread("other", "Other", "Unrelated", Selection);
            ThreadUiState State(int rank, bool pinned = false) => new(pinned, false, false, null, false, rank, "keep", null);
            store.WriteThreadUiStates([new(pin.ThreadId, State(10, true)), new(a.ThreadId, State(20)),
                new(b.ThreadId, State(30)), new(kept.ThreadId, State(40))]);
            store.WriteComposerDraft(pin.ThreadId, "Keep the pinned draft");
            var initial = peer.ReadThreadUiStates();
            var vm = new MainWindowViewModel(store) { IsSidebarOpen = true };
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
                var label = sidebar.FindControl<Grid>("PinnedDragLabel")!;
                var target = Row(a.ThreadId);
                var other = Row(b.ThreadId);
                var resting = (Pin: Y(Row(pin.ThreadId)), Target: Y(target), Next: Y(other));
                var (original, frozenTarget) = (Begin(), Y(target));
                var frozenOther = Y(other);
                var height = frozenTarget - Y(Row(pin.ThreadId));
                var header = Y(label);
                var footer = sidebar.FindControl<ToggleButton>("SettledShelfHeader")!;
                var settled = Y(footer); var originalPaintY = Y(Paint(target));
                var over = Dispatch(DragDrop.DragOverEvent, target, original);
                Require(over.Handled && over.DragEffects == DragDropEffects.Move,
                    "a real pinned drag must open an active slot");
                Pump(80);
                Require(height >= 70 && Y(target) == frozenTarget && Y(other) == frozenOther &&
                    Y(label) == header && Y(footer) == settled,
                    "preview paint never changes hit boxes or the outside shelf positions");
                var paint = Paint(target);
                Require(paint.RenderTransform is TranslateTransform && !paint.IsHitTestVisible,
                    "preview shifts only a non-interactive paint layer");
                Require(((TranslateTransform)paint.RenderTransform!).Y == -height && Y(paint) == originalPaintY - height &&
                    Paint(other).RenderTransform is null,
                    "the last pin shifts exactly one full row of paint and leaves the next card stationary");
                Require(Paint(Row(pin.ThreadId)).Opacity == 0,
                    "the original pinned paint leaves a vacant slot");
                Require(ReferenceEquals(HitRow(DropPoint(target, after: false)), target) &&
                    ReferenceEquals(HitRow(DropPoint(target, after: true)), target) &&
                    ReferenceEquals(HitRow(DropPoint(Row(pin.ThreadId), after: true)), Row(pin.ThreadId)) &&
                    ReferenceEquals(HitRow(DropPoint(other, after: true)), other),
                    "the fixed window hit plane owns both target halves and shifted paint cannot steal another row");
                // Frozen T3 Sidebar.drag.test.ts:371. Keep the exact native pointer
                // and routed destination, but remeasure the mounted source by 8 DIP.
                var originalTransform = paint.RenderTransform;
                var sourceRow = Row(pin.ThreadId);
                var sourceHeight = sourceRow.Height;
                var cursor = DropPoint(target, after: true);
                Require(Dispatch(DragDrop.DragOverEvent, target, original, absolutePoint: cursor).DragEffects == DragDropEffects.Move &&
                    ReferenceEquals(originalTransform, paint.RenderTransform),
                    "same pinned preview measurement reuses the exact paint transform");
                sourceRow.Height = sourceHeight + 8;
                Pump(100);
                var remeasured = Y(target) - Y(sourceRow);
                Require(sourceRow.Bounds.Height == sourceHeight + 8 && remeasured == height + 8 &&
                    ReferenceEquals(Row(pin.ThreadId), sourceRow) && ReferenceEquals(Row(a.ThreadId), target) &&
                    ReferenceEquals(Paint(target), paint) && ReferenceEquals(originalTransform, paint.RenderTransform) &&
                    ReferenceEquals(HitRow(cursor), target) && window.TranslatePoint(cursor, target) is { } local &&
                    local.Y >= target.Bounds.Height / 2 && local.Y < target.Bounds.Height &&
                    drag is { Task.IsCompleted: false },
                    "only actual mounted row pitch changes; the live drag and the exact absolute pointer still hit the same lower half");
                var remeasuredTargetY = Y(target);
                var remeasuredOtherY = Y(other);
                var remeasuredFooterY = Y(footer);
                Require(Dispatch(DragDrop.DragOverEvent, target, original, absolutePoint: cursor).DragEffects == DragDropEffects.Move &&
                    paint.RenderTransform is TranslateTransform remeasuredTransform && remeasuredTransform.Y == -remeasured &&
                    !ReferenceEquals(remeasuredTransform, originalTransform),
                    "native pinned drop remeasure red: the same physical cursor updates paint to the new measured Active slot pitch");
                var freshTransform = paint.RenderTransform;
                Require(Dispatch(DragDrop.DragOverEvent, target, original, absolutePoint: cursor).DragEffects == DragDropEffects.Move &&
                    ReferenceEquals(freshTransform, paint.RenderTransform) && Paint(other).RenderTransform is null &&
                    Y(target) == remeasuredTargetY && Y(other) == remeasuredOtherY && Y(footer) == remeasuredFooterY &&
                    ReferenceEquals(HitRow(cursor), target) && Unchanged(initial),
                    "the new paint transform is reused and the preview leaves adjacent hit surfaces and saved ranks unchanged");
                sourceRow.Height = sourceHeight;
                Pump(100);
                Require(Y(target) == frozenTarget && Y(other) == frozenOther &&
                    Dispatch(DragDrop.DragOverEvent, target, original, absolutePoint: cursor).DragEffects == DragDropEffects.Move &&
                    paint.RenderTransform is TranslateTransform restoredTransform && restoredTransform.Y == -height,
                    "restoring the original mounted source measurement refreshes the same drag without moving the pointer");
                Require(Dispatch(DragDrop.DragOverEvent, target, original, after: false).DragEffects == DragDropEffects.Move &&
                    paint.RenderTransform is null && Paint(Row(pin.ThreadId)).Opacity == 0,
                    "the upper half previews before the same unchanged row instead of reusing the lower placement");
                Pump(70);
                Require(Dispatch(DragDrop.DragOverEvent, target, original).DragEffects == DragDropEffects.Move,
                    "returning to the lower half previews after the same fixed row");
                Pump(70);
                Dispatch(DragDrop.DragLeaveEvent, target, original);
                Require(paint.RenderTransform is null && Paint(Row(pin.ThreadId)).Opacity == 1,
                    "leaving the target clears its preview without ending the gesture");
                Require(Dispatch(DragDrop.DragOverEvent, target, original).DragEffects == DragDropEffects.Move,
                    "returning can preview the same valid slot");
                Pump(70);
                Release();
                var restoredPin = Row(pin.ThreadId);
                Require(paint.RenderTransform is null && paint.IsHitTestVisible && Paint(other).RenderTransform is null,
                    "active cancel clears the shifted paint and makes the target presenter interactive again");
                Require(Paint(restoredPin).Opacity == 1 && Paint(restoredPin).IsHitTestVisible,
                    "active cancel restores the pinned source paint and its ordinary input surface");
                // The pre-existing "Pinned" drag label consumes a layout slot only while dragging.
                Require(Y(restoredPin) == resting.Pin && Y(target) == resting.Target && Y(other) == resting.Next,
                    $"active cancel restores pre-drag layout: source {Y(restoredPin)}/{resting.Pin}, target {Y(target)}/{resting.Target}, next {Y(other)}/{resting.Next}");
                Require(ReferenceEquals(HitRow(DropPoint(target, after: false)), target) &&
                    ReferenceEquals(HitRow(DropPoint(target, after: true)), target) &&
                    ReferenceEquals(HitRow(DropPoint(restoredPin, after: true)), restoredPin),
                    "the restored mounted rows are again hit in their ordinary window positions");
                Require(Unchanged(initial) && Dispatch(DragDrop.DropEvent, target, original).DragEffects == DragDropEffects.None,
                    "preview, active cancel and replay cause zero durable changes");

                target = Row(a.ThreadId);
                var peerRace = Begin();
                var cross = Row(kept.ThreadId);
                Require(Dispatch(DragDrop.DragOverEvent, cross, peerRace).DragEffects == DragDropEffects.None,
                    "another project cannot claim the same pinned drag");
                Require(Dispatch(DragDrop.DragOverEvent, target, peerRace).DragEffects == DragDropEffects.Move,
                    "the owned target still previews");
                Pump(70);
                var next = State(21) with { AutoSettleEnabled = true, Branch = "peer" };
                peer.WriteThreadUiStates([new(a.ThreadId, next)]);
                Require(Dispatch(DragDrop.DropEvent, target, peerRace).DragEffects == DragDropEffects.None &&
                    peer.ReadThreadUiStates()[a.ThreadId] == next && peer.ReadThreadUiStates()[pin.ThreadId] == initial[pin.ThreadId] &&
                    Paint(target).RenderTransform is null, "a concurrent rank change wins without partially unpinning the source");
                Release();
                peer.WriteThreadUiStates([new(a.ThreadId, initial[a.ThreadId])]);
                Require(Unchanged(initial) &&
                    store.ReadThreadUiStates().TryGetValue(a.ThreadId, out var durableTarget) && durableTarget == initial[a.ThreadId],
                    "both connections see the exact restored durable baseline before retry");

                target = Row(a.ThreadId);
                Require(target.DataContext is ThreadRow restoredTarget &&
                    vm.VisibleRecentThreads.Any(row => ReferenceEquals(row, restoredTarget)) &&
                    restoredTarget.Thread.ThreadId == a.ThreadId && !restoredTarget.Thread.IsPinned,
                    "the retry uses the exact currently mounted active target after the peer restore");
                var accepted = Begin();
                Require(Dispatch(DragDrop.DragOverEvent, target, accepted).DragEffects == DragDropEffects.Move,
                    "a fresh native drag opens a valid slot after a rejected drop");
                Pump(70);
                Require(Dispatch(DragDrop.DropEvent, target, accepted).DragEffects == DragDropEffects.Move,
                    "one native drop commits the exact active slot");
                Release();
                var applied = peer.ReadThreadUiStates();
                Require(applied[a.ThreadId] == (initial[a.ThreadId] with { SortIndex = 10 }) &&
                    applied[pin.ThreadId] == (initial[pin.ThreadId] with { IsPinned = false, SortIndex = 20 }) &&
                    applied[b.ThreadId] == initial[b.ThreadId] && applied[kept.ThreadId] == initial[kept.ThreadId] &&
                    Y(Row(a.ThreadId)) < Y(Row(pin.ThreadId)) && Y(Row(pin.ThreadId)) < Y(Row(b.ThreadId)) &&
                    store.ReadComposerDraft(pin.ThreadId) == "Keep the pinned draft",
                    "durable unpin plus exact rank preserve peers and the source draft");
                var reopened = new MainWindowViewModel(peer);
                try
                {
                    Require(reopened.VisibleRecentThreads.Take(3).Select(r => r.Thread.ThreadId)
                        .SequenceEqual([a.ThreadId, pin.ThreadId, b.ThreadId]), "the same active ordering survives reopen");
                }
                finally { typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(reopened, null); }
                Console.WriteLine("Native pin drop: full painted slot, stable hits, cancel, peer rejection and durable unpin.");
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
                    var source = Row(pin.ThreadId);
                    if (!source.IsEffectivelyEnabled || source.DataContext is not ThreadRow owner ||
                        !owner.Thread.IsPinned || !vm.VisibleRecentThreads.Any(row => ReferenceEquals(owner, row)))
                    {
                        Pump(25);
                        continue;
                    }
                    var midpoint = Center(source, window);
                    var point = previous is not { } prior ? midpoint : midpoint + new Vector(
                        (prior.X <= midpoint.X ? 0.25 : -0.25) * source.Bounds.Width, 0);
                    if (previous is { } lastDown)
                        Require(Math.Abs(point.X - lastDown.X) > doubleSize.Width,
                            "the next native mouse press is outside the platform double-click rectangle");
                    window.MouseMove(point);
                    Pump(35);
                    var pressedButton = (window.InputHitTest(point) as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
                    if (!ReferenceEquals(pressedButton, source) || !ReferenceEquals(Row(pin.ThreadId), source) ||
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
                    Require(ReferenceEquals(press!.Pointer.Captured, source),
                        "the owned native row captures the initial left press before movement");
                    last = new Point(point.X - 24, point.Y);
                    window.MouseMove(last, RawInputModifiers.LeftMouseButton);
                    for (var tick = 0; tick < 12 && (transfer is null || !source.Classes.Contains("dragging")); tick++) Pump(25);
                    Require(transfer is not null, "the real captured mouse move invokes the private pinned drag transport");
                    Require(source.Classes.Contains("dragging"), "the exact source row maintains its live drag state");
                    return transfer!;
                }
                throw new InvalidOperationException("the mounted pinned row never becomes a stable ordinary window hit");
            }
            void Release()
            {
                window.MouseUp(last, MouseButton.Left);
                Require(drag?.TrySetResult(DragDropEffects.None) == true, "end the native gesture once");
                var label = sidebar.FindControl<Grid>("PinnedDragLabel")!;
                for (var attempt = 0; attempt < 50 && label.IsVisible; attempt++) Pump(30);
                Require(!label.IsVisible, "the cancelled transport releases the native drag label before proceeding");
                Pump(100);
            }
            Point DropPoint(Button target, bool after) => target.TranslatePoint(
                new Point(target.Bounds.Width / 2, after ? target.Bounds.Height - 6 : 6), window)!.Value;
            Button? HitRow(Point point) => (window.InputHitTest(point) as Visual)?.GetSelfAndVisualAncestors()
                .OfType<Button>().FirstOrDefault(button => button.Classes.Contains("threadRow"));
            DragEventArgs Dispatch(RoutedEvent<DragEventArgs> routed, Button target, IDataTransfer data, bool after = true,
                Point? absolutePoint = null)
            {
                // Headless substitutes the platform transport, not window hit testing or the mounted route.
                var point = absolutePoint ?? DropPoint(target, after);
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
        NativeEmptySidebarPinDrop();
    }
}
