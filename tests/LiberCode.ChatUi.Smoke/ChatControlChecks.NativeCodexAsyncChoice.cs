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
    internal static void NativeCodexAsyncChoice()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "codex-async-choice-fixture", title = "Which branch?";
        var folder = Directory.CreateTempSubdirectory("libercode-async-choice-");
        try
        {
            var path = Path.Combine(folder.FullName, "workspace.sqlite");
            var selection = new ModelSelection(project, ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Inert Codex fixture", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: folder.FullName));
            string ownerId, otherId, forkId;
            using (var writer = new SqliteOrchestrationEngine(path))
            {
                writer.WriteSetting("project.location:" + project, folder.FullName);
                ownerId = writer.CreateThread(project, "Fixture", "Choice owner", selection).ThreadId;
                otherId = writer.CreateThread(project, "Fixture", "Other conversation", selection).ThreadId;
                var seedDriver = new CodexAsyncChoiceFixture(offer: true);
                var seed = Bind(writer, seedDriver, ownerId);
                try
                {
                    seed.ComposerText = "Continue while I decide.";
                    var sent = seed.SendPromptCommand.ExecuteAsync(null);
                    Await(() => sent.IsCompletedSuccessfully && !seed.IsActiveThreadRunning && !seed.IsActiveThreadSettling &&
                        writer.GetThread(ownerId)!.Turns.Count == 1,
                        "the actual composer and inert provider settle one normal turn with an asynchronous question");
                    var stored = writer.GetThread(ownerId)!.Turns.Single();
                    Require(seedDriver.Calls == 1 && !seed.HasProviderQuestion && stored.AssistantMarkdown.Length == 0 &&
                        stored.Execution is { Status: ThreadStatus.Completed, NativeSessionConfirmed: true,
                            CodexAsyncQuestions: { Count: 1 } }, "live provider choice is durably saved without blocking or manufacturing an assistant reply");
                    forkId = writer.ForkThread(ownerId, "Copied history").ThreadId;
                    Require(writer.GetThread(forkId)!.Turns.Single().Execution?.CodexAsyncQuestions is null,
                        "inherited history cannot borrow the original pending question");
                }
                finally { Close(seed); }
            }

            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var driver = new CodexAsyncChoiceFixture(offer: false);
            var vm = Bind(store, driver, ownerId);
            var window = new MainWindow { Width = 1220, Height = 820, DataContext = vm };
            try
            {
                window.Show(); Pump(210);
                var originallySaved = store.GetThread(ownerId)!.Turns.Single();
                Require(originallySaved.AssistantMarkdown.Length == 0 && originallySaved.Execution is
                    { Status: ThreadStatus.Completed, NativeSessionConfirmed: true, CodexAsyncQuestions: { Count: 1 } } &&
                    vm.SelectedProvider?.InstanceId == project && !vm.IsActiveThreadRunning && !vm.HasProviderQuestion,
                    "a fresh SQLite owner retains a completed choice, no assistant prose, and no blocked modal");
                var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                Require(timeline.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.IsEffectivelyVisible && label.Classes.Contains("codexAsyncQuestionTitle") && label.Text == title) &&
                    Choices().Select(button => button.Content as string).SequenceEqual(new[] { "main", "dev" }),
                    "the actual settled timeline shows the pending title and exact ordered choices after SQLite reopen");
                vm.ComposerText = "Keep my independent unfinished draft";
                var option = Choices()[1];
                option.BringIntoView(); Pump(60); Click(window, option);
                Require(vm.ComposerText == "Keep my independent unfinished draft" && driver.Calls == 0,
                    "choosing an async option cannot overwrite an authored draft");
                vm.ComposerText = "";
                Await(() => store.ReadComposerDraft(ownerId) is null, "the visible draft was durably cleared before the competing write");
                using (var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path))
                {
                    peer.WriteComposerDraft(ownerId, "A draft from another window");
                    option = Choices()[1];
                    option.BringIntoView(); Pump(60); Click(window, option); Pump(480);
                    Require(vm.ComposerText == "" && peer.ReadComposerDraft(ownerId) == "A draft from another window",
                        "an invisible durable draft in another window also wins against an async choice");
                    peer.WriteComposerDraft(ownerId, "");
                }
                option = Choices()[1];
                option.BringIntoView(); Pump(60); Click(window, option);
                Require(vm.ComposerText.EndsWith("Which branch?\ndev", StringComparison.Ordinal) &&
                    !vm.HasProviderQuestion && !vm.IsActiveThreadRunning && driver.Calls == 0 &&
                    Choices().Length == 2 && store.ReadComposerQueue().Count == 0,
                    "the actual dev click only stages its exact message draft and leaves the choice pending");
                Go(otherId);
                Require(Choices().Length == 0 && vm.ComposerText.Length == 0,
                    "the unrelated native conversation owns neither choice nor staged draft");
                using var after = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                var persisted = after.GetThread(ownerId)!.Turns.Single();
                Require(persisted.Execution!.CodexAsyncQuestions?.Single().Questions.Single().Options.SequenceEqual(new[] { "main", "dev" }) == true &&
                    after.ReadComposerQueue().Count == 0 && after.GetThread(otherId)!.Turns.Count == 0 &&
                    after.GetThread(forkId)!.Turns.Single().Execution?.CodexAsyncQuestions is null && driver.Calls == 0,
                    "the persisted choice survives unchanged; no reply dispatched, queued, or transferred to another thread");
                Button[] Choices() => timeline.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("codexAsyncChoice")).ToArray();
                void Go(string id)
                {
                    var row = sidebar.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                        button.Classes.Contains("threadRow") && button.DataContext is ThreadRow t && t.Thread.ThreadId == id);
                    Click(window, row, settleMs: 220);
                    Await(() => vm.ActiveThread?.ThreadId == id, "actual sidebar switches to the other exact owner");
                }
            }
            finally { window.Close(); Close(vm); }

            MainWindowViewModel Bind(SqliteOrchestrationEngine engine, CodexAsyncChoiceFixture fixtureDriver, string threadId)
            {
                var vm = new MainWindowViewModel(engine);
                var type = typeof(MainWindowViewModel);
                var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(vm)!;
                var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                    .GetField("_drivers", hidden)!.GetValue(router)!;
                drivers[fixtureDriver.Kind] = fixtureDriver;
                type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
                vm.ActiveThread = null;
                vm.ActiveThread = engine.GetThread(threadId);
                return vm;
            }
        }
        finally { folder.Delete(recursive: true); }

        static void Close(MainWindowViewModel vm) =>
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);

        static void Await(Func<bool> condition, string description)
        {
            for (var spins = 0; spins < 300 && !condition(); spins++) Pump(20);
            Require(condition(), description);
        }
    }

    private sealed class CodexAsyncChoiceFixture(bool offer) : IStreamingProviderDriver
    {
        private int _calls;
        internal int Calls => Volatile.Read(ref _calls);
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Inert async-choice fixture";
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The inert UI fixture must not probe Codex.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            if (!offer) throw new InvalidOperationException("A staged answer must never dispatch.");
            const string session = "async-question-thread", nativeTurn = "async-question-turn";
            yield return new(ProviderStreamEventKind.SessionIdentity, session, NativeTurnId: nativeTurn);
            yield return new(ProviderStreamEventKind.CodexAsyncQuestion, "")
            {
                CodexAsyncQuestion = new(session, nativeTurn, "async-question-item", [new("Which branch?", ["main", "dev"])])
            };
            await Task.Delay(35, cancellationToken);
            yield return new(ProviderStreamEventKind.Completed, "");
        }
    }
}
