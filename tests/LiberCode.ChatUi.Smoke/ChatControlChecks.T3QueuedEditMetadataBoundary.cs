using System.Collections.ObjectModel;
using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeQueuedEditMetadataBoundary()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("queue-edit-fixture", "Fixture", "Queued metadata", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true)
        {
            ActiveThread = thread,
            ComposerText = "Separate draft"
        };
        var reply = new TurnReplyReference(thread.ThreadId, "earlier-fixture", "An inert quoted excerpt");
        var original = new QueuedPrompt(Guid.NewGuid(), Selection,
            new ComposerSubmission("Original queued body", [], Selection.InstanceId, [], ReplyTo: reply));
        var queue = new ObservableCollection<QueuedPrompt> { original };
        var queues = (Dictionary<string, ObservableCollection<QueuedPrompt>>)typeof(MainWindowViewModel)
            .GetField("_queues", flags)!.GetValue(workspace)!;
        queues[thread.ThreadId] = queue;

        // Use the production local edit transitions, not the send/recovery actions.
        Invoke("OpenQueuedPromptEditor", thread.ThreadId, original);
        workspace.QueuedEditText = "New queued body";
        Invoke("SaveQueuedPromptEdit");
        var updated = queue.Single();
        Require(updated.Id == original.Id && updated.Text == "New queued body" &&
                updated.Selection == original.Selection && updated.Submission.ReplyTo == reply &&
                workspace.ComposerText == "Separate draft" && !workspace.IsEditingQueuedPrompt,
            "a native text-only queue edit preserves the row's captured model and reply without copying to the main draft");

        Invoke("OpenQueuedPromptEditor", thread.ThreadId, updated);
        workspace.QueuedEditText = "Discard this stale edit only";
        queue.Clear();
        Invoke("RefreshQueuedPromptEditor");
        Require(!workspace.IsEditingQueuedPrompt && workspace.QueuedEditText.Length == 0 &&
                queue.Count == 0 && workspace.ComposerText == "Separate draft" &&
                engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
            "an inert row disappearance clears that edit alone without resurrecting the row or changing the draft");

        void Invoke(string method, params object[] args) =>
            typeof(MainWindowViewModel).GetMethod(method, flags)!.Invoke(workspace, args);
    }
}
