using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen T3 SteeringCompletion.integration.test.ts:3076.
    private static void NativePlainSendWhileStopping()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        RunStopResendFixture(suppressAutomaticContinuation: false, sendAgain: true);
        RunStopResendFixture(suppressAutomaticContinuation: true, sendAgain: true);
        RunStopResendFixture(suppressAutomaticContinuation: true, sendAgain: false);
    }

    private static void RunStopResendFixture(bool suppressAutomaticContinuation, bool sendAgain)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-stop-resend-");
        var driver = new HeldStopFixtureDriver();
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            store.WriteSetting("project.location:stop-fixture", root.FullName);
            var selection = new ModelSelection("stop-fixture", driver.Kind, "model", "");
            var thread = store.CreateThread("stop-fixture", "Fixture", "Stop and resend", selection);
            var vm = new MainWindowViewModel(store);
            var type = typeof(MainWindowViewModel);
            var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(vm)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            drivers[driver.Kind] = driver;
            ProviderInstanceInfo[] providers =
            [
                new(selection.InstanceId, selection.Driver, "Offline fixture", "", true, true,
                    [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false"))
            ];
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, providers);
            vm.ActiveThread = null;
            vm.ActiveThread = thread;
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 930, Height = 620, Content = composer };
            window.Show();
            try
            {
                var chat = vm.Settings.VisibleGroups.SelectMany(group => group.Pages).Single(page => page.Name == "Chat");
                chat.Cards.SelectMany(card => card.Rows).First(row => row.Name == "发送消息").Value = "Enter";
                if (suppressAutomaticContinuation)
                {
                    var previousSubmission = new ComposerSubmission("first", [], selection.InstanceId, []);
                    typeof(ComposerSubmission).GetProperty("SuppressAutomaticContinuation", hidden)!
                        .SetValue(previousSubmission, true);
                    // Exercise the real provider lifecycle with the same admission flag
                    // used by a scheduled old run, without scheduling or calling a service.
                    type.GetMethod("RunProviderTurnsAsync", hidden)!.Invoke(vm,
                        [thread, previousSubmission, new[] { selection }, null, CancellationToken.None]);
                }
                else SendByKey("first");
                Await(() => driver.ReadyForStop.Task.IsCompleted && driver.Started.Count == 1,
                    "the fake provider owns the initial composer run and has installed its cancellation observer");
                vm.ComposerText = "queued";
                vm.SendPromptCommand.Execute("queue");
                Await(() => vm.QueuedPrompts.Count == 1, "the earlier follow-up is already queued");

                var stop = composer.GetVisualDescendants().OfType<Button>()
                    .Single(button => ReferenceEquals(button.Command, vm.StopPreviewTurnCommand));
                Await(() => vm.CanRequestActiveRunStop && stop.IsEffectivelyEnabled &&
                    stop.CommandParameter is ComposerStopTarget, "the visible Stop binding targets the owned run");
                Require(stop.IsEffectivelyVisible, "the live Stop control is visible before activation");
                stop.Command!.Execute(stop.CommandParameter);
                Await(() => driver.InterruptReached.Task.IsCompleted && vm.IsActiveThreadStopping,
                    "the bound Stop command cancels the fake provider; its acknowledgement remains pending");
                Require(!driver.ReleaseInterrupt.Task.IsCompleted,
                    "the fixture has not acknowledged Stop before the new send");
                Require(driver.Started.SequenceEqual(["first"]) && vm.QueuedPrompts.Select(item => item.Text).SequenceEqual(["queued"]),
                    "clicking Stop by itself starts no backlog");
                if (!sendAgain)
                {
                    driver.ReleaseInterrupt.TrySetResult();
                    Await(() => !vm.IsActiveThreadRunning, "the suppressed old run finished without another send");
                    Pump(100);
                    Require(driver.Started.SequenceEqual(["first"]) && vm.QueuedPrompts.Select(item => item.Text).SequenceEqual(["queued"]),
                        "a stopped scheduled-like run still holds its backlog without an explicit resend");
                    return;
                }
                SendByKey("sent");
                Require(driver.Started.SequenceEqual(["first"]) &&
                    vm.QueuedPrompts.Select(item => item.Text).SequenceEqual(["queued", "sent"]) && vm.ComposerText.Length == 0,
                    "Explicit composer send while Stop is pending appends behind the held prompt without restarting early.");

                driver.ReleaseInterrupt.TrySetResult();
                Await(() => driver.Started.Count == 3 && !vm.IsActiveThreadRunning, suppressAutomaticContinuation
                    ? "An explicit resend releases the queue even if the stopped old run forbade automatic continuation."
                    : "after provider acknowledgement both queued prompts finish");
                var queuedNow = vm.QueuedPrompts.Select(item => item.Text).ToArray();
                var durableOrder = store.GetThread(thread.ThreadId)!.Turns.Select(turn => turn.UserMessage).ToArray();
                Require(driver.Started.SequenceEqual(["first", "queued", "sent"]) && queuedNow.Length == 0 &&
                    durableOrder.SequenceEqual(["first", "queued", "sent"]),
                    $"releasing hold dispatches both ordinary prompts in FIFO order, not as old-turn steer; " +
                    $"started=[{string.Join(", ", driver.Started)}], queue=[{string.Join(", ", queuedNow)}], " +
                    $"durable=[{string.Join(", ", durableOrder)}], framed={driver.PortableContextCount}");
            }
            finally
            {
                driver.ReleaseInterrupt.TrySetResult();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            void SendByKey(string text)
            {
                vm.ComposerText = text;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                input.Focus();
                Pump(80);
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump(150);
            }
        }
        finally { root.Delete(recursive: true); }

        static void Await(Func<bool> done, string expectation)
        {
            for (var elapsed = 0; !done() && elapsed < 8000; elapsed += 20) Pump(20);
            Require(done(), expectation);
        }
    }

    private sealed class HeldStopFixtureDriver : IStreamingProviderDriver
    {
        public ProviderDriverKind Kind => ProviderDriverKind.Cursor;
        public string DisplayName => "In-process fixture";
        public List<string> Started { get; } = [];
        public int PortableContextCount { get; private set; }
        public TaskCompletionSource ReadyForStop { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource InterruptReached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseInterrupt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The in-process test driver does not probe executables or remote services.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            const string latest = "\n\nLatest request:\n";
            var prompt = request.Prompt;
            if (prompt.StartsWith("Earlier conversation in this thread.", StringComparison.Ordinal) &&
                prompt.LastIndexOf(latest, StringComparison.Ordinal) is var separator && separator >= 0)
            {
                // Cursor uses the normal portable context wrapper. Compare the exact
                // latest user message, not the earlier conversation text prefixed on wire.
                prompt = prompt[(separator + latest.Length)..];
                PortableContextCount++;
            }
            Started.Add(prompt);
            if (prompt == "first")
            {
                using var registration = cancellationToken.Register(() => InterruptReached.TrySetResult());
                ReadyForStop.TrySetResult();
                await InterruptReached.Task;
                await ReleaseInterrupt.Task;
                cancellationToken.ThrowIfCancellationRequested();
            }
            yield return new(ProviderStreamEventKind.Completed, "Offline fixture result");
        }
    }
}
