using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeStoppedQuestionDraftText()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string sent = "Begin an inert local question";
        const string prefix = "Earlier draft";
        const string first = "Purple, like this";
        const string last = "Also this";
        const string combined = prefix + "\n\n" + first + "\n\n" + last;
        const string peerBody = "A peer window owns this replacement.";
        const string foreignBody = "An unrelated conversation stays unchanged.";
        var temp = Directory.CreateTempSubdirectory("lc-stopped-question-draft-");
        try
        {
            Run(peerConflict: false);
            Run(peerConflict: true);
            Console.WriteLine("Native stopped question accepted: exact two answers restored once; peer and foreign drafts were not overwritten.");
        }
        finally { temp.Delete(recursive: true); }

        void Run(bool peerConflict)
        {
            var checkout = temp.CreateSubdirectory(peerConflict ? "conflict" : "positive").FullName;
            var database = Path.Combine(checkout, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            const string project = "stop-question-fixture";
            const string instance = "in-process-cancelled-question";
            var driver = new StoppedQuestionDraftDriver();
            var selection = new ModelSelection(instance, driver.Kind, "fixture-model", "");
            var provider = new ProviderInstanceInfo(instance, driver.Kind, "Inert fixture", "", true, true,
                [new(selection.ModelId, "Fixture model", driver.Kind, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: checkout));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting("project.location:" + project, checkout);
            var thread = store.CreateThread(project, "Fixture", "Own pending question", selection);
            var foreign = store.CreateThread(project, "Fixture", "Foreign draft", selection);
            store.WriteComposerDraft(foreign.ThreadId, foreignBody);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
            ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!)[driver.Kind] = driver;
            vm.ActiveThread = thread;
            var window = new MainWindow { Width = 1200, Height = 850, DataContext = vm };
            try
            {
                window.Show();
                window.Activate();
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                WaitFor(() => input.IsEffectivelyVisible && input.IsEffectivelyEnabled &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && vm.SelectedProvider?.InstanceId == instance,
                    "actual composer owns the inert local fixture provider");
                Require(input.IsFocused || input.Focus(), "ordinary composer receives physical question trigger text");
                window.KeyTextInput(sent);
                WaitFor(() => input.Text == sent && send.IsEffectivelyEnabled, "the sole inert trigger is visible and ready to send");
                Click(window, send);
                WaitFor(() => driver.Started.Task.IsCompletedSuccessfully && vm.IsActiveThreadRunning && string.IsNullOrEmpty(input.Text),
                    "one inert provider turn owns the real active run and emptied its submitted draft");

                Require(input.IsFocused || input.Focus(), "ordinary composer can hold existing draft while the inert run is active");
                window.KeyTextInput(prefix);
                WaitFor(() => input.Text == prefix && vm.ComposerText == prefix,
                    "actual native keyboard input bound the draft during the inert turn");
                typeof(MainWindowViewModel).GetMethod("FlushComposerTextDraft", hidden)!.Invoke(vm, null);
                Require(reader.ReadComposerDraft(thread.ThreadId) == prefix,
                    "the owned product draft flush saved the existing draft before the pending question");
                driver.ReleaseQuestion.TrySetResult();
                ComposerProviderQuestionPanel? panel = null;
                WaitFor(() => driver.Question.IsPending && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                    vm.ProviderQuestion is not null &&
                    (panel = composer.GetVisualDescendants().OfType<ComposerProviderQuestionPanel>()
                        .SingleOrDefault(view => view.IsEffectivelyVisible && ReferenceEquals(view.DataContext, vm.ProviderQuestion))) is not null,
                    "the real native question surface belongs to the exact inert run");
                var question = vm.ProviderQuestion!;
                Require(question.Step == "1 / 3", "the actual card begins on the first declared question");
                TypeAnswer(first);
                Next(2);
                var choice = panel!.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, question.ChooseCommand) &&
                    ReferenceEquals(button.CommandParameter, question.Choices.Single()));
                choice.BringIntoView();
                Pump(65);
                Click(window, choice);
                TypeAnswer("  ");
                Require(question.Choices.Single().IsSelected && question.CanGoNext,
                    "the middle card is navigable through its fixture preset while typed answer is only blank");
                Next(3);
                TypeAnswer(last);
                Require(question.CanSubmit && driver.Question.IsPending &&
                    vm.ComposerText == prefix && reader.ReadComposerDraft(thread.ThreadId) == prefix,
                    "typed question fields are separate from the existing draft and remain unsubmitted");

                var stop = composer.GetVisualDescendants().OfType<Button>().Single(button =>
                    ReferenceEquals(button.Command, vm.StopPreviewTurnCommand));
                WaitFor(() => stop.IsEffectivelyVisible && stop.IsEffectivelyEnabled &&
                    stop.CommandParameter is ComposerStopTarget && stop.Bounds.Width > 0 &&
                    window.InputHitTest(Center(stop, window)) is Visual hit && (ReferenceEquals(hit, stop) || stop.IsVisualAncestorOf(hit)),
                    "current owned question exposes the real hit-tested Stop button");
                var clipboard = window.Clipboard!;
                var priorClipboard = clipboard.TryGetTextAsync();
                WaitFor(() => priorClipboard.IsCompletedSuccessfully, "read the headless clipboard without changing it");
                if (peerConflict)
                {
                    reader.WriteComposerDraft(thread.ThreadId, peerBody);
                    Require(vm.ComposerText == prefix && reader.ReadComposerDraft(thread.ThreadId) == peerBody,
                        "fresh peer SQLite changed the owned draft after the visible capture, while composer is still on the previous body");
                }

                Click(window, stop);
                WaitFor(() => driver.Stopped.Task.IsCompletedSuccessfully && !driver.Question.IsPending &&
                    vm.ProviderQuestion is null && !vm.IsActiveThreadRunning &&
                    reader.GetThread(thread.ThreadId) is { Turns.Count: 1 } settled &&
                    settled.Turns[0].Execution?.Status == ThreadStatus.Interrupted,
                    "the real owned Stop reaches the inert provider token and durably settles Interrupted");
                Require(driver.Stopped.Task.Result is null && driver.Calls == 1 &&
                    reader.GetThread(thread.ThreadId)!.Turns[0].UserMessage == sent &&
                    reader.GetThread(foreign.ThreadId)!.Turns.Count == 0 && reader.ReadComposerQueue().Count == 0,
                    "no answer is submitted or queued and no foreign/provider turn has been sent");

                if (!peerConflict)
                {
                    Console.WriteLine("Native stopped question preflight: real fields, pending request, accepted Stop and durable Interrupted.");
                    Require(input.Text == combined && vm.ComposerText == combined &&
                        reader.ReadComposerDraft(thread.ThreadId) == combined,
                        "W1182 red: confirmed owned Stop must return the exact two nonblank answers to the existing draft");
                    Pump(150);
                    Require(input.Text == combined && reader.ReadComposerDraft(thread.ThreadId) == combined,
                        "the exact stop receipt appends once, even after subsequent mounted updates");
                }
                else
                {
                    Require(reader.ReadComposerDraft(thread.ThreadId) == peerBody &&
                        !vm.ComposerText.Contains(first, StringComparison.Ordinal),
                        "stale draft capture never silently overwrites or merges into a peer owner's newer data");
                    var afterStop = clipboard.TryGetTextAsync();
                    WaitFor(() => afterStop.IsCompletedSuccessfully, "read the unchanged clipboard after Stop");
                    Require(afterStop.Result == priorClipboard.Result, "Stop never automatically sends the recoverable text to the clipboard");
                    var copy = composer.FindControl<Button>("CopyCanceledQuestionAnswersButton");
                    WaitFor(() => copy is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                        "scoped conflict exposes a real deliberate copy action in the current owning composer");
                    var visitProperty = typeof(MainWindowViewModel).GetProperty("ComposerDraftVisit", hidden)!;
                    var visit = visitProperty.GetValue(vm);
                    vm.IsSettingsOpen = true;
                    SettingsWindow? settings = null;
                    WaitFor(() => (settings = window.OwnedWindows.OfType<SettingsWindow>()
                        .SingleOrDefault(w => w.IsVisible)) is not null && !copy!.IsEffectivelyVisible,
                        "real mounted preferences temporarily suspends Copy on the same owned draft");
                    settings!.Close();
                    window.Activate();
                    WaitFor(() => !vm.IsSettingsOpen && copy is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
                        Equals(visit, visitProperty.GetValue(vm)) && vm.ActiveThread?.ThreadId == thread.ThreadId,
                        "closing mounted preferences restores Copy on the same draft visit");
                    Click(window, copy!);
                    var copied = clipboard.TryGetTextAsync();
                    WaitFor(() => copied.IsCompletedSuccessfully && copied.Result == first + "\n\n" + last &&
                        !copy!.IsEffectivelyVisible && reader.ReadComposerDraft(thread.ThreadId) == peerBody,
                        "explicit copy gets exactly the two unsent answers, retires the offer and never rewrites the peer draft");
                }
                Require(reader.ReadComposerDraft(foreign.ThreadId) == foreignBody &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && reader.ReadFullComposerDraftState(thread.ThreadId)?.Attachments.Count == 0,
                    "foreign draft, current ownership and ordinary attachment state are undisturbed");

                void TypeAnswer(string answer)
                {
                    var field = panel!.GetVisualDescendants().OfType<TextBox>().Single(e =>
                        e.IsEffectivelyVisible && e.IsEffectivelyEnabled);
                    field.BringIntoView();
                    Pump(65);
                    Require(field.IsFocused || field.Focus(), "actual question TextBox receives native text input");
                    window.KeyTextInput(answer);
                    WaitFor(() => field.Text == answer && question.CustomAnswer == answer && driver.Question.IsPending,
                        "one exact answer is typed into the mounted question rather than submitting");
                }

                void Next(int step)
                {
                    var next = panel!.GetVisualDescendants().OfType<Button>().Single(button =>
                        ReferenceEquals(button.Command, question.NextCommand));
                    WaitFor(() => next.IsEffectivelyVisible && next.IsEffectivelyEnabled, "native question's exact Next becomes actionable");
                    Click(window, next);
                    WaitFor(() => question.Step == $"{step} / 3" && question.CustomAnswer.Length == 0,
                        "actual Next advances to a clean answer field");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
    }

    private sealed class StoppedQuestionDraftDriver : IStreamingProviderDriver
    {
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Inert local question cancellation";
        public int Calls { get; private set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseQuestion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string?> Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ProviderUserQuestion Question { get; } = (ProviderUserQuestion)Activator.CreateInstance(
            typeof(ProviderUserQuestion), BindingFlags.Instance | BindingFlags.NonPublic, binder: null,
            ["inert-stop-draft-question", new ProviderUserQuestionItem[]
            {
                new("first", "First answer", "Type a first answer", true, []),
                new("middle", "Blank answer", "Pick the navigation-only preset", true, [new("Skip for now", "")]),
                new("last", "Last answer", "Type a final answer", true, [])
            }], culture: null)!;

        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The fixture must not probe or start a real provider.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ++Calls;
            Started.TrySetResult();
            await ReleaseQuestion.Task.WaitAsync(cancellationToken);
            try
            {
                yield return new(ProviderStreamEventKind.UserQuestionRequired, "", UserQuestion: Question);
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            finally
            {
                Question.TryCancel();
                var take = typeof(ProviderUserQuestion).GetMethod("TakeAnswerAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Stopped.TrySetResult(await ((Task<string?>)take.Invoke(Question, [CancellationToken.None])!));
            }
        }
    }
}
