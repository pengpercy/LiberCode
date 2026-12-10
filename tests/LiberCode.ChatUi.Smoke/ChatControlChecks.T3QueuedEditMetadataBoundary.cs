using System.Collections.ObjectModel;
using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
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

        workspace.ComposerText = "";
        queue.Add(original);
        Invoke("OpenQueuedPromptEditor", thread.ThreadId, original);
        const string authored = "  Keep this unsent edit\nexactly as typed";
        workspace.QueuedEditText = authored;
        queue.Clear();
        Invoke("RefreshQueuedPromptEditor");
        Invoke("RefreshQueuedPromptEditor");
        Require(workspace.ComposerText == authored && workspace.ReplyDraft is null && workspace.Attachments.Count == 0 &&
                !workspace.IsEditingQueuedPrompt && queue.Count == 0 && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
            "when the unchanged main draft is empty, preserve only edited text once and never submit or restore the queue row");

        workspace.ComposerText = "";
        queue.Add(original);
        Invoke("OpenQueuedPromptEditor", thread.ThreadId, original);
        workspace.QueuedEditText = "Do not overwrite a touched draft, even after it becomes empty again";
        workspace.ComposerText = "User typed this";
        workspace.ComposerText = "";
        queue.Clear();
        Invoke("RefreshQueuedPromptEditor");
        Require(workspace.ComposerText.Length == 0 && !workspace.IsEditingQueuedPrompt,
            "the main draft losing and regaining its empty value does not restore queue edit ownership");

        queue.Add(original);
        Invoke("OpenQueuedPromptEditor", thread.ThreadId, original);
        workspace.QueuedEditText = "Do not merge over another editor's updated row";
        queue[0] = updated;
        Invoke("RefreshQueuedPromptEditor");
        Require(workspace.ComposerText.Length == 0 && queue.Single() == updated && !workspace.IsEditingQueuedPrompt,
            "a changed snapshot for the same queue ID is not a departed queue row");

        queue[0] = original;
        Invoke("OpenQueuedPromptEditor", thread.ThreadId, original);
        workspace.QueuedEditText = "  /compact";
        queue.Clear();
        Invoke("RefreshQueuedPromptEditor");
        Require(workspace.ComposerText.Length == 0 && !workspace.IsEditingQueuedPrompt,
            "a command-shaped queue edit does not transfer into the main composer");

        queue.Add(original);
        Invoke("OpenQueuedPromptEditor", thread.ThreadId, original);
        workspace.QueuedEditText = "Do not restore an earlier composer visit";
        var sibling = engine.CreateThread("queue-edit-fixture", "Fixture", "Sibling", Selection);
        workspace.ActiveThread = sibling;
        queue.Clear();
        workspace.ActiveThread = thread;
        Invoke("RefreshQueuedPromptEditor");
        Require(workspace.ComposerText.Length == 0 && !workspace.IsEditingQueuedPrompt,
            "leaving and returning to the composer cannot revive edits from an earlier visit");

        VerifyDurableSiblingDraftIsKept();

        void Invoke(string method, params object[] args) =>
            typeof(MainWindowViewModel).GetMethod(method, flags)!.Invoke(workspace, args);

        void VerifyDurableSiblingDraftIsKept()
        {
            var folder = Directory.CreateTempSubdirectory("libercode-queue-edit-draft-");
            MainWindowViewModel? desktop = null;
            try
            {
                var database = Path.Combine(folder.FullName, "fixture.sqlite");
                using var owner = new SqliteOrchestrationEngine(database);
                using var otherWindow = new SqliteOrchestrationEngine(database);
                const string project = "fixture-queue-edit-draft";
                owner.WriteSetting($"project.location:{project}", folder.FullName);
                var persisted = owner.CreateThread(project, "Fixture", "Queue edit owner", Selection);
                desktop = new MainWindowViewModel(owner) { ActiveThread = persisted };
                try
                {
                    var durableQueue = new ObservableCollection<QueuedPrompt> { original };
                    var durableQueues = (Dictionary<string, ObservableCollection<QueuedPrompt>>)typeof(MainWindowViewModel)
                        .GetField("_queues", flags)!.GetValue(desktop)!;
                    durableQueues[persisted.ThreadId] = durableQueue;
                    typeof(MainWindowViewModel).GetMethod("OpenQueuedPromptEditor", flags)!
                        .Invoke(desktop, [persisted.ThreadId, original]);
                    desktop.QueuedEditText = "Must not replace sibling draft";
                    otherWindow.WriteComposerDraft(persisted.ThreadId, "Saved in the sibling window");
                    durableQueue.Clear();
                    typeof(MainWindowViewModel).GetMethod("RefreshQueuedPromptEditor", flags)!.Invoke(desktop, []);
                    Require(desktop.ComposerText.Length == 0 && !desktop.IsEditingQueuedPrompt &&
                            otherWindow.ReadComposerDraftWriteGuard(persisted.ThreadId).Body == "Saved in the sibling window",
                        "a sibling's new persisted draft wins even if the current window never displayed it");

                    var absent = owner.CreateThread(project, "Fixture", "Absent durable draft", Selection);
                    desktop.ActiveThread = absent;
                    Require(otherWindow.ReadComposerDraftWriteGuard(absent.ThreadId).Body is null,
                        "a separate thread starts with no persisted draft");
                    var newQueue = new ObservableCollection<QueuedPrompt> { original };
                    durableQueues[absent.ThreadId] = newQueue;
                    typeof(MainWindowViewModel).GetMethod("OpenQueuedPromptEditor", flags)!
                        .Invoke(desktop, [absent.ThreadId, original]);
                    const string restored = "  Retain the authored draft\nwithout sending";
                    desktop.QueuedEditText = restored;
                    newQueue.Clear();
                    var refresh = typeof(MainWindowViewModel).GetMethod("RefreshQueuedPromptEditor", flags)!;
                    refresh.Invoke(desktop, []);
                    var saved = otherWindow.ReadComposerDraftWriteGuard(absent.ThreadId);
                    Require(saved.Body == restored && saved.ReplyTurnId is null && saved.AttachmentsJson is null &&
                            desktop.ComposerText == restored && !desktop.IsEditingQueuedPrompt && newQueue.Count == 0 &&
                            otherWindow.GetThread(absent.ThreadId)!.Turns.Count == 0,
                        "the first expiry writes only authored text to SQLite and never sends or restores the queued row");
                    otherWindow.WriteComposerDraft(absent.ThreadId, "A subsequent independent save");
                    refresh.Invoke(desktop, []);
                    Require(otherWindow.ReadComposerDraftWriteGuard(absent.ThreadId).Body == "A subsequent independent save",
                        "a repeated expiry observation does not write the recovered draft again");
                }
                finally
                {
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", flags)!.Invoke(desktop, []);
                }
            }
            finally { folder.Delete(recursive: true); }
        }
    }
}
