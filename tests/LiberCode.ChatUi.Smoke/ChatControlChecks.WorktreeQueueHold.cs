using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorktreeQueueHold()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var scratch = Directory.CreateTempSubdirectory("libercode-worktree-queue-hold-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(scratch.FullName, "fixture.db"));
        MainWindowViewModel? vm = null;
        try
        {
            var missingRoot = scratch.CreateSubdirectory("original");
            var witnessRoot = scratch.CreateSubdirectory("witness");
            var owned = missingRoot.CreateSubdirectory("owned");
            var driver = new WorktreeQueueFixture();
            var selection = new ModelSelection("worktree-fixture-instance", driver.Kind, "fixture-model", "");
            store.WriteSetting("project.location:missing-fixture", missingRoot.FullName);
            store.WriteSetting("project.location:witness-fixture", witnessRoot.FullName);
            var a = store.CreateThread("missing-fixture", "Fixture", "Missing owned worktree", selection);
            var witness = store.CreateThread("witness-fixture", "Fixture", "Independent runnable witness", selection);
            store.WriteThreadUiStates([KeyValuePair.Create(a.ThreadId,
                new ThreadUiState(false, false, false, null, true, null, "fixture", owned.FullName))]);

            var workspace = vm = new MainWindowViewModel(store);
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(workspace)!;
            ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!)[driver.Kind] = driver;
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace,
                new[] { new ProviderInstanceInfo(selection.InstanceId, driver.Kind, "Offline Codex", "", true, true,
                    [new(selection.ModelId, "Fixture model", driver.Kind, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: scratch.FullName)) });

            var enqueue = typeof(MainWindowViewModel).GetMethod("TryEnqueueComposerPrompt", hidden)!;
            var dispatch = typeof(MainWindowViewModel).GetMethod("TryRunNextQueuedPrompt", hidden)!;
            bool Add(ThreadRecord t, Guid id, string text) => (bool)enqueue.Invoke(workspace,
                [t.ThreadId, new QueuedPrompt(id, selection, new ComposerSubmission(text, [], selection.InstanceId, [])), false])!;
            var aId = Guid.NewGuid();
            var witnessId = Guid.NewGuid();
            const string held = "Keep this queued on the owned worktree.";
            workspace.ActiveThread = workspace.Threads.Single(t => t.ThreadId == a.ThreadId);
            Require(Add(a, aId, held), "the unfinished worktree has a real durable queue receipt");
            owned.Delete();
            dispatch.Invoke(workspace, [a.ThreadId, false]);
            Pump(150);
            Require(store.ReadComposerQueue().SingleOrDefault(row => row.Id == aId) is { Claimed: false } &&
                workspace.QueuedPrompts.SingleOrDefault()?.Id == aId && store.GetThread(a.ThreadId)!.Turns.Count == 0 &&
                driver.Requests.Count == 0,
                "automatic dispatch preserves the same unclaimed receipt when its owned worktree is missing");

            workspace.ActiveThread = workspace.Threads.Single(t => t.ThreadId == witness.ThreadId);
            Require(Add(witness, witnessId, "Dispatch the independent witness."), "the unrelated witness is queued");
            dispatch.Invoke(workspace, [witness.ThreadId, false]);
            Await(() => driver.Requests.Count == 1 && store.GetThread(witness.ThreadId)!.Turns.LastOrDefault()?.Execution?.Status == ThreadStatus.Completed,
                "a separate thread runs and settles its queue normally");
            Require(driver.Requests[0].ConversationOwnerId == witness.ThreadId && !store.ReadComposerQueue().Any(row => row.Id == witnessId),
                "the independent witness receives exactly its own prompt and clears its own receipt");

            workspace.ActiveThread = workspace.Threads.Single(t => t.ThreadId == a.ThreadId);
            workspace.AttachmentFeedback = "";
            workspace.RunQueuedPromptCommand.Execute(null);
            Await(() => workspace.AttachmentFeedback is "请先重试工作树设置。排队消息已保留，未发送。" or
                "Retry worktree setup first. The queued message was kept and was not sent.",
                "explicit queue dispatch explains that worktree setup must be retried");
            Require(store.ReadComposerQueue().SingleOrDefault(row => row.Id == aId) is { Claimed: false } receipt &&
                receipt.Text == held && receipt.Selection == selection && workspace.QueuedPrompts.SingleOrDefault()?.Id == aId &&
                store.GetThread(a.ThreadId)!.Turns.Count == 0 && driver.Requests.Count == 1,
                "explicit dispatch also preserves the original queue receipt and never sends elsewhere");
        }
        finally
        {
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            scratch.Delete(recursive: true);
        }

        static void Await(Func<bool> condition, string message)
        {
            for (var tick = 0; tick < 300 && !condition(); tick++) Pump(20);
            Require(condition(), message);
        }
    }

    private sealed class WorktreeQueueFixture : IStreamingProviderDriver
    {
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Offline queue scope fixture";
        public List<ProviderTurnRequest> Requests { get; } = [];
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The fixture must not start an external provider.");
        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            await Task.Yield();
            yield return new(ProviderStreamEventKind.Completed, "Fixture response.");
        }
    }
}
