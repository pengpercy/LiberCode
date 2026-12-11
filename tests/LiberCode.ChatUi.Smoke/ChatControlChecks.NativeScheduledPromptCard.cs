using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Automation;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Product selector contract: buttons Named ScheduledPromptDisclosure,
    // OpenScheduledPromptTask, CopyScheduledPrompt in the scheduled bubble.
    internal static void NativeScheduledPromptCard()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string title = "Nightly triage", id = "fixture-scheduled-original";
        const string prompt = "Label every new issue and close duplicates.";
        const string decoy = "Different task body, same name.";
        var root = Directory.CreateTempSubdirectory("libercode-scheduled-prompt-card-");
        try
        {
            var dbPath = Path.Combine(root.FullName, "workspace.db");
            var taskPath = dbPath + ".schedules.db";
            var projectPath = root.CreateSubdirectory("project").FullName;
            var home = root.CreateSubdirectory("inert-provider-home").FullName;
            var selection = new ModelSelection("scheduled-card-fixture", ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Inert scheduled fixture", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: home));
            var driver = new ScheduledCardInertProvider();
            string owner;
            using (var writer = new SqliteOrchestrationEngine(dbPath))
            {
                writer.WriteSetting("project.location:fixture", projectPath);
                writer.WriteSetting("scheduledTasks.timeZone", TimeZoneInfo.Utc.Id);
                owner = writer.CreateThread("fixture", "Fixture", "Scheduled card history", selection).ThreadId;
                var tasks = ScheduledTaskService.OpenLocal(taskPath, TimeZoneInfo.Utc);
                var exact = tasks.Upsert(Definition(id, prompt));
                _ = tasks.Upsert(Definition("fixture-same-title-decoy", decoy));
                // Disabled definitions cannot fire through polling. The fixture explicitly
                // admits only its one inert manual run via the production launch entry.
                var seed = Bind(writer, owner);
                using var lease = ScheduledWorkerLease.TryAcquire(dbPath, ScheduledWorkerRole.Foreground)
                    ?? throw new InvalidOperationException("Could not acquire disposable foreground scheduler lease.");
                var leaseField = typeof(MainWindowViewModel).GetField("_scheduleForegroundLease", hidden)!;
                leaseField.SetValue(seed, lease);
                try
                {
                    var run = (Task<string?>)typeof(MainWindowViewModel).GetMethod("RunLocalScheduledTaskAsync", hidden)!
                        .Invoke(seed, [exact.TaskId, null, exact, null, null, null])!;
                    Await(() => run.IsCompleted, "the actual admitted local scheduler finished on its inert transport");
                    Require(run.IsCompletedSuccessfully && run.Result is null,
                        "the manual fixture task is admitted: " + (run.IsCompletedSuccessfully ? run.Result : run.Exception?.GetBaseException().Message));
                    Require(driver.Calls == 1 && tasks.List().Single(task => task.TaskId == id).LastRunStatus == "completed",
                        "the real schedule DB records the run against the exact task and no second run");
                    Require(writer.GetThread(owner)!.Turns.Single().UserMessage == prompt,
                        "the real scheduled launch and common settlement write the exact original prompt");
                    // Same exact text with distinct ordinary provenance must not be
                    // mistaken for an automation. A direct write is only this counterexample.
                    var ordinary = writer.CreateThread("fixture", "Fixture", "Ordinary same-text prompt", selection);
                    writer.AppendTurn(ordinary.ThreadId, prompt, "Not scheduled.", selection);
                }
                finally
                {
                    leaseField.SetValue(seed, null);
                    CloseModel(seed);
                }

                ScheduledTaskRecord Definition(string taskId, string body) => new(taskId, title, body,
                    ScheduleTriggerKind.Interval, Enabled: false, IntervalMs: 3_600_000, ProjectId: "fixture",
                    ProviderId: selection.InstanceId, ModelId: selection.ModelId, ProviderDriver: selection.Driver.ToString(),
                    DestinationThreadId: owner, WorkspaceMode: "project");
            }

            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(dbPath);
            var reopenedTasks = ScheduledTaskService.OpenLocal(taskPath, TimeZoneInfo.Utc);
            Require(reopenedTasks.List().Count(task => task.Title == title) == 2, "the independent reopened schedules DB has both same-name definitions");
            var saved = reopened.GetThread(owner)!.Turns.Single();
            var provenance = saved.Execution?.GetType().GetProperty("ScheduledPrompt")?.GetValue(saved.Execution);
            Require(provenance?.GetType().GetProperty("TaskId")?.GetValue(provenance) as string == id,
                "the exact task identity survives real scheduled settlement and a second workspace SQLite engine");
            var vm = Bind(reopened, owner);
            var window = new MainWindow { Width = 1180, Height = 800, DataContext = vm };
            try
            {
                window.Show(); Pump(240);
                var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                var disclosure = Find<Button>("ScheduledPromptDisclosure");
                bool HasBody() => timeline.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.IsEffectivelyVisible && (text.Text == prompt || text.Inlines is { } inlines && string.Concat(inlines.OfType<Run>().Select(run => run.Text)) == prompt));
                Require(disclosure.IsEffectivelyVisible &&
                    (disclosure.Content is string caption && caption.Contains(title, StringComparison.Ordinal) ||
                        disclosure.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains(title, StringComparison.Ordinal) == true)),
                    "the collapsed automation header is titled from its task");
                Require(!HasBody() && !timeline.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.Name == "OpenScheduledPromptTask" && button.IsEffectivelyVisible),
                    "the original automation prompt and task action begin collapsed");
                disclosure.BringIntoView(); Pump(40); Click(window, disclosure);
                Await(() => timeline.GetVisualDescendants().OfType<Button>().Any(button => button.Name == "OpenScheduledPromptTask" &&
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled), "expanding the real card exposes its task action");
                Require(HasBody(), "expanded card shows the original prompt text");
                var copy = Find<Button>("CopyScheduledPrompt");
                copy.BringIntoView(); Pump(40); Click(window, copy);
                var clipboard = window.Clipboard!.TryGetTextAsync();
                Await(() => clipboard.IsCompletedSuccessfully, "headless clipboard received the explicit copy");
                Require(clipboard.Result == prompt, "Copy returns the exact original, not the folded title");

                var open = Find<Button>("OpenScheduledPromptTask");
                open.BringIntoView(); Pump(40); Click(window, open);
                var page = vm.Settings.ScheduledTasks!;
                Await(() => vm.IsSettingsOpen && vm.Settings.SelectedPage?.IsScheduledTasksSection == true &&
                    page.EditorOpen, "the card opens the exact task in the real native Settings editor");
                var settings = typeof(MainWindow).GetField("_settingsWindow", hidden)!.GetValue(window) as SettingsWindow;
                var baseline = (ScheduledDefinitionEditBaseline?)typeof(ScheduledTasksPageViewModel)
                    .GetField("_baseline", hidden)!.GetValue(page);
                Require(settings?.IsVisible == true && baseline?.Definition.TaskId == id && page.Prompt == prompt &&
                    driver.Calls == 1 && reopenedTasks.List().Single(task => task.TaskId == id).LastRunStatus == "completed",
                    "reveal uses the exact durable ID despite a same-title decoy and never executes another schedule");
                settings!.Close(); Pump(70);
                var ordinaryId = reopened.ListThreads().Single(thread => thread.Title == "Ordinary same-text prompt").ThreadId;
                vm.SelectThreadCommand.Execute(reopened.GetThread(ordinaryId));
                Await(() => vm.ActiveThread?.ThreadId == ordinaryId &&
                    HasBody() && !timeline.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "ScheduledPromptDisclosure" && b.IsEffectivelyVisible),
                    "ordinary identical prompt text is never classified as a scheduled card");

                T Find<T>(string name, bool visible = true) where T : Control =>
                    timeline.GetVisualDescendants().OfType<T>().Single(c => c.Name == name && (!visible || c.IsEffectivelyVisible));
            }
            finally { window.Close(); CloseModel(vm); }

            MainWindowViewModel Bind(SqliteOrchestrationEngine persistence, string target)
            {
                var vm = new MainWindowViewModel(persistence);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
                var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
                ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                    .GetField("_drivers", hidden)!.GetValue(router)!)[selection.Driver] = driver;
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
                vm.ActiveThread = null;
                vm.ActiveThread = persistence.GetThread(target);
                return vm;
            }
        }
        finally { root.Delete(recursive: true); }

        static void CloseModel(MainWindowViewModel vm) =>
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        static void Await(Func<bool> condition, string description)
        {
            for (var spins = 0; spins < 300 && !condition(); spins++) Pump(20);
            Require(condition(), description);
        }
    }

    private sealed class ScheduledCardInertProvider : IStreamingProviderDriver
    {
        private int _calls;
        internal int Calls => Volatile.Read(ref _calls);
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Inert scheduled fixture";
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Fixture must never probe a real provider.");
        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            cancellationToken.ThrowIfCancellationRequested();
            yield return new(ProviderStreamEventKind.TextDelta, "inert local result");
            await Task.Yield();
            yield return new(ProviderStreamEventKind.Completed, "");
        }
    }
}
