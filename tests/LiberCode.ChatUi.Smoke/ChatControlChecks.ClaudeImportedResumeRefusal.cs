using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ClaudeImportedResumeRefusal()
    {
        if (OperatingSystem.IsWindows()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string id = "fixture-imported-native-id";
        const string secretMarker = "FIXTURE-VENDOR-PRIVATE-DIAGNOSTIC";
        const string firstDraft = "Keep this explicit draft";
        const string secondDraft = "This is a different explicit draft";
        var temp = Directory.CreateTempSubdirectory("libercode-imported-claude-refusal-");
        Window? window = null;
        MainWindowViewModel? vm = null;
        try
        {
            var workspace = Directory.CreateDirectory(Path.Combine(temp.FullName, "workspace")).FullName;
            var profile = Directory.CreateDirectory(Path.Combine(temp.FullName, "profile")).FullName;
            Directory.CreateDirectory(Path.Combine(profile, "projects", "fixture-workspace"));
            var noLaunchMarker = Path.Combine(workspace, "fixture-launched");
            var cli = Path.Combine(temp.FullName, "never-launch-fixture");
            File.WriteAllText(cli, "#!/bin/sh\nprintf '%s\\n' started >> fixture-launched\nexit 17\n");
            File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "app.db"));
            var selection = new ModelSelection("fixture-claude-resume", ProviderDriverKind.Claude, "fixture-model", "");
            var seed = new ChatTurnRecord("imported-last-fixture-turn", "Synthetic already-imported input", "",
                "Claude Code", selection.ModelId, "", "", [], [], Execution: new(selection, null, null, Started: false));
            var template = new InMemoryOrchestrationEngine().CreateThread("fixture-project", "Fixture project", "Imported fixture", selection);
            var imported = template with
            {
                Status = ThreadStatus.Completed,
                Turns = [seed],
                ImportedConversation = new(selection.InstanceId, id, workspace, "", profile, seed.TurnId)
            };
            Require(store.ImportProjectHistory(imported.ProjectId, workspace, new ProjectConfiguration(), [imported]) == 1,
                "the synthetic import checkpoint is written to the actual SQLite thread store");

            vm = new MainWindowViewModel(store);
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            var recording = new ObservedClaudeResumeDriver(secretMarker);
            drivers[ProviderDriverKind.Claude] = recording;
            var descriptor = new ModelDescriptor(selection.ModelId, "Fixture model", selection.Driver, [], "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Fixture Claude", "", true, true,
                [descriptor], new ProviderConfiguration(BinaryPath: cli, HomePath: profile));
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            vm.ActiveThread = null;
            vm.ActiveThread = store.GetThread(imported.ThreadId);
            var timeline = new MessagesTimeline { DataContext = vm };
            var composer = new Composer { DataContext = vm };
            var layout = new Grid { RowDefinitions = new RowDefinitions("*,200") };
            layout.Children.Add(timeline);
            Grid.SetRow(composer, 1);
            layout.Children.Add(composer);
            window = new Window { Width = 960, Height = 1000, Content = layout };
            window.Show();
            Pump(120);

            Send(firstDraft, 2);
            Send(secondDraft, 3);
            var stored = store.GetThread(imported.ThreadId)!;
            Require(recording.Requests.Count == 2 && recording.Requests.All(request =>
                request.ResumeSessionId == id &&
                typeof(ProviderTurnRequest).GetProperty("ImportedNativeSession")?.GetValue(request) is true),
                "both explicit commands retain the real imported checkpoint and never ask to start a replacement");
            Require(recording.Requests.Select(request => request.Prompt).SequenceEqual([firstDraft, secondDraft]),
                "only explicit current drafts reach the cold preflight, never the imported source or the earlier rejected draft");
            Require(!File.Exists(noLaunchMarker), "neither refusal launches even the inert executable");
            Require(stored.ImportedConversation == imported.ImportedConversation && stored.Turns[0].TurnId == seed.TurnId &&
                stored.Turns.Select(turn => turn.UserMessage).SequenceEqual([seed.UserMessage, firstDraft, secondDraft]),
                "the original imported identity/history and both unsent user drafts are retained");
            Require(stored.Turns.Skip(1).All(turn => turn.Execution is { Started: false, Status: ThreadStatus.Failed, SessionId: null } &&
                string.IsNullOrEmpty(turn.AssistantMarkdown)), "refusal is not sent history or a manufactured assistant reply");
            static bool RefusalDetail(string? detail) => detail is
                "无法确认导入的原 Claude 会话有可恢复的历史。未发送消息；如需继续，请明确开启新上下文。" or
                "Could not confirm any resumable history for the imported Claude conversation. Nothing was sent. To continue, explicitly start a new context.";
            Require(vm.ActiveTurns.Skip(1).All(turn => turn.TimelineNotices.Any(notice => RefusalDetail(notice.Detail))),
                "the real timeline projects a fixed refusal explanation for each unsent draft");
            Require(timeline.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && RefusalDetail(text.Text)),
                "the fixed refusal explanation is visible in the actual timeline");
            Require(!timeline.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains(secretMarker, StringComparison.Ordinal) == true),
                "the vendor diagnostic cannot reach the timeline");

            void Send(string text, int turns)
            {
                vm.ComposerText = text;
                var operation = vm.SendPromptCommand.ExecuteAsync(null);
                for (var elapsed = 0; elapsed < 8000 &&
                    (!operation.IsCompleted || vm.IsActiveThreadRunning || store.GetThread(imported.ThreadId)!.Turns.Count < turns); elapsed += 20)
                    Pump(20);
                Require(operation.IsCompletedSuccessfully && !vm.IsActiveThreadRunning &&
                    store.GetThread(imported.ThreadId)!.Turns.Count == turns, "the actual composer dispatch settled the refusal once");
                Pump(120);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            temp.Delete(recursive: true);
        }
    }

    private sealed class ObservedClaudeResumeDriver(string secretMarker) : IStreamingProviderDriver
    {
        private readonly ClaudeCliDriver _driver = new();
        public ProviderDriverKind Kind => ProviderDriverKind.Claude;
        public string DisplayName => "Offline Claude preflight";
        public List<ProviderTurnRequest> Requests { get; } = [];
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This fixture never probes a vendor provider.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            await foreach (var item in _driver.ExecuteTurnAsync(request, cancellationToken))
                yield return item.ResumeRefusal is not null ? item with { Text = secretMarker } : item;
        }
    }
}
