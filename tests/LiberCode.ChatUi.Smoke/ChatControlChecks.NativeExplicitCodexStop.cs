using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeExplicitCodexStop()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string first = "Prime the native queue";
        const string interrupted = "Stop this claimed prompt";
        const string following = "Leave this next prompt alone";
        var folder = Directory.CreateTempSubdirectory("libercode-native-codex-stop-");
        var driver = new ExplicitCodexStopFixture();
        try
        {
            var database = Path.Combine(folder.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            var selection = new ModelSelection("actual-codex-stop-fixture", driver.Kind, "fixture-model", "");
            store.WriteSetting("project.location:actual-codex-stop-fixture", folder.FullName);
            var thread = store.CreateThread("actual-codex-stop-fixture", "Fixture", "Native Codex Stop", selection);
            var workspace = new MainWindowViewModel(store);
            var type = typeof(MainWindowViewModel);
            var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(workspace)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            drivers[driver.Kind] = driver;
            type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, new ProviderInstanceInfo[]
            {
                new(selection.InstanceId, driver.Kind, "In-process Codex fixture", "", true, true,
                    [new(selection.ModelId, "Fixture model", driver.Kind, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: folder.FullName))
            });
            workspace.ActiveThread = null;
            workspace.ActiveThread = thread;
            var composer = new Composer { DataContext = workspace };
            var window = new Window { Width = 930, Height = 720, Content = composer };
            try
            {
                window.Show();
                Pump(130);
                workspace.ComposerText = first;
                Pump(80);
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                Require(send.IsEffectivelyVisible && send.IsEffectivelyEnabled, "the real composer has an available send button");
                Click(window, send);
                Await(() => driver.PrimeStarted.Task.IsCompletedSuccessfully && workspace.IsActiveThreadRunning,
                    "the fake prime turn owns the real composer run");
                Queue(interrupted, 1);
                Queue(following, 2);
                var offered = store.ReadComposerQueue();
                Require(offered.Select(item => item.Text).SequenceEqual([interrupted, following]),
                    "two real SQLite queue rows exist before the first claim");
                var stoppedId = offered[0].Id;
                var followingId = offered[1].Id;

                driver.ReleasePrime.TrySetResult();
                Await(() => driver.ExplicitReady.Task.IsCompletedSuccessfully || driver.Calls > 2,
                    "the first queued Codex run installs its exact soft-stop capability");
                Require(driver.ExplicitReady.Task.IsCompletedSuccessfully && driver.Calls == 2,
                    "only the claimed first queued prompt runs before Stop");
                var stop = composer.GetVisualDescendants().OfType<Button>()
                    .Single(button => ReferenceEquals(button.Command, workspace.StopPreviewTurnCommand));
                Await(() => stop.IsEffectivelyVisible && stop.IsEffectivelyEnabled && stop.CommandParameter is ComposerStopTarget,
                    "the real Stop button is visible and bound to the active queued run");
                Click(window, stop); // Pointer input through the actual button, not Command.Execute.
                Await(() => driver.StopObserved.Task.IsCompletedSuccessfully && workspace.IsActiveThreadStopping,
                    "the button delivers Stop while the fake acknowledgement is held");
                Require(driver.StopObserved.Task.Result && !driver.HardToken.IsCancellationRequested,
                    "only the ExplicitCodexStop token is canceled before exact provider acknowledgement");
                Require(!driver.ReleaseAcknowledgement.Task.IsCompleted && driver.Calls == 2 &&
                    store.GetThread(thread.ThreadId)!.Turns.Select(turn => turn.UserMessage).SequenceEqual([first]),
                    "before acknowledgement the queued prompt is not durably settled and the next stays unstarted");

                driver.ReleaseAcknowledgement.TrySetResult();
                Await(() => !workspace.IsActiveThreadRunning && store.GetThread(thread.ThreadId)!.Turns.Count == 2,
                    "the confirmed soft Stop completes its real SQLite settlement");
                using (var fresh = SqliteOrchestrationEngine.OpenCurrentSchema(database))
                {
                    var actual = fresh.GetThread(thread.ThreadId)!.Turns;
                    Require(actual.Select(turn => turn.UserMessage).SequenceEqual([first, interrupted]) &&
                        actual[1].Execution is { Status: ThreadStatus.Interrupted } stopped &&
                        stopped.ComposerQueueId == stoppedId && driver.AcknowledgedWithoutHardCancellation,
                        "another SQLite connection sees the exact claimed run interrupted, not failed or replayable");
                    var pending = fresh.ReadComposerQueue();
                    Require(pending.Count == 1 && pending[0].Id == followingId && pending[0].Text == following &&
                        !pending[0].Claimed && driver.Calls == 2,
                        "Stop consumes the interrupted claim but never starts or duplicates the following queue row");
                }

                workspace.IsQueueExpanded = true;
                Pump(170);
                var next = composer.GetVisualDescendants().OfType<Button>()
                    .Single(button => ReferenceEquals(button.Command, workspace.RunQueuedPromptCommand));
                Await(() => next.IsEffectivelyVisible && next.IsEffectivelyEnabled, "the user can explicitly release the held next prompt");
                Click(window, next);
                Await(() => driver.Calls == 3 && !workspace.IsActiveThreadRunning &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 3,
                    "an explicit next action sends the previously held prompt once");
                var settled = store.GetThread(thread.ThreadId)!.Turns;
                Require(settled.Select(turn => turn.UserMessage).SequenceEqual([first, interrupted, following]) &&
                    settled[2].Execution is { Status: ThreadStatus.Completed } sent && sent.ComposerQueueId == followingId &&
                    store.ReadComposerQueue().Count == 0,
                    "the next prompt's real receipt does not replay the original interrupted queue row");
            }
            finally
            {
                driver.ReleasePrime.TrySetResult();
                driver.StopObserved.TrySetResult(false);
                driver.ReleaseAcknowledgement.TrySetResult();
                window.Close();
                type.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }

            void Queue(string text, int count)
            {
                workspace.ComposerText = text;
                var submitted = workspace.SendPromptCommand.ExecuteAsync("queue");
                Await(() => submitted.IsCompletedSuccessfully && store.ReadComposerQueue().Count == count,
                    "the ordinary Composer queue action saves the next fixture row");
            }
        }
        finally { folder.Delete(recursive: true); }

        static void Await(Func<bool> condition, string message)
        {
            for (var elapsed = 0; elapsed < 8000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), message);
        }
    }

    private sealed class ExplicitCodexStopFixture : IStreamingProviderDriver
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Offline explicit Codex Stop";
        public TaskCompletionSource PrimeStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleasePrime { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ExplicitReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> StopObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseAcknowledgement { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken HardToken { get; private set; }
        public bool AcknowledgedWithoutHardCancellation { get; private set; }

        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This fixture must never probe or start a provider process.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var number = Interlocked.Increment(ref _calls);
            if (number == 1)
            {
                PrimeStarted.TrySetResult();
                await ReleasePrime.Task.WaitAsync(cancellationToken);
            }
            else if (number == 2)
            {
                HardToken = cancellationToken;
                yield return new(ProviderStreamEventKind.SessionIdentity, "fixture-codex-session", NativeTurnId: "fixture-queued-turn");
                using var hard = cancellationToken.Register(() => StopObserved.TrySetResult(false));
                using var soft = request.ExplicitCodexStop.Register(() => StopObserved.TrySetResult(true));
                Require(request.ExplicitCodexStop.CanBeCanceled && request.SetCodexQueuedStopAvailable is not null,
                    "the real local queued Codex request offers a separate explicit Stop token");
                request.SetCodexQueuedStopAvailable!(true);
                ExplicitReady.TrySetResult();
                var explicitStop = await StopObserved.Task;
                await ReleaseAcknowledgement.Task;
                cancellationToken.ThrowIfCancellationRequested();
                Require(explicitStop && request.ExplicitCodexStop.IsCancellationRequested, "the fake acknowledges only the targeted explicit Stop");
                AcknowledgedWithoutHardCancellation = true;
                yield return new(ProviderStreamEventKind.Error, "Fixture confirmed interruption", NativeTurnId: "fixture-queued-turn")
                { ExplicitCodexStopConfirmed = true };
                yield break;
            }

            yield return new(ProviderStreamEventKind.Completed, "Offline fixture result");
        }
    }
}
