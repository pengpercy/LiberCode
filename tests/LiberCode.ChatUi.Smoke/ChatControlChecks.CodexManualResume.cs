using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows.Input;
using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCodexManualResume(bool writerBusy = false)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string session = "owned-fixture-native-session";
        var root = Directory.CreateTempSubdirectory("libercode-native-codex-manual-resume-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
        var driver = new ManualResumeComposerFixture(session, writerBusy);
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var selection = new ModelSelection("codex-resume-fixture", driver.Kind, "fixture-model", "");
            store.WriteSetting("project.location:resume-fixture", root.FullName);
            var thread = store.CreateThread("resume-fixture", "Fixture", "Manual native resume fixture", selection);
            vm = new MainWindowViewModel(store);
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            drivers[driver.Kind] = driver;
            var provider = new ProviderInstanceInfo(selection.InstanceId, driver.Kind, "Offline Codex", "", true, true,
                [new(selection.ModelId, "Fixture model", driver.Kind, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName));
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            vm.ActiveThread = null;
            vm.ActiveThread = thread;

            var composer = new Composer { DataContext = vm };
            window = new Window { Width = 980, Height = 650, Content = composer };
            window.Show();
            Pump(150);
            var command = typeof(MainWindowViewModel).GetProperty("ContinueNativeCodexConversationCommand")?.GetValue(vm) as ICommand;
            Require(command is not null, "the composer has an explicit native resume entry point independent of Send");
            var button = composer.FindControl<Button>("ContinueNativeCodexButton")!;
            Require(!button.IsEffectivelyVisible, "a thread with no proven native turn offers no native resume");
            command!.Execute(null); // Even a stale accessibility invocation must stay inside the guard.
            vm.SendPromptCommand.Execute(null);
            Pump(120);
            Require(driver.Requests.Count == 0 && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "neither an unavailable resume nor ordinary blank Send launches or creates a turn");

            vm.ComposerText = "Original prompt that must not replay";
            vm.SendPromptCommand.Execute(null);
            Await(() => driver.Requests.Count == 1 && !vm.IsActiveThreadRunning &&
                store.GetThread(thread.ThreadId)!.Turns.LastOrDefault()?.Execution is { NativeSessionConfirmed: true },
                "the first ordinary fixture turn records a real app-native anchor");
            Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, "the exact verified Codex thread now offers Continue");

            vm.ComposerText = "An unsent draft";
            command.Execute(null);
            Pump(120);
            Require(driver.Requests.Count == 1 && vm.ComposerText == "An unsent draft", "Continue does not consume or send a draft");
            vm.ComposerText = "";
            using (var bytes = new MemoryStream("synthetic attachment"u8.ToArray()))
                vm.Attachments.Add(Task.Run(() => ComposerAttachment.ReadAsync("fixture.txt", bytes)).GetAwaiter().GetResult());
            command.Execute(null);
            Pump(120);
            Require(driver.Requests.Count == 1 && vm.Attachments.Count == 1, "Continue does not consume or send an attachment");
            vm.Attachments.Clear();

            var queues = (Dictionary<string, ObservableCollection<QueuedPrompt>>)typeof(MainWindowViewModel)
                .GetField("_queues", hidden)!.GetValue(vm)!;
            queues[thread.ThreadId] = [new(Guid.NewGuid(), selection, new("Queued fixture", [], selection.InstanceId, []))];
            command.Execute(null);
            Pump(120);
            Require(driver.Requests.Count == 1 && queues[thread.ThreadId].Count == 1,
                "an explicit native continuation does not leapfrog a queued draft");
            queues.Remove(thread.ThreadId);

            vm.AttachmentFeedback = "";
            Pump(80);
            var resumeClicks = 0;
            button.Click += (_, _) => resumeClicks++;
            Require(ReferenceEquals(button.Command, command), "Continue button binds the exact native command");
            var lastOwnedTurn = store.GetThread(thread.ThreadId)!.Turns[^1];
            var before = lastOwnedTurn.Execution!;
            Require(before is { Started: true, NativeSessionConfirmed: true, ProviderCompletedAt: not null,
                Status: ThreadStatus.Completed, SessionScope.Length: > 0 },
                "fixture recorded a settled native scope");
            Require(lastOwnedTurn.TurnId.StartsWith("turn:", StringComparison.Ordinal) &&
                Guid.TryParseExact(before.ApplicationRunId, "N", out var appRun) && appRun != Guid.Empty,
                "SQLite row identity is separate from the recorded application run receipt");

            if (writerBusy)
            {
                Click(window, button);
                Await(() => driver.Requests.Count == 2 && driver.AdmissionConfirmed && !vm.IsActiveThreadRunning &&
                    !vm.IsActiveThreadSettling,
                    "the real Continue click receives the confirmed writer-busy refusal before native turn start");
                var refused = store.GetThread(thread.ThreadId)!.Turns;
                Require(resumeClicks == 1 && driver.ManualTurnStarts == 0 && refused.Count == 1 &&
                    refused[0].TurnId == lastOwnedTurn.TurnId && refused[0].Execution?.ApplicationRunId == before.ApplicationRunId &&
                    refused[0].Execution?.SessionId == session && vm.ComposerText.Length == 0 &&
                    store.ReadComposerQueue().Count == 0 && button.IsEffectivelyVisible && button.IsEffectivelyEnabled,
                    "writer busy leaves the original durable anchor and Continue entry intact without sending");
                CheckManualRequest(driver.Requests[1]);
                Require(!vm.AttachmentFeedback.Contains("UNTRUSTED", StringComparison.Ordinal) &&
                    (vm.AttachmentFeedback.Contains("另一个 Codex", StringComparison.Ordinal) ||
                     vm.AttachmentFeedback.Contains("another Codex client", StringComparison.OrdinalIgnoreCase)),
                    "the real composer shows a safe actionable busy message, not provider error text");
                driver.Release.TrySetResult();
                Pump(160);
                Require(driver.Requests.Count == 2 && driver.ManualTurnStarts == 0,
                    "the released writer does not cause an automatic retry");
                Click(window, button);
                Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling && store.GetThread(thread.ThreadId)!.Turns.Count == 2,
                    "only the actual second Continue click settles one empty exact-session continuation");
                CheckManualRequest(driver.Requests[2]);
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(root.FullName, "fixture.db"));
                var reopenedHistory = reopened.GetThread(thread.ThreadId)!.Turns;
                Require(resumeClicks == 2 && driver.Requests.Count == 3 && driver.ManualTurnStarts == 1 &&
                    reopenedHistory[0].TurnId == lastOwnedTurn.TurnId && reopenedHistory[0].UserMessage == "Original prompt that must not replay" &&
                    reopenedHistory[1].UserMessage.Length == 0 && reopenedHistory[1].Execution is
                        { Status: ThreadStatus.Completed, NativeSessionConfirmed: true, SessionId: session } &&
                    reopened.ReadComposerQueue().Count == 0,
                    "fresh SQLite sees only the original and one empty same-session continuation without replay");
                return;

                void CheckManualRequest(ProviderTurnRequest attempt) => Require(attempt.RequireExactResume &&
                    attempt.ResumeSessionId == session && attempt.Selection == selection && attempt.ConversationOwnerId == thread.ThreadId &&
                    attempt.Prompt.Length == 0 && attempt.Attachments is not { Count: > 0 } && attempt.Orchestrator is null &&
                    typeof(ProviderTurnRequest).GetProperty("ManualCodexResume")?.GetValue(attempt) is not null,
                    "the actual button attempts only a signed empty continuation on the exact original owner");
            }

            Click(window, button);
            try
            {
                Await(() => driver.Requests.Count == 2 && driver.AdmissionConfirmed,
                    "the visible command dispatches the pinned native continuation");
            }
            catch (InvalidOperationException ex)
            {
                var durable = store.GetThread(thread.ThreadId)!;
                var last = durable.Turns.LastOrDefault()?.Execution;
                throw new InvalidOperationException(
                    $"Resume clicks={resumeClicks}, requests={driver.Requests.Count}, admission={driver.AdmissionConfirmed}, " +
                    $"sameSelection={last?.Selection == selection}, settling={vm.IsActiveThreadSettling}, running={vm.IsActiveThreadRunning}, " +
                    $"draft={vm.ComposerText.Length}/{vm.Attachments.Count}/{vm.ReplyDraft is not null}, " +
                    $"durableTurns={durable.Turns.Count}, status={durable.Status}/{last?.Status}, " +
                    $"native={last?.NativeSessionConfirmed}, scoped={!string.IsNullOrEmpty(last?.SessionScope)}, " +
                    $"buttonEnabled={button.IsEffectivelyEnabled}, feedback={vm.AttachmentFeedback}", ex);
            }
            Require(resumeClicks == 1, "the real pointer invoked the visible Continue button exactly once");
            command.Execute(null);
            Pump(120);
            Require(driver.Requests.Count == 2, "a repeated click while Continue is active never starts another provider request");
            var request = driver.Requests[1];
            Require(request.RequireExactResume && request.ResumeSessionId == session && request.Prompt.Length == 0 &&
                request.Attachments is not { Count: > 0 } && request.Orchestrator is null &&
                request.ConversationOwnerId == thread.ThreadId &&
                typeof(ProviderTurnRequest).GetProperty("ManualCodexResume")?.GetValue(request) is not null,
                "only a typed continuation, exact local owner, and no original prompt or attachments are handed to native Codex");
            vm.ComposerText = "Draft typed while native resume waits for its ACK";
            driver.Release.TrySetResult();
            Await(() => !vm.IsActiveThreadRunning, "the late typed refusal settles locally");
            Require(driver.Requests.Count == 2 && driver.ManualTurnStarts == 0 &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 1 &&
                vm.ComposerText == "Draft typed while native resume waits for its ACK" &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && button.IsEffectivelyVisible,
                "late refusal does not send, erase the draft, replace the owner, or mask the confirmed anchor");
            Pump(120);
            Require(driver.Requests.Count == 2, "late refusal never starts an automatic retry");

            vm.ComposerText = "";
            Click(window, button);
            Await(() => !vm.IsActiveThreadRunning && store.GetThread(thread.ThreadId)!.Turns.Count == 2,
                "the continuation settles in the original app conversation, without queue chaining");
            Require(driver.Requests.Count == 3 && driver.ManualTurnStarts == 1 &&
                driver.Requests[2].Selection == selection && driver.Requests[2].ResumeSessionId == session,
                "only the explicit second click starts one turn in the original native session and model");
            var history = store.GetThread(thread.ThreadId)!.Turns;
            Require(history[0].UserMessage == "Original prompt that must not replay" &&
                history[1].UserMessage.Length == 0 && history[1].Execution is
                { Status: ThreadStatus.Completed, NativeSessionConfirmed: true, SessionId: session },
                "the old local message is unchanged and the native continuation has no fabricated new user message");
        }
        finally
        {
            driver.Release.TrySetResult();
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            root.Delete(recursive: true);
        }

        static void Await(Func<bool> condition, string message)
        {
            for (var elapsed = 0; elapsed < 8000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), message);
        }
    }

    private sealed class ManualResumeComposerFixture(string session, bool writerBusy) : IStreamingProviderDriver
    {
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Offline composer continuation";
        public List<ProviderTurnRequest> Requests { get; } = [];
        public bool AdmissionConfirmed { get; private set; }
        public int ManualTurnStarts { get; private set; }
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The test does not start a vendor provider.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (Requests.Count > 1)
            {
                var confirm = typeof(ProviderTurnRequest).GetProperty("ConfirmManualCodexResume")?.GetValue(request) as Func<bool>;
                AdmissionConfirmed = confirm?.Invoke() == true;
                if (writerBusy && Requests.Count == 2)
                {
                    Require(AdmissionConfirmed && request.RequireExactResume && request.ResumeSessionId == session && request.Prompt.Length == 0,
                        "only an application-confirmed exact empty resume may receive the inert busy refusal");
                    var busy = Enum.TryParse<ProviderResumeRefusal>("CodexManualNativeThreadInUse", out var refusal)
                        ? (ProviderResumeRefusal?)refusal : null;
                    yield return new(ProviderStreamEventKind.Error, "UNTRUSTED writer busy text") { ResumeRefusal = busy };
                    yield break;
                }
                // Simulate a pending exact native thread/resume acknowledgment.
                await Release.Task.WaitAsync(cancellationToken);
                if (!AdmissionConfirmed || confirm!.Invoke() != true)
                {
                    var typed = Enum.TryParse<ProviderResumeRefusal>("CodexManualAuthorizationChanged", out var refusal)
                        ? (ProviderResumeRefusal?)refusal : null;
                    yield return new(ProviderStreamEventKind.Error, "Fixture authorization changed before turn/start") { ResumeRefusal = typed };
                    yield break;
                }
                ManualTurnStarts++;
            }
            yield return new(ProviderStreamEventKind.SessionIdentity, session, NativeTurnId: $"native-fixture-{Requests.Count}");
            yield return new(ProviderStreamEventKind.Completed, "Synthetic success");
        }
    }
}
