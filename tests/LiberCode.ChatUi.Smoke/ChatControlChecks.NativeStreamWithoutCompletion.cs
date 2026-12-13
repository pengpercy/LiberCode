using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // RunExecutionService.test.ts:3135. Drive the local stream consumer, not a real vendor or PR refresh.
    internal static void NativeStreamWithoutCompletion()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-stream-end";
        var root = Directory.CreateTempSubdirectory("libercode-stream-end-");
        var database = Path.Combine(root.FullName, "composer.sqlite");
        var driver = new StreamEndFixture();
        var selection = new ModelSelection(project, driver.Kind, "fixture-model", "");
        var cases = new (string Input, ThreadStatus Status, string Reply)[]
        {
            ("empty", ThreadStatus.Failed, ""),
            ("partial", ThreadStatus.Failed, "An unfinished sentence"),
            ("complete", ThreadStatus.Completed, "A finished answer."),
            ("stop", ThreadStatus.Interrupted, "")
        };
        var ids = new List<string>();
        try
        {
            using (var store = new SqliteOrchestrationEngine(database))
            {
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("project.location:" + project, root.FullName);
                foreach (var item in cases)
                    ids.Add(store.CreateThread(project, "Fixture", item.Input, selection).ThreadId);
                Visit(store, sending: true);
            }
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Visit(reopened, sending: false);
        }
        finally { root.Delete(recursive: true); }

        void Visit(SqliteOrchestrationEngine store, bool sending)
        {
            var vm = new MainWindowViewModel(store);
            var type = typeof(MainWindowViewModel);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(vm)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            drivers[driver.Kind] = driver;
            type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new ProviderInstanceInfo[]
            {
                new(project, driver.Kind, "Offline stream", "", true, true,
                    [new(selection.ModelId, "Fixture model", driver.Kind, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName))
            });
            var composer = new Composer { DataContext = vm };
            var timeline = new MessagesTimeline { DataContext = vm };
            var surface = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            Grid.SetRow(composer, 1);
            surface.Children.Add(timeline);
            surface.Children.Add(composer);
            var window = new Window { Content = surface, Width = 1080, Height = 820 };
            try
            {
                window.Show();
                Pump(150);
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                for (var i = 0; i < cases.Length; i++)
                {
                    var (input, expected, reply) = cases[i];
                    vm.ActiveThread = null;
                    vm.ActiveThread = store.GetThread(ids[i])!;
                    Pump(100);
                    if (sending)
                    {
                        driver.Mode = input;
                        vm.ComposerText = input;
                        Await(() => send.IsEffectivelyVisible && send.IsEffectivelyEnabled, input + ": ready to send");
                        Click(window, send);
                        Await(() => driver.Calls == i + 1, input + ": exactly one in-memory stream started");
                        if (input == "stop")
                        {
                            var stop = composer.GetVisualDescendants().OfType<Button>()
                                .Single(button => ReferenceEquals(button.Command, vm.StopPreviewTurnCommand));
                            Await(() => stop.IsEffectivelyVisible && stop.IsEffectivelyEnabled &&
                                stop.CommandParameter is ComposerStopTarget, "the real Stop button owns this stream");
                            Click(window, stop);
                        }
                    }
                    Await(() => !vm.IsActiveThreadRunning && vm.ActiveTurns is [{ IsLive: false }] &&
                        store.GetThread(ids[i])!.Turns.Count == 1, input + ": stream is released and SQLite settled");
                    var turn = store.GetThread(ids[i])!.Turns.Single();
                    Require(turn.UserMessage == input && turn.Execution?.Status == expected &&
                        (turn.Execution.ProviderCompletedAt is not null) == (expected == ThreadStatus.Completed) &&
                        turn.AssistantMarkdown == reply && turn.WorkLog?.FinalMarkdown == reply,
                        input + ": exact outcome and assistant content only, without synthetic failure text");
                    Pump(150);
                    var labels = timeline.GetVisualDescendants().OfType<TextBlock>()
                        .Where(b => b.IsEffectivelyVisible).Select(b => b.Text ?? "").ToArray();
                    var notices = labels.Count(t => t is "提供方未返回完成状态。" or "The provider ended without reporting completion.");
                    Require(notices == (expected == ThreadStatus.Failed ? 1 : 0),
                        $"{input}: missing completion must be explicit exactly once on the mounted timeline (sending={sending}, notices={notices})");
                    Require(turn.Execution?.ProviderRetry is null &&
                        !labels.Any(t => t.Contains(StreamEndFixture.Marker, StringComparison.Ordinal)) &&
                        !timeline.GetVisualDescendants().OfType<Grid>().Any(g => g.Name == "LiveWorkStatusRow" && g.IsEffectivelyVisible),
                        input + ": no raw transport detail or stale busy row");
                    if (reply.Length > 0)
                        Require(timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                            body.IsEffectivelyVisible && body.Name != "StreamingAssistantMessage" && body.SourceText == reply),
                            input + ": the actual settled reply remains visible");
                    if (sending)
                    {
                        vm.ComposerText = "A new unsent question";
                        Await(() => send.IsEffectivelyVisible && send.IsEffectivelyEnabled, input + ": composer is usable again");
                        vm.ComposerText = "";
                    }
                    Require(driver.Calls == (sending ? i + 1 : cases.Length) && store.ReadComposerQueue().Count == 0,
                        input + ": no automatic replay or queue entry");
                }
            }
            finally
            {
                window.Close();
                type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }

        static void Await(Func<bool> condition, string message)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && clock.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(condition(), message);
        }
    }

    private sealed class StreamEndFixture : IStreamingProviderDriver
    {
        public const string Marker = "fixture-private-transport-marker";
        public string Mode { get; set; } = "";
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Offline end-of-stream";
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No discovery in this offline fixture.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            switch (Mode)
            {
                case "empty": yield break;
                case "partial":
                    yield return new(ProviderStreamEventKind.ProviderRetryUpdated, Marker,
                        ProviderRetry: new(1, 3, "Earlier retry", DateTimeOffset.UnixEpoch));
                    yield return new(ProviderStreamEventKind.TextDelta, "An unfinished sentence");
                    yield break;
                case "complete":
                    yield return new(ProviderStreamEventKind.Completed, "A finished answer.");
                    yield break;
                case "stop":
                    // Some drivers return an ordinary EOF on cancellation instead of throwing.
                    var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    using (cancellationToken.Register(() => stopped.TrySetResult()))
                        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    yield break;
                default: throw new InvalidOperationException("Unexpected stream invocation.");
            }
        }
    }
}
