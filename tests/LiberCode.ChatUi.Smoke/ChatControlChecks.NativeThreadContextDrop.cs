using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen threadContextDrag.browser.test.tsx:28. Reuse one mounted editor across visits.
    internal static void NativeThreadContextDrop(bool checkFreshDedup = false)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("native-thread-context-drop-");
        try
        {
            var database = Path.Combine(fixture.FullName, "desktop.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("project.location:fixture", fixture.CreateSubdirectory("work").FullName);
            var a = store.CreateThread("fixture", "Fixture", "First", Selection);
            var b = store.CreateThread("fixture", "Fixture", "Second", Selection);
            var source = store.CreateThread("fixture", "Fixture", "Source", Selection);
            store.WriteComposerDraft(a.ThreadId, "First draft");
            var link = $"[Source](<t3-thread://v2/local/{source.ThreadId}>) ";
            var secondDraft = checkFreshDedup
                ? "---\nmetadata: " + link.TrimEnd() + "\n---\n\n" +
                  "```md\n" + link.TrimEnd() + "\n```\n\n" +
                  "`inline literal begins\n" + link.TrimEnd() + "\nand ends`\n\nSecond draft"
                : "Second draft";
            store.WriteComposerDraft(b.ThreadId, secondDraft);
            store.WriteComposerDraft(source.ThreadId, "Source draft");
            var vm = new MainWindowViewModel(store) { ActiveThread = a };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1460, Height = 910, DataContext = vm };
            TaskCompletionSource<DragDropEffects>? pending = null;
            try
            {
                window.Show();
                Pump(250);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                var input = composer.FindControl<Border>("InputCard")!;
                var hook = typeof(WorkspaceSidebar).GetProperty("SessionDragTransport", hidden);
                var session = DataFormat.CreateStringApplicationFormat("libercode-session-id");
                var grant = DataFormat.CreateStringApplicationFormat("libercode-session-draft-grant");
                IDataTransfer? sent = null;
                Point last = default;
                var starts = 0;
                Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>> transport = (_, data, effects) =>
                {
                    starts++;
                    sent = data;
                    pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    return pending.Task;
                };
                hook?.SetValue(sidebar, transport);

                Require(editor.Text == "First draft", "the shared Composer starts in A");
                vm.SelectThreadCommand.Execute(b);
                Pump(270);
                Require(editor.IsEffectivelyVisible && editor.Text == secondDraft && vm.ActiveThread?.ThreadId == b.ThreadId,
                    "the same native editor now owns B");
                var current = Begin();
                var hover = Dispatch(DragDrop.DragOverEvent, current);
                var accepted = Dispatch(DragDrop.DropEvent, current);
                Pump(100);
                Require(editor.Text == secondDraft + " " + link && vm.ComposerText == editor.Text,
                    "the reused Composer must append the dropped local thread to B alone");
                Require(starts == 1 && current.TryGetValue(session) == source.ThreadId &&
                    current.TryGetValue(grant) is { Length: > 0 } && !current.Formats.Contains(DataFormat.Text) &&
                    !current.Formats.Contains(DataFormat.File) && hover.Handled && hover.DragEffects == DragDropEffects.Move &&
                    accepted.Handled && accepted.DragEffects == DragDropEffects.Move,
                    "one real row drag emits only a private reference and the editor claims it");
                Reject(current);
                RowDrop(current, move: false); // Composer consumed it; the native drag loop is still open.
                Release();
                Reject(current);
                Flush();
                Require(store.ReadComposerDraft(b.ThreadId) == secondDraft + " " + link && editor.Text == vm.ComposerText,
                    "repeated drop delivery must not duplicate the reference");

                if (checkFreshDedup)
                {
                    const string renamed = "Renamed source";
                    var first = secondDraft + " " + link;
                    var before = store.ReadComposerDraftWriteGuard(b.ThreadId);
                    vm.RenameThread(vm.Threads.Single(row => row.ThreadId == source.ThreadId), renamed);
                    Require(vm.Threads.Single(row => row.ThreadId == source.ThreadId).Title == renamed &&
                        store.GetThread(source.ThreadId)?.Title == renamed && editor.Text == first &&
                        store.ReadComposerDraftWriteGuard(b.ThreadId) == before,
                        "the real rename changes the source title without rewriting the existing live/durable draft label");
                    var second = Begin();
                    Require(starts == 2 && current.TryGetValue(grant) is { Length: > 0 } priorNonce &&
                        second.TryGetValue(grant) is { Length: > 0 } freshNonce && freshNonce != priorNonce &&
                        second.TryGetValue(session) == source.ThreadId,
                        "a separate real pointer drag authorizes the same exact source under a newly issued native grant");
                    var repeatHover = Dispatch(DragDrop.DragOverEvent, second);
                    Require(repeatHover.Handled && repeatHover.DragEffects == DragDropEffects.Move,
                        "the same local source is a valid drop target even when it needs no text change");
                    Require(editor.Focus(), "the captured composer caret is owned before delivery");
                    editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 2;
                    Console.WriteLine("W1134 native preflight: renamed local source has a new valid grant; fenced literal and first active link remain.");
                    var duplicate = Dispatch(DragDrop.DropEvent, second);
                    if (editor.Text != first)
                        Console.WriteLine("W1134 native old outcome: a second valid local drag appended another reference for the same thread.");
                    Require(duplicate.Handled && duplicate.DragEffects == DragDropEffects.Move &&
                        editor.Text == first && editor.CaretIndex == 2 && editor.SelectionStart == 2 && editor.SelectionEnd == 2,
                        "W1134 red: a different valid grant for the same local thread must preserve its first link and caret.");
                    Reject(second);
                    Release();
                    Flush();
                    Require(store.ReadComposerDraftWriteGuard(b.ThreadId) == before &&
                        store.ReadComposerDraft(b.ThreadId) == first,
                        "duplicate detection consumes only the grant and does not revise the durable draft");
                    vm.RenameThread(vm.Threads.Single(row => row.ThreadId == a.ThreadId), renamed);
                    var distinct = Begin(a.ThreadId);
                    Require(starts == 3 && distinct.TryGetValue(session) == a.ThreadId &&
                        Dispatch(DragDrop.DropEvent, distinct).DragEffects == DragDropEffects.Move,
                        "a separate source with the same renamed title is not falsely deduplicated");
                    Release();
                    Flush();
                    var expected = first + NativeThreadLinks.FormatLocal(a.ThreadId, renamed) + " ";
                    Require(editor.Text == expected && vm.ComposerText == expected,
                        "the first old label remains and only the distinct ID adds a new marker");
                    using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                    vm.SelectThreadCommand.Execute(vm.Threads.Single(row => row.ThreadId == a.ThreadId));
                    Pump(270);
                    vm.SelectThreadCommand.Execute(vm.Threads.Single(row => row.ThreadId == b.ThreadId));
                    Pump(270);
                    Require(editor.Text == expected && reopened.ReadComposerDraft(b.ThreadId) == expected &&
                        reopened.ReadComposerDraft(a.ThreadId) == "First draft" && reopened.ReadComposerDraft(source.ThreadId) == "Source draft" &&
                        reopened.ListThreads().Count == 3 && reopened.ListThreads().All(thread => thread.Turns.Count == 0) &&
                        reopened.ReadComposerQueue().Count == 0 && vm.Attachments.Count == 0,
                        "same-database reopen restores one original active marker, plus only the independent same-title ID");
                    Console.WriteLine("W1134 native local thread drop: fresh same-ID grant deduplicates, original label survives reopen, same-title ID stays independent.");
                    return;
                }

                var stale = Begin();
                Reject(Transfer("not-the-active-nonce"));
                vm.SelectThreadCommand.Execute(a);
                Pump(240);
                Require(editor.Text == "First draft", "A remains a distinct draft");
                Reject(stale);
                vm.SelectThreadCommand.Execute(b);
                Pump(240);
                Reject(stale);
                Release();
                Require(editor.Text == "Second draft " + link, "returning to B cannot revive a previous visit's drag");

                var start = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && AutomationProperties.GetName(button) is "新建会话" or "New conversation");
                Click(window, start, 350);
                Require(vm.IsNamedProjectDraft && vm.DraftProject?.Id == "fixture" && editor.Focus(),
                    "the same native editor moves to the unsent project start page");
                window.KeyTextInput("Plan");
                Pump(180);
                var fresh = Begin();
                Require(Dispatch(DragDrop.DropEvent, fresh).DragEffects == DragDropEffects.Move,
                    "an independent fresh drag can reference a thread on the start page");
                Release();
                Flush();
                Require(starts == 3 && vm.ActiveThread is null && editor.Text == "Plan " + link && vm.Attachments.Count == 0 &&
                    store.ReadProjectComposerDraft("fixture")?.Body == "Plan " + link &&
                    store.ReadComposerDraft(a.ThreadId) == "First draft" && store.ReadComposerDraft(b.ThreadId) == "Second draft " + link &&
                    store.ReadComposerDraft(source.ThreadId) == "Source draft" && store.ListThreads().Count == 3 &&
                    store.ListThreads().All(t => t.Turns.Count == 0) && store.ReadComposerQueue().Count == 0,
                    "independent durable drafts, no source mutation, new conversation, submission or enqueue");

                var reorder = Begin();
                var mixed = Transfer(reorder.TryGetValue(grant));
                mixed.Add(DataTransferItem.Create(DataFormat.Text, "not a text import"));
                var unreadable = Transfer(null);
                unreadable.Add(DataTransferItem.Create(grant, () => throw new IOException("unavailable grant")));
                foreach (var invalid in new[] { Transfer(null), Transfer("wrong grant"), mixed, unreadable })
                {
                    Reject(invalid);
                    RowDrop(invalid, move: false);
                }
                RowDrop(reorder, move: true);
                Reject(reorder);
                RowDrop(reorder, move: false);
                Release();
                Require(editor.Text == "Plan " + link && vm.Attachments.Count == 0,
                    "row drops do not mutate the project draft");

                // The active thread cannot reference itself, but can still be reordered.
                vm.SelectThreadCommand.Execute(source);
                Pump(600);
                Require(editor.Text == "Source draft", "the source owns its original draft");
                var ordinary = Begin();
                Require(!ordinary.Formats.Contains(grant), "self-drag has no draft grant");
                Reject(ordinary);
                RowDrop(ordinary, move: true);
                Release();
                Require(editor.Text == "Source draft" && vm.ActiveThread?.ThreadId == source.ThreadId &&
                    store.ReadProjectComposerDraft("fixture")?.Body == "Plan " + link,
                    "ordinary row ordering is independent of Composer admission");

                void RowDrop(IDataTransfer data, bool move)
                {
                    var before = vm.RecentThreads.Select(row => row.Thread.ThreadId).ToArray();
                    var after = before[0] == source.ThreadId;
                    var destination = after ? before[^1] : before[0];
                    var target = VisibleRow(destination);
                    var point = new Point(15, after ? target.Bounds.Height - 1 : 1);
                    var over = Dispatch(DragDrop.DragOverEvent, data, target, point);
                    var result = Dispatch(DragDrop.DropEvent, data, target, point);
                    var expected = move ? DragDropEffects.Move : DragDropEffects.None;
                    Require(over.Handled && over.DragEffects == expected && result.Handled && result.DragEffects == expected,
                        $"only a fresh, unmixed row drag can reorder: move={move}, over={over.DragEffects}, drop={result.DragEffects}");
                    if (move) Pump(240);
                    var order = vm.RecentThreads.Select(row => row.Thread.ThreadId).ToArray();
                    var sourceY = VisibleRow(source.ThreadId).TranslatePoint(default, window)!.Value.Y;
                    var targetY = VisibleRow(destination).TranslatePoint(default, window)!.Value.Y;
                    Require(move ? (after ? order[^1] : order[0]) == source.ThreadId &&
                        (after ? sourceY > targetY : sourceY < targetY) : order.SequenceEqual(before),
                        "only an admitted drop changes the mounted conversation order");
                }

                Button VisibleRow(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow item && item.Thread.ThreadId == id);

                void Flush() => typeof(MainWindowViewModel).GetMethod("FlushComposerTextDraft", hidden)!.Invoke(vm, null);
                DataTransfer Transfer(string? nonce)
                {
                    var data = new DataTransfer();
                    data.Add(DataTransferItem.Create(session, source.ThreadId));
                    if (nonce is not null) data.Add(DataTransferItem.Create(grant, nonce));
                    return data;
                }
                Button AimSource(string id)
                {
                    // A project draft flush inserts a row above RecentThreads. Move off
                    // the old coordinates, then wait for a live hit after hover layout.
                    window.MouseMove(new Point(window.ClientSize.Width - 35, 90));
                    for (var attempt = 0; attempt < 50; attempt++)
                    {
                        Pump(30);
                        var row = VisibleRow(id);
                        if (!row.IsEffectivelyEnabled || row.Bounds.Width <= 0 || row.Bounds.Height <= 0) continue;
                        var point = Center(row, window);
                        window.MouseMove(point);
                        Pump(30);
                        if (ReferenceEquals(VisibleRow(id), row) && Center(row, window) == point &&
                            window.InputHitTest(point) is Visual hit &&
                            ReferenceEquals(hit.FindAncestorOfType<Button>(includeSelf: true), row)) return row;
                    }
                    throw new InvalidOperationException("the source row never became a stable pointer target");
                }

                IDataTransfer Begin(string? id = null)
                {
                    var row = AimSource(id ?? source.ThreadId);
                    // Old builds have no replaceable platform transport. Deliver their exact
                    // one-format row payload to the same real Drop route, not an OS drag.
                    if (hook is null) return Transfer(null);
                    sent = null;
                    var point = Center(row, window);
                    window.MouseDown(point, MouseButton.Left);
                    last = new Point(point.X - 19, point.Y);
                    window.MouseMove(last, RawInputModifiers.LeftMouseButton);
                    Pump(120);
                    Require(sent is not null && row.Classes.Contains("dragging"),
                        $"the visible row starts a real pointer drag: starts={starts}, sent={sent is not null}, point={point}, dragging={row.Classes.Contains("dragging")}");
                    return sent!;
                }
                void Release()
                {
                    window.MouseUp(last, MouseButton.Left);
                    Require(pending!.TrySetResult(DragDropEffects.None), "complete the active native drag exactly once");
                    var label = sidebar.FindControl<Grid>("PinnedDragLabel")!;
                    for (var attempt = 0; attempt < 50 && label.IsVisible; attempt++) Pump(30);
                    Require(!label.IsVisible, "the prior native drag released its row before another press");
                    Pump(100);
                }
                void Reject(IDataTransfer value)
                {
                    var before = editor.Text;
                    var result = Dispatch(DragDrop.DropEvent, value);
                    Require(result.Handled && result.DragEffects == DragDropEffects.None && editor.Text == before,
                        "a consumed, forged or stale row payload is refused without an edit");
                }
                DragEventArgs Dispatch(RoutedEvent<DragEventArgs> routed, IDataTransfer transfer,
                    Control? receiver = null, Point? point = null)
                {
                    receiver ??= input;
                    var factory = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        .Single(item => item.GetParameters().Any(parameter => parameter.ParameterType == typeof(IDataTransfer)));
                    var parameters = factory.GetParameters().Select<ParameterInfo, object>(parameter => parameter.ParameterType switch
                    {
                        var type when type.IsInstanceOfType(routed) => routed,
                        var type when type.IsInstanceOfType(transfer) => transfer,
                        var type when type == typeof(Point) => point ?? new Point(100, 50),
                        var type when type == typeof(KeyModifiers) => KeyModifiers.None,
                        var type when type == typeof(DragDropEffects) => DragDropEffects.Move,
                        var type when type.IsInstanceOfType(receiver) => receiver,
                        _ => throw new InvalidOperationException("Unexpected installed Avalonia drag event signature.")
                    }).ToArray();
                    var delivery = (DragEventArgs)factory.Invoke(parameters);
                    delivery.DragEffects = DragDropEffects.Move;
                    receiver.RaiseEvent(delivery);
                    return delivery;
                }
            }
            finally
            {
                pending?.TrySetResult(DragDropEffects.None);
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
