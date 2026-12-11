using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProjectDisabledProviderQueue()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "disabled-queue-fixture";
        const string witnessId = "independent-queue-fixture";
        const string activeText = "Already admitted peer turn.";
        const string queuedText = "Keep me on the original instance.";
        var scratch = Directory.CreateTempSubdirectory("libercode-disabled-provider-queue-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(scratch.FullName, "fixture.db"));
        var driver = new ProjectDisabledProviderQueueFixture(activeText);
        MainWindowViewModel? vm = null;
        try
        {
            var disabled = new ModelSelection("fixture-disabled", driver.Kind, "fixture-model", "");
            var peer = disabled with { InstanceId = "fixture-peer" };
            store.WriteSetting($"project.location:{projectId}", scratch.CreateSubdirectory("blocked").FullName);
            store.WriteSetting($"project.location:{witnessId}", scratch.CreateSubdirectory("witness").FullName);
            var thread = store.CreateThread(projectId, "Fixture", "Blocked queue", peer);
            var witness = store.CreateThread(witnessId, "Fixture", "Unaffected project", disabled);
            var workspace = vm = new MainWindowViewModel(store);
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(workspace)!;
            ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!)[driver.Kind] = driver;
            ProviderInstanceInfo Provider(ModelSelection s) => new(s.InstanceId, driver.Kind, s.InstanceId, "", true, true,
                [new(s.ModelId, "Fixture model", driver.Kind, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: scratch.FullName));
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace,
                new[] { Provider(peer), Provider(disabled) });
            workspace.ActiveThread = null;
            workspace.ActiveThread = workspace.Threads.Single(row => row.ThreadId == thread.ThreadId);
            workspace.ComposerText = activeText;
            workspace.SendPromptCommand.Execute(null);
            Await(() => driver.Requests.Count == 1 && workspace.IsActiveThreadRunning,
                "the original peer run was dispatched before changing local fixture policy");
            Require(driver.Requests[0].Selection == peer && driver.Requests[0].ConversationOwnerId == thread.ThreadId,
                "the first dispatch is only the already admitted original peer run");

            var id = Guid.NewGuid();
            var enqueue = typeof(MainWindowViewModel).GetMethod("TryEnqueueComposerPrompt", hidden)!;
            Require((bool)enqueue.Invoke(workspace, [thread.ThreadId,
                new QueuedPrompt(id, disabled, new ComposerSubmission(queuedText, [], disabled.InstanceId, [])), false])!,
                "the original selection is durably queued before it becomes disabled");
            var key = ProjectConfiguration.SettingKey(projectId);
            const string policy = """{"disabledProviderInstances":["fixture-disabled"]}""";
            store.WriteSetting(key, policy);
            workspace.Projects.Single(project => project.Id == projectId).Configuration = ProjectConfiguration.Read(policy);
            driver.Release.TrySetResult();
            Await(() => !workspace.IsActiveThreadRunning && store.GetThread(thread.ThreadId)!.Turns.Count > 0,
                "the already admitted run completes under original ownership");
            Pump(120);
            var receipt = store.ReadComposerQueue().SingleOrDefault(r => r.Id == id);
            Require(receipt is { Claimed: false } && receipt.Text == queuedText && receipt.Selection == disabled &&
                workspace.QueuedPrompts.SingleOrDefault() is { RequiresManualStart: true } item && item.Id == id &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 1 && driver.Requests.Count == 1,
                "completion holds the same durable receipt and never sends that queued text on its disabled endpoint or a peer");

            workspace.AttachmentFeedback = "";
            workspace.RunQueuedPromptCommand.Execute(null);
            Await(() => workspace.AttachmentFeedback.Contains(disabled.InstanceId, StringComparison.Ordinal),
                "Send now explicitly names the project-disabled provider rather than silently switching");
            Require(store.ReadComposerQueue().SingleOrDefault(r => r.Id == id) is { Claimed: false } same &&
                same.Text == queuedText && same.Selection == disabled && workspace.QueuedPrompts.SingleOrDefault()?.Id == id &&
                driver.Requests.Count == 1,
                "explicit refusal keeps the same queue item without starting any provider");

            workspace.ActiveThread = workspace.Threads.Single(row => row.ThreadId == witness.ThreadId);
            workspace.ComposerText = "Same provider in an unrelated project.";
            workspace.SendPromptCommand.Execute(null);
            Await(() => driver.Requests.Count == 2 && store.GetThread(witness.ThreadId)!.Turns.LastOrDefault()?.Execution?.Status == ThreadStatus.Completed,
                "the disabled provider is still admitted in a different project");
            Require(driver.Requests[1].Selection == disabled && driver.Requests[1].ConversationOwnerId == witness.ThreadId &&
                driver.Requests.All(r => r.Prompt != queuedText) && store.ReadComposerQueue().Any(r => r.Id == id && !r.Claimed),
                "the unrelated witness receives its own request only; no fallback or queue migration occurs");
        }
        finally
        {
            driver.Release.TrySetResult();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            scratch.Delete(recursive: true);
        }

        static void Await(Func<bool> condition, string message)
        {
            for (var tick = 0; tick < 300 && !condition(); tick++) Pump(20);
            Require(condition(), message);
        }
    }

    private sealed class ProjectDisabledProviderQueueFixture(string activeText) : IStreamingProviderDriver
    {
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Offline disabled provider queue fixture";
        public List<ProviderTurnRequest> Requests { get; } = [];
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The fixture must not run any external provider.");
        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (request.Prompt == activeText) await Release.Task.WaitAsync(cancellationToken);
            yield return new(ProviderStreamEventKind.Completed, "Fixture response");
        }
    }
}
