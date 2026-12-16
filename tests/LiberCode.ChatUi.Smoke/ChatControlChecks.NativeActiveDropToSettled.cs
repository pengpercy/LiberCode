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
    internal static void NativeActiveDropToSettled()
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
            var active = store.CreateThread("local", "Local", "Active", Selection);
            var pinned = store.CreateThread("local", "Local", "Pinned", Selection);
            var s1 = store.CreateThread("local", "Local", "Settled first", Selection);
            var s2 = store.CreateThread("local", "Local", "Settled second", Selection);
            ThreadUiState State(int rank, bool isSettled = false, bool isPinned = false) =>
                new(isPinned, isSettled, false, null, false, rank, "keep", null);
            var recent = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
            store.WriteThreadUiStates([new(active.ThreadId, State(20)), new(pinned.ThreadId, State(10, isPinned: true)),
                new(s1.ThreadId, State(30, true) with { SettledAt = recent }),
                new(s2.ThreadId, State(40, true) with { SettledAt = recent.AddDays(-1) })]);
            store.WriteComposerDraft(active.ThreadId, "Keep the active draft");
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
                WaitFor(() => vm.VisibleSettledThreads.Select(row => row.Thread.ThreadId).SequenceEqual([s1.ThreadId, s2.ThreadId]) &&
                    vm.VisibleRecentThreads.Any(row => row.Thread.ThreadId == active.ThreadId),
                    "the actual sidebar has one Active source and the ordered slim Settled targets");
                var header = sidebar.FindControl<ToggleButton>("SettledShelfHeader")!;
                var first = Row(s1.ThreadId);
                var target = Row(s2.ThreadId);
                var activeRow = Row(active.ThreadId);
                var fullPitch = activeRow.Bounds.Height + activeRow.Margin.Top + activeRow.Margin.Bottom;
                var slimPitch = Y(target) - Y(first);
                Require(slimPitch > 15 && slimPitch < fullPitch,
                    "the real Settled target uses a measured slim card rather than an Active card");
                var rowY = (Y(header), Y(first), Y(target));
                var paintY = (Y(Paint(header)), Y(Paint(first)), Y(Paint(target)));

                var canceled = Begin();
                Require(Dispatch(DragDrop.DragOverEvent, target, canceled, after: false).DragEffects == DragDropEffects.Move,
                    "W1037 red: a real full Active drag must preview insertion before an owned slim Settled row.");
                Pump(100);
                var headerDelta = Y(Paint(header)) - paintY.Item1;
                var firstDelta = Y(Paint(first)) - paintY.Item2;
                var targetDelta = Y(Paint(target)) - paintY.Item3;
                Console.WriteLine($"Active→Settled geometry: full={fullPitch}, slim={slimPitch}, paint={headerDelta}/{firstDelta}/{targetDelta}; " +
                    $"boundsFixed={(Y(header), Y(first), Y(target)) == rowY}, " +
                    $"firstHit={ReferenceEquals(HitRow(DropPoint(first, false)), first)}, targetHit={ReferenceEquals(HitRow(DropPoint(target, false)), target)}.");
                Require((Y(header), Y(first), Y(target)) == rowY && Math.Abs(headerDelta + fullPitch - slimPitch) < 1 &&
                    Math.Abs(headerDelta - firstDelta) < 1 &&
                    Math.Abs(targetDelta - firstDelta - slimPitch) < 1 &&
                    ReferenceEquals(HitRow(DropPoint(first, false)), first) &&
                    ReferenceEquals(HitRow(DropPoint(target, false)), target),
                    "the sole departure retains one slim Active placeholder and inserts one measured slim slot before s2");
                Require(Unchanged(initial) && peer.ReadComposerDraft(active.ThreadId) == "Keep the active draft",
                    "preview writes neither shelf state, ranks nor source draft");
                Release();
                WaitFor(() => (Y(Paint(header)), Y(Paint(first)), Y(Paint(target))) == paintY &&
                    ReferenceEquals(HitRow(DropPoint(target, false)), target),
                    "cancel retires the actual painted preview without reflow");
                Require(Dispatch(DragDrop.DropEvent, target, canceled, after: false).DragEffects == DragDropEffects.None &&
                    Unchanged(initial), "the canceled receipt cannot mutate any durable sidebar state");

                target = Row(s2.ThreadId);
                var accepted = Begin();
                Require(Dispatch(DragDrop.DragOverEvent, target, accepted, after: false).DragEffects == DragDropEffects.Move,
                    "a fresh raw Active gesture establishes the same canonical destination");
                WaitFor(() => target.IsArrangeValid && ReferenceEquals(HitRow(DropPoint(target, false)), target),
                    "fresh preview paints before the native hit-tested release");
                Require(Dispatch(DragDrop.DropEvent, target, accepted, after: false).DragEffects == DragDropEffects.Move,
                    "fresh matching receipt commits the real drop");
                Release();
                WaitFor(() => vm.VisibleSettledThreads.Select(row => row.Thread.ThreadId).SequenceEqual([s1.ThreadId, active.ThreadId, s2.ThreadId]),
                    "actual settled shelf renders s1, a, s2 in canonical rank order");
                var applied = peer.ReadThreadUiStates();
                Require(applied[active.ThreadId].IsSettled && applied[pinned.ThreadId] == initial[pinned.ThreadId] &&
                    applied[s1.ThreadId].SettledAt == initial[s1.ThreadId].SettledAt &&
                    applied[s2.ThreadId].SettledAt == initial[s2.ThreadId].SettledAt &&
                    peer.ReadComposerDraft(active.ThreadId) == "Keep the active draft",
                    "valid drop settles only the dragged owner and preserves peer timestamps, pinned state and draft");
                var reopened = new MainWindowViewModel(peer) { IsSidebarOpen = true, IsSettledSectionOpen = true };
                try
                {
                    typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(reopened.Settings, null);
                    WaitFor(() => reopened.VisibleSettledThreads.Select(row => row.Thread.ThreadId)
                        .SequenceEqual([s1.ThreadId, active.ThreadId, s2.ThreadId]),
                        "independently reopened durable state retains canonical slim insertion order");
                }
                finally { typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(reopened, null); }
                Console.WriteLine("Native Active-to-Settled drag: canonical slim pitch, fixed hit surfaces and durable insertion.");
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
                    var source = Row(active.ThreadId);
                    if (!source.IsEffectivelyEnabled || source.DataContext is not ThreadRow owner ||
                        owner.Thread.IsSettled || !vm.VisibleRecentThreads.Any(row => ReferenceEquals(owner, row)))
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
                    if (!ReferenceEquals(pressedButton, source) || !ReferenceEquals(Row(active.ThreadId), source) ||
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
                    Require(transfer is not null, "the real full Active row starts native drag transport");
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
