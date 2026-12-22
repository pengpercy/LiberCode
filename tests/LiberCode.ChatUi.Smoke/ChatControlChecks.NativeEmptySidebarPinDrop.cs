using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen threadListV2.test.ts:906: a first pin needs no destination row.
    private static void NativeEmptySidebarPinDrop()
    {
        Visit(peerPinsBeforeDrop: false);
        Visit(peerPinsBeforeDrop: true);
        Visit(peerPinsBeforeDrop: false, detachBeforeDrop: true);

        static void Visit(bool peerPinsBeforeDrop, bool detachBeforeDrop = false)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            const string project = "native-empty-pin-drop";
            const string draft = "Keep the unrelated foreground draft.";
            using var root = new TempInspectorFindDirectory();
            var db = Path.Combine(root.Root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            store.WriteSetting("project.location:" + project, root.Root.FullName);
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            var source = store.CreateThread(project, "Fixture", "First pin candidate", Selection);
            var neighbor = store.CreateThread(project, "Fixture", "Unrelated foreground", Selection);
            store.WriteComposerDraft(neighbor.ThreadId, draft);
            var sourceState = new ThreadUiState(false, false, false, null, false, 17, "unchanged", null);
            var neighborState = new ThreadUiState(false, false, false, null, true, 23, null, null);
            store.WriteThreadUiStates([new(source.ThreadId, sourceState), new(neighbor.ThreadId, neighborState)]);
            var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, ActiveThread = store.GetThread(neighbor.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var sidebar = new WorkspaceSidebar { DataContext = vm };
            var window = new Window { Content = sidebar, Width = 450, Height = 850 };
            IDataTransfer? transfer = null;
            TaskCompletionSource<DragDropEffects>? drag = null;
            typeof(WorkspaceSidebar).GetProperty("SessionDragTransport", hidden)!.SetValue(sidebar,
                (Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>>)((_, data, _) =>
                {
                    transfer = data;
                    drag = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    return drag.Task;
                }));
            try
            {
                window.Show(); window.Activate(); Pump(250);
                var label = sidebar.FindControl<Grid>("PinnedDragLabel")!;
                var row = Row(source.ThreadId);
                var down = Center(row, window);
                var moved = new Point(down.X - 24, down.Y);
                Require(window.InputHitTest(down) is Visual sourceHit &&
                    ReferenceEquals(sourceHit.FindAncestorOfType<Button>(includeSelf: true), row) && !label.IsVisible &&
                    Exact(sourceState, neighborState) && vm.VisibleRecentThreads.All(item => !item.Thread.IsPinned),
                    "the sole checkout has an empty pinned shelf and two exact mounted Active rows");
                window.MouseMove(down); window.MouseDown(down, MouseButton.Left);
                window.MouseMove(moved, RawInputModifiers.LeftMouseButton);
                WaitFor(() => transfer is not null && drag is { Task.IsCompleted: false } && label.IsEffectivelyVisible &&
                    label.Bounds.Height > 0, "a real source press and move captures native transport and shows the empty pinned header");
                var caption = label.GetVisualDescendants().OfType<TextBlock>().Single();
                var target = caption.TranslatePoint(new Point(caption.Bounds.Width / 2, caption.Bounds.Height / 2), window)!.Value;
                Require(window.InputHitTest(target) is Visual foreground &&
                    (ReferenceEquals(label, foreground) || label.IsVisualAncestorOf(foreground)),
                    "the live window actually hits the visible empty pinned area rather than an Active row");

                var over = Dispatch(DragDrop.DragOverEvent);
                Require(Exact(sourceState, neighborState), "previewing the empty pinned area never writes any rank or draft");
                if (detachBeforeDrop)
                {
                    Require(over.Handled && over.DragEffects == DragDropEffects.Move,
                        "the original same-window capture owned the actual empty shelf before detach");
                    var original = transfer;
                    window.Content = null;
                    WaitFor(() => !sidebar.IsAttachedToVisualTree() && !label.IsVisible,
                        "detaching the sidebar cancels only its transient first-pin drop target");
                    window.Content = sidebar;
                    WaitFor(() => sidebar.IsAttachedToVisualTree() && ReferenceEquals(sidebar.DataContext, vm) &&
                        !label.IsVisible && drag is { Task.IsCompleted: false },
                        "the same sidebar and VM remount while the old native transport is still pending");
                    Require(ReferenceEquals(original, transfer) &&
                        DispatchTo(DragDrop.DropEvent, label, new Point(2, 2)).DragEffects == DragDropEffects.None &&
                        Exact(sourceState, neighborState),
                        "even a late routed drop from the original transport cannot pin after the visual visit retired");
                    window.MouseUp(moved, MouseButton.Left);
                    Require(drag!.TrySetResult(DragDropEffects.None), "release retired native drag once");
                    return;
                }
                var peerState = peerPinsBeforeDrop ? neighborState with { IsPinned = true, SortIndex = 29 } : neighborState;
                if (peerPinsBeforeDrop)
                {
                    Require(over.Handled && over.DragEffects == DragDropEffects.Move,
                        "the exact empty lane accepted the live preview before the independent peer pin");
                    peer.WriteThreadUiStates([new(neighbor.ThreadId, peerState)]);
                }

                var drop = Dispatch(DragDrop.DropEvent);
                if (!peerPinsBeforeDrop)
                {
                    Require(drop.Handled && drop.DragEffects == DragDropEffects.Move &&
                        Exact(sourceState with { IsPinned = true, SortIndex = 0 }, neighborState),
                        "native first pin empty shelf old red: dropping on the actual empty pinned area pins only the exact dragged row");
                    Require(Dispatch(DragDrop.DropEvent).DragEffects == DragDropEffects.None &&
                        Exact(sourceState with { IsPinned = true, SortIndex = 0 }, neighborState),
                        "an ended one-shot shelf drop cannot replay or rewrite a neighbor");
                }
                else Require(drop.Handled && drop.DragEffects == DragDropEffects.None && Exact(sourceState, peerState),
                    "a peer Pin during the gesture owns the previously empty lane; stale drop writes nothing");

                window.MouseUp(moved, MouseButton.Left);
                Require(drag!.TrySetResult(drop.DragEffects), "release the native transport once");
                WaitFor(() => !label.IsVisible, "clearing the exact drag retires the transient pinned target");

                Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow item && item.Thread.ThreadId == id);

                bool Exact(ThreadUiState expected, ThreadUiState other)
                {
                    var rows = peer.ReadThreadUiStates();
                    return rows.Count == 2 && rows[source.ThreadId] == expected && rows[neighbor.ThreadId] == other &&
                        vm.ActiveThread?.ThreadId == neighbor.ThreadId && peer.ReadComposerDraft(neighbor.ThreadId) == draft &&
                        peer.ReadComposerQueue().Count == 0 && peer.ListThreads().All(thread => thread.Turns.Count == 0);
                }

                DragEventArgs Dispatch(RoutedEvent<DragEventArgs> routed)
                {
                    var hit = window.InputHitTest(target) as Interactive;
                    Require(hit is Visual visual && (ReferenceEquals(label, visual) || label.IsVisualAncestorOf(visual)),
                        "the routed transport originates at the actual label hit in the mounted window");
                    return DispatchTo(routed, hit!, window.TranslatePoint(target, hit!)!.Value);
                }

                DragEventArgs DispatchTo(RoutedEvent<DragEventArgs> routed, Interactive hit, Point position)
                {
                    var constructor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        .Single(c => c.GetParameters().Any(p => p.ParameterType == typeof(IDataTransfer)));
                    var args = constructor.GetParameters().Select<ParameterInfo, object>(p => p.ParameterType switch
                    {
                        var type when type.IsInstanceOfType(routed) => routed,
                        var type when type.IsInstanceOfType(transfer) => transfer!,
                        var type when type.IsInstanceOfType(hit) => hit!,
                        var type when type == typeof(Point) => position,
                        var type when type == typeof(KeyModifiers) => KeyModifiers.None,
                        var type when type == typeof(DragDropEffects) => DragDropEffects.None,
                        _ => throw new InvalidOperationException("Unexpected installed Avalonia drag constructor.")
                    }).ToArray();
                    var e = (DragEventArgs)constructor.Invoke(args);
                    hit!.RaiseEvent(e);
                    return e;
                }
            }
            finally
            {
                drag?.TrySetResult(DragDropEffects.None);
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
    }
}
