using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeModelPickRetry()
    {
        var store = new ModelPickFailureFixture();
        var thread = store.CreateThread("fixture", "Fixture", "Model retry", Selection);
        var untouched = store.CreateThread("fixture", "Fixture", "Unaffected thread", Selection);
        const string target = "uncommitted-target";
        var workspace = new MainWindowViewModel(store, staticPreview: true);
        ModelDescriptor[] models =
        [
            new(Selection.ModelId, "Original", Selection.Driver, ["default"], "default"),
            new(target, "Alternative", Selection.Driver, ["default"], "default"),
        ];
        ProviderInstanceInfo[] catalog = [new(Selection.InstanceId, Selection.Driver, "Offline fixture", "", true, true, models)];
        typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, catalog);
        workspace.ActiveThread = null;
        workspace.ActiveThread = thread;
        workspace.ModelSearch = target;

        Pick();
        Require(store.Attempts.Count == 1 && store.GetThread(thread.ThreadId)?.Selection == Selection &&
            workspace.AttachmentFeedback.Length > 0 && SwitchCount(thread.ThreadId) == 0,
            "the first failed persistence attempt leaves committed model and history untouched");
        Pick();
        var expected = Selection with { ModelId = target };
        Require(store.Attempts.SequenceEqual([(thread.ThreadId, expected), (thread.ThreadId, expected)]) &&
            store.GetThread(thread.ThreadId)?.Selection == expected && SwitchCount(thread.ThreadId) == 1,
            "an explicit re-pick after failure retries the same payload and commits once");
        Require(store.GetThread(untouched.ThreadId)?.Selection == Selection && SwitchCount(untouched.ThreadId) == 0 &&
            store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.GetThread(untouched.ThreadId)!.Turns.Count == 0,
            "the retry writes only local selection metadata for the intended thread; it never sends");
        Console.WriteLine("T3 model pick retry: first local failure is retryable, stores the same revision once, no send.");

        void Pick() => workspace.SelectModelCommand.Execute(workspace.PickerModels.Single(item => item.Model.Id == target));
        int SwitchCount(string id) => store.GetEvents(id).Count(item => item.EventType == "thread.model_switched");
    }

    private sealed class ModelPickFailureFixture : IOrchestrationEngine
    {
        private readonly InMemoryOrchestrationEngine _inner = new();
        internal List<(string Thread, ModelSelection Selection)> Attempts { get; } = [];
        public IReadOnlyList<ThreadRecord> ListThreads() => _inner.ListThreads();
        public ThreadRecord? GetThread(string threadId) => _inner.GetThread(threadId);
        public IReadOnlyList<OrchestrationEvent> GetEvents(string threadId) => _inner.GetEvents(threadId);
        public ThreadRecord CreateThread(string projectId, string projectName, string title, ModelSelection selection,
            RuntimeMode defaultMode = RuntimeMode.Auto) => _inner.CreateThread(projectId, projectName, title, selection, defaultMode);
        public ThreadRecord SwitchModel(string threadId, ModelSelection newSelection)
        {
            Attempts.Add((threadId, newSelection));
            if (Attempts.Count == 1) throw new SyntheticPickFailure();
            return _inner.SwitchModel(threadId, newSelection);
        }
        public ThreadRecord ForkThread(ThreadRecord source, string turnId, string title) => throw new NotSupportedException();
        public ThreadRecord SetRuntimeMode(string threadId, RuntimeMode mode) => throw new NotSupportedException();
        public ThreadRecord SetInteractionMode(string threadId, InteractionMode mode) => throw new NotSupportedException();
        public ChatTurnRecord AppendTurn(string threadId, string userPrompt, string assistantReply, ModelSelection selection,
            IReadOnlyList<TurnActivityItem>? activities = null, IReadOnlyList<InlineFileReference>? files = null,
            IReadOnlyList<MessageAttachment>? attachments = null, TurnExecutionInfo? execution = null, TurnWorkLog? workLog = null,
            TurnReplyReference? replyTo = null) => throw new NotSupportedException("The model chooser must never append a turn.");
    }

    private sealed class SyntheticPickFailure : DbException { }
}
