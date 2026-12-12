using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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
    internal static void NativeCodexResumeAfterConfirmedStop(bool viaEnter = false)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        Exercise(false, viaEnter);
        Exercise(true, viaEnter);

        static void Exercise(bool exactReceipt, bool viaEnter)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            const string prompt = "Work already delivered to the original turn";
            var root = Directory.CreateTempSubdirectory("libercode-native-resume-after-stop-");
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            var driver = new ResumeAfterExplicitStopFixture(exactReceipt);
            MainWindowViewModel? workspace = null;
            Window? window = null;
            try
            {
                using var store = new SqliteOrchestrationEngine(path);
                var selection = new ModelSelection("resume-after-stop", driver.Kind, "fixture-model", "");
                store.WriteSetting("project.location:resume-after-stop", root.FullName);
                var thread = store.CreateThread("resume-after-stop", "Fixture", "Confirmed Codex Stop", selection);
                var vm = workspace = new MainWindowViewModel(store);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
                var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                    .GetField("_drivers", hidden)!.GetValue(router)!;
                drivers[driver.Kind] = driver;
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new ProviderInstanceInfo[]
                {
                    new(selection.InstanceId, driver.Kind, "Offline Codex", "", true, true,
                        [new(selection.ModelId, "Fixture model", driver.Kind, [], "")],
                        new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName))
                });
                vm.ActiveThread = null;
                vm.ActiveThread = thread;
                var composer = new Composer { DataContext = vm };
                window = new Window { Width = 980, Height = 680, Content = composer };
                window.Show();
                Pump(160);
                vm.ComposerText = prompt;
                Pump(80);
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                var resume = composer.FindControl<Button>("ContinueNativeCodexButton")!;
                Require(!resume.IsEffectivelyVisible && send.IsEffectivelyEnabled, "no original turn can yet be resumed");
                Click(window, send);
                var stop = composer.GetVisualDescendants().OfType<Button>()
                    .Single(button => ReferenceEquals(button.Command, vm.StopPreviewTurnCommand));
                Await(() => driver.Ready.Task.IsCompletedSuccessfully && stop.IsEffectivelyVisible &&
                    stop.IsEffectivelyEnabled && stop.CommandParameter is ComposerStopTarget, "Stop owns the acknowledged original turn");
                Click(window, stop);
                Await(() => vm.IsActiveThreadStopping && driver.StopReceived.Task.IsCompletedSuccessfully,
                    "real Stop delivers the distinct native interrupt request");
                Require(!driver.HardToken.IsCancellationRequested && driver.Requests.Count == 1,
                    "the original provider stream owns the interrupt, not generic cancellation or an automatic restart");
                driver.Release.TrySetResult();
                Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling &&
                    store.GetThread(thread.ThreadId)!.Turns.SingleOrDefault()?.Execution is
                        { Status: ThreadStatus.Interrupted, NativeSessionConfirmed: true },
                    "the acknowledged original turn has durably settled as interrupted, not completed");
                Pump(150);
                Require(driver.Requests.Count == 1 && store.ReadComposerQueue().Count == 0,
                    "no automatic continuation or queue entry starts after the stopped turn");
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                void Enter(RawInputModifiers modifiers = RawInputModifiers.None, bool repeat = false)
                {
                    Require(editor.Focus(), "the mounted composer owns the Enter key");
                    window.KeyPress(Key.Enter, modifiers, PhysicalKey.Enter, null);
                    if (repeat) window.KeyPress(Key.Enter, modifiers, PhysicalKey.Enter, null);
                    window.KeyRelease(Key.Enter, modifiers, PhysicalKey.Enter, null);
                    Pump(100);
                }
                if (!exactReceipt)
                {
                    Require(!resume.IsEffectivelyVisible, "an interruption carrying a different native turn ID does not offer continuation");
                    if (viaEnter)
                    {
                        Enter();
                        Require(driver.Requests.Count == 1 && editor.Text == "\n",
                            "empty Enter with no exact stop receipt remains an editor newline");
                    }
                    return;
                }
                Require(resume.IsEffectivelyVisible && resume.IsEffectivelyEnabled,
                    "the visibly interrupted provider-confirmed Codex turn still offers continuation");
                var original = store.GetThread(thread.ThreadId)!.Turns.Single();
                var evidence = typeof(TurnExecutionInfo).GetProperty("CodexUserStoppedNativeTurnId");
                Require(Equals(evidence?.GetValue(original.Execution), ResumeAfterExplicitStopFixture.NativeTurn),
                    "the exact native Stop receipt, not the generic status, survives SQLite");
                if (viaEnter)
                {
                    // Frozen ChatView.browser.test.tsx:431. Only a truly empty, explicit
                    // submit may continue the same interrupted application run.
                    Enter(RawInputModifiers.Shift);
                    Require(editor.Text == "\n" && driver.Requests.Count == 1, "Shift+Enter retains newline ownership");
                    vm.ComposerText = "";
                    Pump(80);
                    var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
                    presenter.PreeditText = "未确认";
                    try { Enter(); }
                    finally { presenter.PreeditText = ""; }
                    Require(driver.Requests.Count == 1, "IME preedit Enter does not request continuation");
                    vm.ComposerText = "  ";
                    Pump(80);
                    Require(editor.Text == "  ", "whitespace draft is mounted before the keyboard test");
                    editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 2;
                    Enter();
                    Require(driver.Requests.Count == 1 && editor.Text == "  \n",
                        "whitespace is still an authored draft");
                    vm.ComposerText = "";
                    Pump(80);
                    var queues = (Dictionary<string, ObservableCollection<QueuedPrompt>>)typeof(MainWindowViewModel)
                        .GetField("_queues", hidden)!.GetValue(vm)!;
                    queues[thread.ThreadId] = [new(Guid.NewGuid(), selection, new("Not for Enter", [], selection.InstanceId, []))];
                    Enter();
                    Require(driver.Requests.Count == 1 && queues[thread.ThreadId].Count == 1,
                        "empty Enter cannot consume or bypass an outstanding queue");
                    queues[thread.ThreadId].Clear();
                    vm.ComposerText = "";
                    Pump(80);
                    Require(string.IsNullOrEmpty(editor.Text) && vm.ComposerText == "" && resume.IsEffectivelyEnabled,
                        "the interrupted native thread is eligible and both editor and draft are empty");
                    Enter(repeat: true);
                    Require(string.IsNullOrEmpty(editor.Text) && vm.ComposerText == "",
                        "empty Enter on the proven interrupted turn requests continuation instead of inserting a newline");
                    Await(() => driver.Requests.Count == 2, "the real Enter shortcut reaches the inert exact-resume driver");
                }
                else Click(window, resume);
                Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 2, "one explicit Continue settles in the same conversation");
                var request = driver.Requests[1];
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                var history = reopened.GetThread(thread.ThreadId)!.Turns;
                Require(driver.Requests.Count == 2 && driver.AdmissionConfirmed &&
                    request is { RequireExactResume: true, Prompt.Length: 0, ResumeSessionId: ResumeAfterExplicitStopFixture.Session } &&
                    request.ConversationOwnerId == thread.ThreadId && request.Selection == selection &&
                    request.Attachments is not { Count: > 0 } && request.ManualCodexResume?.ConfirmedRunId == original.Execution?.ApplicationRunId &&
                    history[0].UserMessage == prompt && history[0].Execution?.Status == ThreadStatus.Interrupted &&
                    history[1].UserMessage.Length == 0 && reopened.ReadComposerQueue().Count == 0,
                    "an empty same-owner request reuses the original anchor without replaying the message");
                if (viaEnter)
                {
                    Require(history[1].Execution?.Status == ThreadStatus.Completed && resume.IsEffectivelyVisible,
                        "the explicit button still permits a completed native turn");
                    Enter();
                    Require(driver.Requests.Count == 2 && editor.Text == "\n" && store.GetThread(thread.ThreadId)!.Turns.Count == 2,
                        "Enter does not silently continue a completed turn or replay the original prompt");
                }
            }
            finally
            {
                driver.StopReceived.TrySetResult();
                driver.Release.TrySetResult();
                window?.Close();
                if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
                root.Delete(recursive: true);
            }
        }
        static void Await(Func<bool> condition, string description)
        {
            for (var elapsed = 0; elapsed < 8000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), description);
        }
    }

    private sealed class ResumeAfterExplicitStopFixture(bool exactReceipt) : IStreamingProviderDriver
    {
        public const string Session = "fixture-owned-codex-stop-session";
        public const string NativeTurn = "fixture-owned-codex-stop-turn";
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Offline Codex Stop and continuation";
        public List<ProviderTurnRequest> Requests { get; } = [];
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource StopReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken HardToken { get; private set; }
        public bool AdmissionConfirmed { get; private set; }
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The fixture does not start an external provider.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (Requests.Count == 1)
            {
                HardToken = cancellationToken;
                using var registration = request.ExplicitCodexStop.Register(() => StopReceived.TrySetResult());
                request.SetCodexQueuedStopAvailable?.Invoke(true);
                yield return new(ProviderStreamEventKind.SessionIdentity, Session, NativeTurnId: NativeTurn);
                Ready.TrySetResult();
                await StopReceived.Task.WaitAsync(cancellationToken);
                await Release.Task.WaitAsync(cancellationToken);
                yield return new(ProviderStreamEventKind.Error, "Offline confirmation", NativeTurnId: exactReceipt ? NativeTurn : "different-native-turn")
                { ExplicitCodexStopConfirmed = true };
                yield break;
            }
            AdmissionConfirmed = request.ConfirmManualCodexResume?.Invoke() == true;
            yield return new(ProviderStreamEventKind.SessionIdentity, Session, NativeTurnId: "explicit-continuation");
            yield return new(ProviderStreamEventKind.Completed, "Offline continuation");
        }
    }
}
