using System.Collections;
using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeQueueGuide()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-native-queue-guide-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
        using var run = new CancellationTokenSource();
        var thread = store.CreateThread("queue-guide-fixture", "Fixture", "Queue guide", Selection);
        var workspace = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
        var vmType = typeof(MainWindowViewModel);
        var ownerType = vmType.GetNestedType("NativeFollowUpOwner", BindingFlags.NonPublic)!;
        var scopeType = vmType.GetNestedType("ProviderExecutionScope", BindingFlags.NonPublic)!;
        var model = new ChatTurnViewModel(new("queue-guide-live", "An existing fixture turn", "", "Codex", "Fixture",
            "", DateTimeOffset.UtcNow.ToString("O"), [], [], Execution: new(Selection, null, null))) { IsLive = true };
        var identity = new NativeSteerTurnIdentity(Guid.NewGuid(), "fixture-session", "fixture-turn");
        var owner = Activator.CreateInstance(ownerType, run, identity.RunId, model)!;
        Field("_liveRuns").Add(thread.ThreadId, run);
        Field("_nativeFollowUps").Add(thread.ThreadId, owner);
        Field("_activeProviderExecutions").Add(thread.ThreadId,
            Activator.CreateInstance(scopeType, Selection, thread.RuntimeMode, thread.InteractionMode, true, true, null)!);
        var seen = new List<string>();
        var receipt = new TaskCompletionSource<NativeSteerReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lease = new NativeSteerLease(identity, new(Selection, thread.RuntimeMode, thread.InteractionMode), true,
            (request, _) => { seen.Add(request.Text); return new(receipt.Task); });
        ownerType.GetMethod("Register", hidden)!.Invoke(owner, [new ProviderNativeSteerRegistration(identity, lease)]);
        workspace.ActiveThread = thread with { Status = ThreadStatus.Running };
        const string main = "keep the separate main draft";
        const string firstText = "First follow up";
        const string secondText = "Second follow up";
        var queue = new ObservableCollection<QueuedPrompt>();
        Field("_queues")[thread.ThreadId] = queue;
        Enqueue(firstText, 1);
        Enqueue(secondText, 2);
        var first = queue[0];
        var second = queue[1];
        workspace.IsQueueExpanded = true;
        workspace.ComposerText = main;
        var editor = new Composer { DataContext = workspace };
        var window = new Window { Width = 900, Height = 670, Content = editor };
        window.Show();
        try
        {
            Pump(220);
            var input = editor.FindControl<TextBox>("QueuedEditInput")!;
            var modifiers = (OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control) | RawInputModifiers.Shift;
            var ordinary = editor.FindControl<TextBox>("MessageInput")!;
            var remove = ActionFor(second, "QueueRemoveButton");
            Require(remove.Focus(), "the tail remove button really owns keyboard focus");
            var awaiting = ownerType.GetProperty("AwaitingReceipt", hidden)!;
            awaiting.SetValue(owner, true);
            Require(!workspace.CanSteer, "no shortcut may send while the native receipt is pending");
            FireEnter(RawInputModifiers.Control);
            FireEnter(RawInputModifiers.Alt);
            Require(seen.Count == 0 && queue.SequenceEqual([first, second]) && store.ReadComposerQueue().Count == 2,
                "modified Enter on the focused remove button cannot fall through to deletion while the turn cannot steer");
            awaiting.SetValue(owner, false);
            Require(ordinary.Focus(), "the ordinary editor accepts focus before the queue edit gesture");
            ordinary.CaretIndex = ordinary.SelectionStart = ordinary.SelectionEnd = 0;
            window.KeyPress(Key.Up, RawInputModifiers.Alt, PhysicalKey.ArrowUp, null);
            window.KeyRelease(Key.Up, RawInputModifiers.Alt, PhysicalKey.ArrowUp, null);
            WaitFor(() => input.IsFocused && input.Text == secondText && Dash(second).Opacity > Dash(first).Opacity &&
                editor.GetVisualDescendants().OfType<Button>().Any(x =>
                    x.Name == "QueueEditCancelButton" && x.IsEffectivelyVisible && ReferenceEquals(x.DataContext, second)),
                "Alt+Up at the collapsed start edits just the tail, with its own emphasized outline and inline cancel");
            input.Text = "cancel this tail edit";
            Escape();
            Require(seen.Count == 0 && queue.SequenceEqual([first, second]) &&
                store.ReadComposerQueue().Select(x => x.Text).SequenceEqual([firstText, secondText]),
                "escaping the keyboard edit does not change either original queue receipt");
            Edit(first);
            input.Text = "first's unsaved edit";
            Press(); Release();
            Require(seen.Count == 0 && input.Text == "first's unsaved edit" && workspace.ComposerText == main &&
                store.ReadComposerQueue().Count == 2, "the head edit keeps the queue guide shortcut without dispatching or inserting a newline");
            Click(window, editor.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.CancelQueuedPromptEditCommand)));
            Edit(second);
            input.Text = "second's unsaved edit";
            Press();
            Require(seen.SequenceEqual([firstText]), "the native queued guide chord dispatches exactly the first saved body while editing the second row");
            Press(); // physical repeat before releasing the same key
            Require(seen.SequenceEqual([firstText]) && input.Text == "second's unsaved edit" && input.IsFocused &&
                workspace.ComposerText == main,
                "a held chord sends at most once and leaves both drafts and focus intact");
            Require(store.ReadComposerQueue().Single(item => item.Id == first.Id).Claimed,
                "the exact durable head is reserved ahead of an inert receipt");
            receipt.TrySetResult(new(identity.NativeTurnId));
            for (var i = 0; i < 80 && queue.Count != 1; i++) Pump(15);
            Require(queue.Single() == second && store.ReadComposerQueue().Single().Id == second.Id &&
                model.NativeSteerInputs.SequenceEqual([firstText]) && input.Text == "second's unsaved edit" &&
                workspace.ComposerText == main && input.IsFocused,
                "confirmed delivery consumes only the exact first row, never the second edit or the main draft");
            Release();
            Escape();
            ordinary.SelectAll();
            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            WaitFor(() => ordinary.IsFocused && string.IsNullOrEmpty(ordinary.Text) && workspace.ComposerText == "" &&
                workspace.Attachments.Count == 0 && !workspace.HasReplyDraft && workspace.CanSteer,
                "explicitly clearing the preserved ordinary draft enables the short steer chord");
            receipt = new(TaskCreationOptions.RunContinuationsAsynchronously);
            modifiers = RawInputModifiers.Control;
            Press();
            Press();
            Require(seen.SequenceEqual([firstText, secondText]) && queue.Single() == second &&
                store.ReadComposerQueue().Single() is { Claimed: true } held && held.Id == second.Id,
                "Ctrl+Enter and key repeat offer exactly the remaining saved row once and retain it before acknowledgement");
            receipt.SetResult(new(identity.NativeTurnId));
            WaitFor(() => queue.Count == 0 && store.ReadComposerQueue().Count == 0 &&
                model.NativeSteerInputs.SequenceEqual([firstText, secondText]), "the second receipt consumes only that row");
            Release();
            Require(ordinary.IsFocused && string.IsNullOrEmpty(ordinary.Text) && workspace.ComposerText == "" &&
                seen.SequenceEqual([firstText, secondText]) && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "the empty draft never receives a newline or starts a new turn");

            Enqueue("Third follow up", 3);
            Enqueue("Fourth follow up", 4);
            vmType.GetMethod("NotifyQueue", hidden)!.Invoke(workspace, []);
            Pump(100);
            var third = queue[0];
            var fourth = queue[1];
            var tailSend = ActionFor(fourth, "QueueSendNowButton");
            Require(tailSend.Focus(), "the later send button really owns keyboard focus");
            receipt = new(TaskCreationOptions.RunContinuationsAsynchronously);
            FireEnter((OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control) | RawInputModifiers.Shift);
            Require(seen.Last() == third.Text && seen.Count == 3 &&
                store.ReadComposerQueue().Single(item => item.Id == third.Id).Claimed &&
                !store.ReadComposerQueue().Single(item => item.Id == fourth.Id).Claimed,
                "the focused tail button cannot turn the queue-head chord into a tail send");
            receipt.SetResult(new(identity.NativeTurnId));
            WaitFor(() => queue.Count == 1 && queue[0] == fourth, "the new head alone settles");
            Require(ActionFor(fourth, "QueueRemoveButton").Focus(), "the remaining remove button accepts focus");
            FireEnter(RawInputModifiers.None);
            WaitFor(() => queue.Count == 0 && store.ReadComposerQueue().Count == 0,
                "plain Enter still activates the focused native button");

            Enqueue("Receipt unknown after delivery", 5);
            var uncertain = queue.Single() with { NeedsReview = true, RequiresManualStart = true };
            Require(store.TryClaimComposerPrompt(thread.ThreadId, uncertain.Id), "the uncertain fixture has a durable claim");
            queue[0] = uncertain;
            vmType.GetMethod("NotifyQueue", hidden)!.Invoke(workspace, []);
            workspace.ComposerText = main;
            WaitFor(() => ordinary.Text == main, "the independent draft is still editable");
            RunTimerLoop();
            WaitFor(() => store.ReadComposerDraft(thread.ThreadId) == main, "the independent draft is saved before recovery");
            Click(window, ActionFor(uncertain, "QueueEditButton"), 150);
            Require(workspace.ActiveThread?.ThreadId == thread.ThreadId && !workspace.IsEditingQueuedPrompt &&
                ordinary.Text == main && workspace.ComposerText == main && store.ReadComposerDraft(thread.ThreadId) == main &&
                queue.Single() == uncertain && store.ReadComposerQueue().Single() is { Claimed: true } locked &&
                locked.Id == uncertain.Id && locked.Text == uncertain.Text && seen.Count == 3 &&
                (workspace.AttachmentFeedback is "此消息发送结果未知。请先处理当前草稿，再取回核对。" or "Delivery of this message is uncertain. Finish or clear your current draft before retrieving it for review."),
                "recovering an uncertain receipt with an occupied composer preserves both drafts without enqueuing or sending");
            Require(ordinary.Focus(), "the user can return to the independent draft");
            ordinary.SelectAll();
            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            WaitFor(() => workspace.ComposerText == "" && string.IsNullOrEmpty(ordinary.Text), "the user explicitly clears the independent draft");
            Click(window, ActionFor(uncertain, "QueueEditButton"), 150);
            WaitFor(() => ordinary.IsFocused && ordinary.Text == uncertain.Text && workspace.ComposerText == uncertain.Text &&
                queue.Count == 0 && store.ReadComposerQueue().Count == 0 && store.ReadComposerDraft(thread.ThreadId) == uncertain.Text &&
                seen.Count == 3, "the empty composer can retrieve the uncertain message without sending it");

            Enqueue("The provider declines this follow-up", 6);
            var rejected = queue.Single();
            vmType.GetMethod("NotifyQueue", hidden)!.Invoke(workspace, []);
            receipt = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Pump(100);
            Click(window, ActionFor(rejected, "QueueSendNowButton"), 100);
            WaitFor(() => seen.Count == 4 && seen.Last() == rejected.Text && store.ReadComposerQueue().Single().Claimed,
                "the exact queued message reaches the native provider before a rejection");
            receipt.SetResult(new(null, Rejected: true));
            WaitFor(() => queue.Single() == rejected && !store.ReadComposerQueue().Single().Claimed && workspace.CanSteer,
                "a definite rejection releases the exact persisted row safely");
            Require(ordinary.Text == uncertain.Text && workspace.ComposerText == uncertain.Text,
                "a rejected queue send never changes the independent composer");
            var notice = editor.FindControl<TextBlock>("AttachmentFeedbackLabel")!;
            Require(notice.IsEffectivelyVisible && notice.Text is
                "智能体拒绝了本次引导，草稿已保留。" or "The assistant declined this guidance. Your draft was kept.",
                "the native composer visibly reports a rejected queued follow-up");

            receipt = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Click(window, ActionFor(rejected, "QueueSendNowButton"), 100);
            WaitFor(() => seen.Count == 5 && seen.Last() == rejected.Text && store.ReadComposerQueue().Single().Claimed,
                "retry offers only the previously rejected row");
            receipt.SetResult(new(identity.NativeTurnId));
            WaitFor(() => queue.Count == 0 && store.ReadComposerQueue().Count == 0 && workspace.CanSteer,
                "retry receives an acknowledgement and removes only the retried message");
            Require(!notice.IsEffectivelyVisible && workspace.AttachmentFeedback.Length == 0 &&
                ordinary.Text == uncertain.Text && workspace.ComposerText == uncertain.Text,
                "successful retry clears its stale rejection notice without touching the independent draft");

            Button ActionFor(QueuedPrompt row, string name) => editor.GetVisualDescendants().OfType<Button>()
                .Single(x => x.Name == name && x.IsEffectivelyVisible && ReferenceEquals(x.DataContext, row));
            void FireEnter(RawInputModifiers keys)
            {
                window.KeyPress(Key.Enter, keys, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, keys, PhysicalKey.Enter, null);
                Pump(90);
            }

            Control Dash(QueuedPrompt row) => editor.GetVisualDescendants().OfType<Control>()
                .Single(x => x.Name == "QueuedPromptDash" && x.IsEffectivelyVisible && ReferenceEquals(x.DataContext, row));
            void Escape()
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                WaitFor(() => !workspace.IsEditingQueuedPrompt && ordinary.IsFocused && ordinary.Text == main &&
                    workspace.ComposerText == main, "Escape restores focus and preserves the ordinary draft");
            }
            void Edit(QueuedPrompt prompt)
            {
                var button = editor.GetVisualDescendants().OfType<Button>().Single(candidate =>
                    candidate.IsEffectivelyVisible && candidate.Name == "QueueEditButton" &&
                    candidate.Content is SymbolIcon { IconKey: "PenIcon" } && ReferenceEquals(candidate.DataContext, prompt));
                Click(window, button, 150);
                Require(input.IsFocused && input.Text == prompt.Text, "the native queue row opens its own focused editor");
            }
            void Press()
            {
                window.KeyPress(Key.Enter, modifiers, PhysicalKey.Enter, null);
                Pump(90);
            }
            void Release()
            {
                window.KeyRelease(Key.Enter, modifiers, PhysicalKey.Enter, null);
                Pump(50);
            }
        }
        finally
        {
            window.Close();
            vmType.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            store.Dispose();
            fixture.Delete(recursive: true);
        }

        IDictionary Field(string name) => (IDictionary)vmType.GetField(name, hidden)!.GetValue(workspace)!;
        void Enqueue(string body, long order)
        {
            var id = Guid.NewGuid();
            Require(store.TryQueueComposerPrompt(new(id, thread.ThreadId, body, Selection,
                thread.RuntimeMode, thread.InteractionMode, order), promote: false), "real first and second queue rows are persisted");
            queue.Add(new(id, Selection, new ComposerSubmission(body, [], Selection.InstanceId, [],
                RuntimeCeiling: thread.RuntimeMode, InteractionCeiling: thread.InteractionMode, ComposerQueueId: id)));
        }
    }
}
