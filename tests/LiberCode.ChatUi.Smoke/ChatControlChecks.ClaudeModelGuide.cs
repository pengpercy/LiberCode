using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeClaudeChangedModelGuide(bool classify = false)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        Verify(unknown: false, classify);
        if (!classify) Verify(unknown: true, classify: false);

        static void Verify(bool unknown, bool classify)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var draft = classify ? "also check $HOME/cache and $unknown-skill" : "Which model are you?";
            const string opus = "claude-opus-5-5";
            const string sonnet = "claude-sonnet-4-6";
            var root = Directory.CreateTempSubdirectory("libercode-model-guide-");
            try
            {
                using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.sqlite"));
                var selection = new ModelSelection("claude-live-guide-fixture", ProviderDriverKind.Claude, opus, "high");
                store.WriteSetting("project.location:claude-model-guide", root.FullName);
                var thread = store.CreateThread("claude-model-guide", "Fixture", "An active Claude model guide", selection);
                var driver = new ClaudeGuidePickerFixture(unknown, classify);
                var vm = new MainWindowViewModel(store);
                var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
                var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                    .GetField("_drivers", hidden)!.GetValue(router)!;
                drivers[driver.Kind] = driver;
                var provider = new ProviderInstanceInfo(selection.InstanceId, driver.Kind, "Inert Claude", "", true, true,
                    [new(opus, "Opus", driver.Kind, ["high"], "high"), new(sonnet, "Sonnet", driver.Kind, ["high"], "high")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName));
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
                typeof(SettingsViewModel).GetMethod("BindComposerPreferences", hidden)!.Invoke(vm.Settings,
                    [new ComposerPreferences(FollowUp: ComposerFollowUp.Steer), (Action<ComposerPreferences>)(_ => { })]);
                vm.ActiveThread = null;
                vm.ActiveThread = thread;
                var composer = new Composer { DataContext = vm };
                var window = new Window { Width = 910, Height = 480, Content = composer };
                try
                {
                    window.Show();
                    Pump(140);
                    vm.ComposerText = "Start an inert Opus task.";
                    var start = vm.SendPromptCommand.ExecuteAsync(null);
                    Await(() => start.IsCompletedSuccessfully && vm.IsActiveThreadRunning && vm.CanSteer && driver.Starts == 1,
                        "the original Opus guide owner is live");
                    if (!classify)
                    {
                        vm.SelectModelCommand.Execute(vm.PickerModels.Single(item => item.IsSelectable && item.Model.Id == sonnet));
                        Require(vm.SelectedModel?.Id == sonnet && vm.CanSteer,
                            "the actual model picker selects Sonnet while the original turn is still running");
                    }
                    vm.ComposerText = draft;
                    var send = composer.FindControl<Button>("FollowUpSendButton")!;
                    Await(() => send.IsEffectivelyVisible && send.IsEffectivelyEnabled && send.Bounds.Width > 0,
                        "the native Guide button can be clicked");
                    Pump(140);
                    if (classify)
                    {
                        foreach (var command in new[] { "then fix it with $full-send . Ask it", "/unrelated-literal" })
                        {
                            vm.ComposerText = command;
                            Pump(75);
                            Click(window, send);
                            Require(vm.ComposerText == command && vm.IsActiveThreadRunning && driver.Writes.IsEmpty && driver.Starts == 1 &&
                                vm.QueuedPrompts.Count == 0 && store.ReadComposerQueue().Count == 0,
                                "known Claude skills and unrelated slash input preserve the draft without a live write or implicit queue");
                        }
                        vm.ComposerText = draft;
                        Pump(75);
                    }
                    Click(window, send);
                    Await(() => driver.Writes.Count == 1 && !vm.SendPromptCommand.IsRunning,
                        classify ? "actual Guide sends literal dollar text to the original Claude lease once" :
                            "actual Guide applies the requested model to the original exact native lease once");
                    var guide = driver.Writes.Single();
                    var requested = typeof(NativeSteerRequest).GetProperty("RequestedClaudeSelection")?.GetValue(guide);
                    Require((classify ? requested is null : requested is ModelSelection { ModelId: sonnet, Effort: "high" }) &&
                        guide.ThreadId == ClaudeGuidePickerFixture.Session && guide.Text == draft &&
                        guide.ServiceTier is null && guide.ClientUserMessageId is null && driver.Starts == 1,
                        "one changed Claude guide belongs to the exact old turn, isolated from Codex Fast");
                    Require(vm.ComposerText == (unknown ? draft : "") && vm.QueuedPrompts.Count == 0 &&
                        store.ReadComposerQueue().Count == 0,
                        "an unconfirmed model configuration preserves the draft without queuing or resending");
                    if (unknown) Require(!vm.CanSteer && vm.IsActiveThreadRunning,
                        "only the unconfirmed guide lease retires while the original Claude work remains live");
                    driver.Release.TrySetResult();
                    Await(() => !vm.IsActiveThreadRunning && store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                        "only the original Claude turn settles");
                    var execution = store.GetThread(thread.ThreadId)!.Turns.Single().Execution!;
                    Require(execution.Status == ThreadStatus.Completed &&
                        execution.SteerTexts().SequenceEqual(unknown ? [] : new[] { draft }),
                        "the original run succeeds and only an acknowledged guide is recorded");
                }
                finally
                {
                    driver.Release.TrySetResult();
                    window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }
            }
            finally { root.Delete(recursive: true); }
        }

        static void Await(Func<bool> condition, string message)
        {
            for (var elapsed = 0; elapsed < 8000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), message);
        }
    }

    private sealed class ClaudeGuidePickerFixture(bool unknown, bool classify) : IStreamingProviderDriver
    {
        internal const string Session = "4d7f778e-41fe-47c8-917c-e319eec0ab01";
        public ProviderDriverKind Kind => ProviderDriverKind.Claude;
        public string DisplayName => "Inert model guide";
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<NativeSteerRequest> Writes { get; } = new();
        private int _starts;
        public int Starts => Volatile.Read(ref _starts);
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No vendor may be probed in the fixture.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _starts);
            var identity = new NativeSteerTurnIdentity(request.NativeSteerRunId!.Value, Session, "claude-live-guide-start");
            var expected = new ComposerRunningTurn(request.Selection, request.RuntimeMode, request.InteractionMode);
            Func<NativeSteerRequest, CancellationToken, ValueTask<NativeSteerReceipt>> offer = (input, _) =>
            {
                Writes.Enqueue(input);
                return ValueTask.FromResult(unknown ? new NativeSteerReceipt(null) :
                    new NativeSteerReceipt(null, AcceptedSessionId: identity.ThreadId));
            };
            // Test-only old builds still use the pre-change lease constructor.
            var ctor = typeof(NativeSteerLease).GetConstructors().Single();
            var lease = (NativeSteerLease)ctor.Invoke(ctor.GetParameters().Length == 7
                ? [identity, expected, true, offer, true, false, true]
                : [identity, expected, true, offer, true, false]);
            var registration = new ProviderNativeSteerRegistration(identity, lease);
            if (classify)
                typeof(ProviderNativeSteerRegistration).GetProperty("ClaudeNeedsOwnTurn")?.SetValue(registration,
                    (Func<string, bool>)(text => text == "then fix it with $full-send . Ask it"));
            request.RegisterNativeSteer!(registration);
            yield return new(ProviderStreamEventKind.SessionIdentity, Session, NativeTurnId: identity.NativeTurnId);
            await Release.Task.WaitAsync(cancellationToken);
            yield return new(ProviderStreamEventKind.Completed, "Original Claude turn done.");
        }
    }
}
