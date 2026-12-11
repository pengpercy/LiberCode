using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeQueuedEditProviderRoute()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var scratch = Directory.CreateTempSubdirectory("libercode-queued-edit-route-");
        var path = Path.Combine(scratch.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(path);
        using var otherStore = new SqliteOrchestrationEngine(path);
        MainWindowViewModel? vm = null, stale = null;
        var active = new ModelSelection("fixture-claude", ProviderDriverKind.Claude, "claude-test", "");
        var original = new ModelSelection("fixture-original", ProviderDriverKind.Codex, "original-model", "");
        var alternate = new ModelSelection("fixture-alternate", ProviderDriverKind.Codex, "changed-model", "medium", "fast");
        var requests = new List<ProviderTurnRequest>();
        var staleRequests = new List<ProviderTurnRequest>();
        var releaseActive = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseEdited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            const string project = "queue-edit-route-fixture";
            store.WriteSetting($"project.location:{project}", scratch.FullName);
            var thread = store.CreateThread(project, "Fixture", "Queued edit route", active);
            var workspace = vm = new MainWindowViewModel(store);
            Configure(workspace, requests, s => s == active ? releaseActive.Task : s == alternate ? releaseEdited.Task : Task.CompletedTask);
            workspace.ActiveThread = null;
            workspace.ActiveThread = workspace.Threads.Single(t => t.ThreadId == thread.ThreadId);
            workspace.ComposerText = "The current run uses Claude.";
            workspace.SendPromptCommand.Execute(null);
            Await(() => requests.Count == 1 && workspace.IsActiveThreadRunning, "the fake Claude turn is admitted and held");
            Require(requests[0].Selection == active, "the already active endpoint is unchanged");

            var enqueue = typeof(MainWindowViewModel).GetMethod("TryEnqueueComposerPrompt", hidden)!;
            bool Add(Guid id, string text) => (bool)enqueue.Invoke(workspace, [thread.ThreadId,
                new QueuedPrompt(id, original, new ComposerSubmission(text, [], original.InstanceId, [],
                    RuntimeCeiling: RuntimeMode.ApprovalRequired, InteractionCeiling: InteractionMode.Default)), false])!;
            var firstId = Guid.NewGuid();
            var nextId = Guid.NewGuid();
            Require(Add(firstId, "Before editing.") && Add(nextId, "The next message."),
                "two original Codex choices were durably queued in order");
            var before = store.ReadComposerQueue().Where(row => row.ThreadId == thread.ThreadId).ToArray();
            Require(before.Select(row => row.Id).SequenceEqual([firstId, nextId]), "the SQL queue has the exact original FIFO order");

            var oldWindow = stale = new MainWindowViewModel(otherStore);
            Configure(oldWindow, staleRequests, _ => Task.CompletedTask);
            oldWindow.ActiveThread = oldWindow.Threads.Single(t => t.ThreadId == thread.ThreadId);
            Require(oldWindow.QueuedPrompts.FirstOrDefault() is { } oldHead && oldHead.Id == firstId && oldHead.Selection == original,
                "a sibling window captured the original unclaimed selection");

            workspace.ComposerText = "Keep this independent draft.";
            workspace.EditQueuedPromptCommand.Execute(workspace.QueuedPrompts[0]);
            Await(() => workspace.IsEditingQueuedPrompt, "the real row editor opened");
            workspace.QueuedEditText = "Edited.";
            typeof(MainWindowViewModel).GetProperty("QueuedEditSelection")?.SetValue(workspace, alternate);
            workspace.SaveQueuedPromptEditCommand.Execute(null);
            Await(() => !workspace.IsEditingQueuedPrompt, "the explicit row edit settled locally");
            var edited = store.ReadComposerQueue().Where(row => row.ThreadId == thread.ThreadId).ToArray();
            Require(edited.Select(row => row.Id).SequenceEqual([firstId, nextId]) &&
                edited[0].Selection == alternate && edited[0].Text == "Edited." &&
                edited[0].RuntimeCeiling == before[0].RuntimeCeiling && edited[0].InteractionCeiling == before[0].InteractionCeiling &&
                edited[1].Selection == original && edited[1].Text == before[1].Text && edited[1].QueueOrder == before[1].QueueOrder &&
                workspace.ComposerText == "Keep this independent draft." && requests.Count == 1,
                "the same first receipt changes only its explicitly chosen model/options, and successor/draft remain untouched");

            var dispatch = typeof(MainWindowViewModel).GetMethod("TryRunNextQueuedPrompt", hidden)!;
            dispatch.Invoke(oldWindow, [thread.ThreadId, true]);
            Pump(150);
            Require(staleRequests.Count == 0 && store.ReadComposerQueue().Single(row => row.Id == firstId) is { Claimed: false } current &&
                current.Selection == alternate && store.ReadComposerQueue().Single(row => row.Id == nextId) is { Claimed: false },
                "a stale sibling window cannot claim the edited receipt with old text or old endpoint");

            releaseActive.TrySetResult();
            Await(() => requests.Count == 2, "the active completion dispatches the edited head");
            Require(requests[1].Selection == alternate && requests[1].ConversationOwnerId == thread.ThreadId &&
                requests[1].Prompt.EndsWith("Edited.", StringComparison.Ordinal) &&
                store.ReadComposerQueue().Single(row => row.Id == firstId).Claimed &&
                store.ReadComposerQueue().Single(row => row.Id == nextId) is { Claimed: false } queued && queued.Selection == original,
                "the actual edited request carries Medium/Fast on its new instance, without retargeting the next receipt");
            releaseEdited.TrySetResult();
            Await(() => requests.Count == 3 && !workspace.IsActiveThreadRunning && store.GetThread(thread.ThreadId)!.Turns.Count == 3,
                "the next item subsequently settles on its own route");
            var turns = store.GetThread(thread.ThreadId)!.Turns;
            Require(requests[2].Selection == original && requests[2].ConversationOwnerId == thread.ThreadId &&
                turns[1].UserMessage == "Edited." && turns[1].Execution?.Selection == alternate &&
                turns[2].UserMessage == "The next message." && turns[2].Execution?.Selection == original && staleRequests.Count == 0,
                "the provider wire and durable execution retain both distinct FIFO targets without fallback");

            void Configure(MainWindowViewModel model, List<ProviderTurnRequest> log, Func<ModelSelection, Task> gate)
            {
                var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(model)!;
                var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                    .GetField("_drivers", hidden)!.GetValue(router)!;
                foreach (var kind in new[] { ProviderDriverKind.Claude, ProviderDriverKind.Codex })
                    drivers[kind] = new QueuedEditRouteFixture(kind, log, gate);
                ProviderInstanceInfo Provider(ModelSelection s) => new(s.InstanceId, s.Driver, s.InstanceId, "", true, true,
                    [s == alternate ? new ModelDescriptor(s.ModelId, s.ModelId, s.Driver, ["medium"], "medium") with
                        { SupportsFastMode = true, ServiceTiers = [new("standard", "Standard"), new("fast", "Fast")] }
                    : new ModelDescriptor(s.ModelId, s.ModelId, s.Driver, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: scratch.FullName));
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(model,
                    new[] { Provider(active), Provider(original), Provider(alternate) });
            }
        }
        finally
        {
            releaseActive.TrySetResult();
            releaseEdited.TrySetResult();
            foreach (var model in new[] { stale, vm })
                if (model is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(model, null);
            scratch.Delete(recursive: true);
        }

        static void Await(Func<bool> condition, string reason)
        {
            for (var tick = 0; tick < 300 && !condition(); tick++) Pump(20);
            Require(condition(), reason);
        }
    }

    private sealed class QueuedEditRouteFixture(ProviderDriverKind kind, List<ProviderTurnRequest> log,
        Func<ModelSelection, Task> gate) : IStreamingProviderDriver
    {
        public ProviderDriverKind Kind => kind;
        public string DisplayName => "Offline queue edit fixture";
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No real provider may start in this fixture.");
        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            log.Add(request);
            await gate(request.Selection).WaitAsync(cancellationToken);
            yield return new(ProviderStreamEventKind.Completed, "Fixture response");
        }
    }
}
