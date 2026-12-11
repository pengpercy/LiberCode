using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCodexFastSteer()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        var root = Directory.CreateTempSubdirectory("libercode-fast-steer-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "composer.db"));
        var driver = new FastSteerPickerFixture();
        MainWindowViewModel? vm = null;
        try
        {
            const string draft = "Hurry up.";
            var selection = new ModelSelection("codex-typestate-fixture", ProviderDriverKind.Codex, "fixture-model", "");
            store.WriteSetting("project.location:fast-steer", root.FullName);
            var thread = store.CreateThread("fast-steer", "Fixture", "Fast steer during an active run", selection);
            vm = new MainWindowViewModel(store);
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            drivers[driver.Kind] = driver;
            var model = new ModelDescriptor(selection.ModelId, "Fixture model", driver.Kind, [], "",
                ServiceTiers: [new("fast", "Fast")]);
            var provider = new ProviderInstanceInfo(selection.InstanceId, driver.Kind, "Fixture Codex", "", true, true,
                [model], new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName));
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            vm.ActiveThread = null;
            vm.ActiveThread = thread;
            vm.ComposerText = "Work.";
            var start = vm.SendPromptCommand.ExecuteAsync(null);
            Await(() => start.IsCompletedSuccessfully && vm.CanSteer && driver.Starts == 1, "the original scoped native run is active");

            var fast = vm.PickerSpeeds.Single(item => item.Tier.Id == "fast");
            vm.SelectSpeedCommand.Execute(fast);
            Require(vm.PickerSpeeds.Single(item => item.IsSelected).Tier.Id == "fast", "the real composer picker accepted Fast");
            vm.ComposerText = draft;
            var steer = vm.SendPromptCommand.ExecuteAsync("steer");
            Await(() => steer.IsCompletedSuccessfully, "the explicit composer steer settled");
            Require(driver.Writes.Count == 1 && driver.Starts == 1 &&
                driver.Writes[0] is { ThreadId: "fast-native-session", ExpectedTurnId: "fast-native-turn" } actual &&
                actual.Text == draft && typeof(NativeSteerRequest).GetProperty("ServiceTier")?.GetValue(actual) is "fast" &&
                typeof(NativeSteerRequest).GetProperty("ClientUserMessageId")?.GetValue(actual) is string messageId &&
                messageId.StartsWith("message-", StringComparison.Ordinal) &&
                Guid.TryParseExact(messageId[8..], "N", out _),
                "the selected tier reaches one ordinary text steer to the exact still-active original turn");
            Require(vm.ComposerText.Length == 0 && vm.QueuedPrompts.Count == 0,
                "the matching receipt consumes the draft without queuing or starting a new turn");
            driver.Release.TrySetResult();
            Await(() => !vm.IsActiveThreadRunning && store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                "the original provider turn is the only settled turn");
            var turn = store.GetThread(thread.ThreadId)!.Turns.Single();
            Require(turn.Execution?.Status == ThreadStatus.Completed &&
                turn.Execution.SteerTexts().SequenceEqual([draft]), "the ordinary guidance is saved with the original successful turn");
        }
        finally
        {
            driver.Release.TrySetResult();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            root.Delete(true);
        }

        static void Await(Func<bool> condition, string explanation)
        {
            for (var elapsed = 0; elapsed < 8000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), explanation);
        }
    }

    private sealed class FastSteerPickerFixture : IStreamingProviderDriver
    {
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Offline Fast picker fixture";
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<NativeSteerRequest> Writes { get; } = [];
        public int Starts { get; private set; }

        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The test never probes or starts a vendor process.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Starts++;
            var identity = new NativeSteerTurnIdentity(request.NativeSteerRunId!.Value, "fast-native-session", "fast-native-turn");
            var expected = new ComposerRunningTurn(request.Selection, request.RuntimeMode, request.InteractionMode);
            Func<NativeSteerRequest, CancellationToken, ValueTask<NativeSteerReceipt>> send = (input, _) =>
            {
                Writes.Add(input);
                return ValueTask.FromResult(new NativeSteerReceipt(identity.NativeTurnId));
            };
            // The test-only candidate must also build with the legacy, exact-selection lease.
            var constructor = typeof(NativeSteerLease).GetConstructors().Single();
            var lease = (NativeSteerLease)constructor.Invoke(constructor.GetParameters().Length == 6
                ? [identity, expected, true, send, true, true] : [identity, expected, true, send, true]);
            request.RegisterNativeSteer!(new(identity, lease));
            yield return new(ProviderStreamEventKind.SessionIdentity, identity.ThreadId, NativeTurnId: identity.NativeTurnId);
            await Release.Task.WaitAsync(cancellationToken);
            yield return new(ProviderStreamEventKind.Completed, "Synthetic finished turn.");
        }
    }
}
