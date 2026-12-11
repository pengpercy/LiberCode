using System.Reflection;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProviderInstanceRetirement()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_RETIREMENT_FIXTURE_HOME") == home &&
            Path.GetFileName(home).StartsWith("libercode-retirement-home-", StringComparison.Ordinal),
            "the retirement fixture never opens a real user home");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "fixture-native-retirement";
        const string draft = "This unsent draft must survive retirement.";
        var scratch = Directory.CreateTempSubdirectory("libercode-provider-retirement-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(scratch.FullName, "fixture.db"));
        var first = new ModelSelection("fixture-retire-" + Guid.NewGuid().ToString("N"), ProviderDriverKind.Codex, "fixture-model", "");
        var peer = first with { InstanceId = "fixture-peer-" + Guid.NewGuid().ToString("N") };
        var driver = new InstanceRetirementFixture();
        MainWindowViewModel? vm = null;
        try
        {
            ProviderInstanceInfo Instance(ModelSelection s) => new(s.InstanceId, s.Driver, "Same fixture name", "", true, true,
                [new(s.ModelId, "Fixture model", s.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: scratch.FullName));
            var one = Instance(first);
            var two = Instance(peer);
            store.WriteSetting("providers.configured",
                JsonSerializer.Serialize(new List<ProviderInstanceInfo> { one, two }, LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting($"project.location:{project}", scratch.FullName);
            var a = store.CreateThread(project, "Fixture", "A exact retired session", first);
            var b = store.CreateThread(project, "Fixture", "B same-driver sibling", peer);
            var workspace = vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var fakeSecrets = new ProviderSecrets(Path.Combine(scratch.FullName, "fixture-credentials"));
            typeof(MainWindowViewModel).GetField("_providerSecrets", hidden)!.SetValue(workspace, fakeSecrets);
            typeof(SettingsViewModel).GetField("_providerSecrets", hidden)!.SetValue(workspace.Settings, fakeSecrets);
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(workspace)!;
            ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!)[driver.Kind] = driver;
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(workspace.Settings,
                [new SettingsProvider[] { new(one), new(two) }]);

            void Start(ThreadRecord thread, string text)
            {
                workspace.ActiveThread = workspace.Threads.Single(t => t.ThreadId == thread.ThreadId);
                workspace.ComposerText = text;
                workspace.SendPromptCommand.Execute(null);
                Await(() => driver.Sessions.ContainsKey(thread.ThreadId) && workspace.IsActiveThreadRunning,
                    "the exact fake native event stream was admitted");
            }

            Start(a, "Request only A.");
            Start(b, "Request only B.");
            Require(driver.Sessions[a.ThreadId].Selection == first && driver.Sessions[b.ThreadId].Selection == peer,
                "both admitted streams belong to distinct exact instances with the same driver and label");
            workspace.ActiveThread = workspace.Threads.Single(t => t.ThreadId == a.ThreadId);
            workspace.ComposerText = draft;

            var settings = workspace.Settings;
            settings.IsProviderInstanceOpen = true;
            settings.SelectedProvider = new SettingsProvider(one);
            var reviewMethod = typeof(SettingsViewModel).GetMethod("ReviewProviderRemovalAsync", hidden)!;
            object? Review(bool approved)
            {
                var task = (Task)reviewMethod.Invoke(settings, [(Func<ProviderInstanceInfo, Task<bool>>)(item =>
                {
                    Require(item.InstanceId == first.InstanceId, "confirmation addresses only the exact configured instance");
                    return Task.FromResult(approved);
                })])!;
                Await(() => task.IsCompleted, "synthetic confirmation returns");
                task.GetAwaiter().GetResult();
                return reviewMethod.ReturnType.GetProperty("Result")!.GetValue(task);
            }
            Require(Review(false) is null && driver.Sessions.Values.All(s => s.Ended == 0),
                "a rejected review retires neither stream");
            var approved = Review(true);
            Require(approved is not null, "accepted confirmation grants a scoped removal review");
            typeof(SettingsViewModel).GetMethod("RemoveReviewedProvider", hidden)!.Invoke(settings, [approved]);
            var durable = JsonSerializer.Deserialize(store.ReadSetting("providers.configured")!,
                LiberCodeJsonContext.Default.ListProviderInstanceInfo)!;
            Require(durable.Select(p => p.InstanceId).SequenceEqual([peer.InstanceId]),
                "only A was actually removed from the temporary persisted settings");
            Await(() => driver.Sessions[a.ThreadId] is { Ended: 1, CancellationObserved: true } &&
                !workspace.IsActiveThreadRunning &&
                store.GetThread(a.ThreadId)!.Turns.LastOrDefault()?.Execution?.Status == ThreadStatus.Interrupted,
                "retiring A cancels exactly its native event stream and settles the owned run");
            Require(driver.RequestCount == 2 && driver.Sessions.Count == 2 && driver.Sessions[b.ThreadId].Ended == 0 && workspace.ComposerText == draft &&
                workspace.ActiveThread?.ThreadId == a.ThreadId &&
                store.GetThread(a.ThreadId)!.Turns.Count(t => t.UserMessage == "Request only A.") == 1,
                "the still-owned sibling, unsent draft and original sent record are not replaced or replayed");
            driver.Sessions[b.ThreadId].Complete.TrySetResult();
            Await(() => store.GetThread(b.ThreadId)!.Turns.LastOrDefault()?.Execution?.Status == ThreadStatus.Completed,
                "the sibling may finish normally after the exact removal");
            Require(driver.RequestCount == 2 && driver.Sessions[a.ThreadId] is { Ended: 1, CancellationObserved: true } &&
                driver.Sessions[b.ThreadId] is { Ended: 1, CancellationObserved: false } && workspace.ComposerText == draft,
                "both event streams close exactly once for distinct reasons, without changing the draft");
        }
        finally
        {
            foreach (var state in driver.Sessions.Values) state.Complete.TrySetResult();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            scratch.Delete(recursive: true);
        }
        static void Await(Func<bool> predicate, string detail)
        {
            for (var i = 0; i < 300 && !predicate(); i++) Pump(20);
            Require(predicate(), detail);
        }
    }

    private sealed class InstanceRetirementFixture : IStreamingProviderDriver
    {
        public sealed class State(ModelSelection selection)
        {
            public ModelSelection Selection { get; } = selection;
            public TaskCompletionSource Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public int Ended;
            public bool CancellationObserved;
        }
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Offline provider retirement fixture";
        public Dictionary<string, State> Sessions { get; } = [];
        public int RequestCount { get; private set; }
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No real provider may be probed in this fixture.");
        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            RequestCount++;
            var state = new State(request.Selection);
            Sessions.Add(request.ConversationOwnerId!, state);
            try
            {
                yield return new(ProviderStreamEventKind.SessionIdentity, "fixture-session-" + Guid.NewGuid().ToString("N"));
                await state.Complete.Task.WaitAsync(cancellationToken);
                yield return new(ProviderStreamEventKind.Completed, "Synthetic sibling response");
            }
            finally
            {
                state.CancellationObserved = cancellationToken.IsCancellationRequested;
                Interlocked.Increment(ref state.Ended);
            }
        }
    }
}
