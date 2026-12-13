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
            Edit(first);
            input.Text = "first's unsaved edit";
            Press(); Release();
            Require(seen.Count == 0 && input.Text == "first's unsaved edit" && workspace.ComposerText == main &&
                store.ReadComposerQueue().Count == 2, "the head edit keeps the queue guide shortcut without dispatching or inserting a newline");
            Click(window, editor.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, workspace.CancelQueuedPromptEditCommand)));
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

            void Edit(QueuedPrompt prompt)
            {
                var button = editor.GetVisualDescendants().OfType<Button>().Single(candidate =>
                    candidate.Content is SymbolIcon { IconKey: "WorkSquarePenIcon" } && ReferenceEquals(candidate.DataContext, prompt));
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
