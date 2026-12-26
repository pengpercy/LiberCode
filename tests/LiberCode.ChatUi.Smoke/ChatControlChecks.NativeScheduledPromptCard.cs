using System.ComponentModel;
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
        const string otherProject = "fixture-scope-other", otherTask = "fixture-other-project-task";
        const string lateTask = "fixture-late-local-task";
        var root = Directory.CreateTempSubdirectory("libercode-scheduled-prompt-card-");
        try
        {
            var dbPath = Path.Combine(root.FullName, "workspace.db");
            var taskPath = dbPath + ".schedules.db";
            var projectPath = root.CreateSubdirectory("project").FullName;
            var otherPath = root.CreateSubdirectory("other-project").FullName;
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
                writer.WriteSetting("project.location:" + otherProject, otherPath);
                writer.WriteSetting("scheduledTasks.timeZone", TimeZoneInfo.Utc.Id);
                owner = writer.CreateThread("fixture", "Fixture", "Scheduled card history", selection).ThreadId;
                var tasks = ScheduledTaskService.OpenLocal(taskPath, TimeZoneInfo.Utc);
                var exact = tasks.Upsert(Definition(id, prompt));
                _ = tasks.Upsert(Definition("fixture-same-title-decoy", decoy));
                var other = writer.CreateThread(otherProject, "Other fixture", "Other project's thread", selection);
                _ = tasks.Upsert(Definition(otherTask, "Other project body") with
                    { Title = "Other project schedule", ProjectId = otherProject, DestinationThreadId = other.ThreadId });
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
                var page = vm.Settings.ScheduledTasks!;
                // Leave the native settings list on the unrelated project before
                // opening the immutable historical task card in the main window.
                vm.Settings.OpenPage("Scheduled Tasks");
                vm.IsSettingsOpen = true;
                Await(() => GetSettings() is { IsVisible: true } &&
                    page.Rows.Any(row => row.Overview.Task.TaskId == id) &&
                    page.Rows.Any(row => row.Overview.Task.TaskId == otherTask) &&
                    page.ProjectFilters.Any(project => project.Id == otherProject),
                    "real settings initially loaded both projects and their paused definitions");
                var priorSettings = GetSettings()!;
                Select(EnvironmentPicker(priorSettings), item => item is ScheduledScopeChoice { All: true });
                Select(ProjectPicker(priorSettings), item => item is ScheduledProjectChoice { Id: otherProject });
                Require(page.EnvironmentFilter is { All: true } && page.ProjectFilter?.Id == otherProject &&
                    page.Rows.Select(row => row.Overview.Task.TaskId).SequenceEqual([otherTask]),
                    "actual settings ComboBox selection makes the originating task absent");
                priorSettings.Close();
                Await(() => !vm.IsSettingsOpen && GetSettings() is null,
                    "the real settings window closes and retains its scope filters");
                // The selected Settings page is still the same page. Insert a
                // new, paused sibling after its last list snapshot; opening the
                // historical card must refresh the actual visible list, not
                // rely on navigation firing a page-change notification.
                _ = reopenedTasks.Upsert(reopenedTasks.List().Single(task => task.TaskId == id) with
                {
                    TaskId = lateTask, Title = "Fresh local schedule", Prompt = "A newly saved paused sibling",
                    LastRunAt = null, LastThreadId = null, LastRunStatus = null
                });
                var allBeforeReveal = reopenedTasks.List().OrderBy(task => task.TaskId).ToArray();
                var overview = (IReadOnlyList<ScheduledTaskOverview>)typeof(ScheduledTasksPageViewModel)
                    .GetField("_overview", hidden)!.GetValue(page)!;
                Require(overview.All(row => row.Task.TaskId != lateTask) &&
                    allBeforeReveal.Any(task => task.TaskId == lateTask),
                    "independent local database changed after the retained settings list snapshot");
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

                var originalTurn = vm.ActiveTurns.Single(turn => turn.ScheduledPrompt?.TaskId == id);
                Require(page.ProjectFilter?.Id == otherProject &&
                    page.Rows.Select(row => row.Overview.Task.TaskId).SequenceEqual([otherTask]),
                    "unrelated scope is still retained immediately before the physical card click");
                Console.WriteLine("native scheduled card scope preflight: real retained unrelated project filter, exact persisted history and other task");
                var open = Find<Button>("OpenScheduledPromptTask");
                open.BringIntoView(); Pump(40); Click(window, open);
                Await(() => vm.IsSettingsOpen && vm.Settings.SelectedPage?.IsScheduledTasksSection == true &&
                    page.EditorOpen, "the card opens the exact task in the real native Settings editor");
                var settings = GetSettings();
                var baseline = (ScheduledDefinitionEditBaseline?)typeof(ScheduledTasksPageViewModel)
                    .GetField("_baseline", hidden)!.GetValue(page);
                Require(settings?.IsVisible == true && baseline?.Definition.TaskId == id && page.Prompt == prompt &&
                    driver.Calls == 1 && reopenedTasks.List().Single(task => task.TaskId == id).LastRunStatus == "completed",
                    "reveal uses the exact durable ID despite a same-title decoy and never executes another schedule");
                // The otherwise valid card still must not replace an existing
                // editor. Invoke the same handler's guarded route with the owner
                // still active, while its physical modal prevents another click.
                page.TaskName = "Unsaved local editor text";
                var duplicate = InvokeHistoricalCard(originalTurn);
                Await(() => duplicate.IsCompleted, "duplicate card callback while editor is open settles");
                Require(duplicate.IsCompletedSuccessfully && page.EditorOpen &&
                    page.TaskName == "Unsaved local editor text" &&
                    ReferenceEquals(baseline, typeof(ScheduledTasksPageViewModel).GetField("_baseline", hidden)!.GetValue(page)),
                    "an unsaved exact editor is not replaced by a duplicate history callback");

                var overlay = settings!.FindControl<Grid>("ScheduledEditorOverlay")!;
                var cancel = overlay.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, page.CancelCommand) && button.Content is string);
                cancel.BringIntoView(); Pump(50); Click(settings, cancel);
                Await(() => !page.EditorOpen, "physical Cancel closes the native task editor");
                var revealedView = ScheduledView(settings);
                Require(page.EnvironmentFilter is { All: false, Host: null } &&
                    page.ProjectFilter is { Id.Length: 0 } &&
                    EnvironmentPicker(settings).SelectedItem is ScheduledScopeChoice { All: false, Host: null } &&
                    ProjectPicker(settings).SelectedItem is ScheduledProjectChoice { Id.Length: 0 } &&
                    page.Rows.Any(row => row.Overview.Task.TaskId == id) &&
                    revealedView.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        text.IsEffectivelyVisible && text.DataContext is ScheduledSettingsRow row && row.Overview.Task.TaskId == id),
                    "native scheduled card scope red: Cancel must reveal the exact originating task under its owning local environment rather than the retained unrelated project");
                Await(() => page.Rows.Any(row => row.Overview.Task.TaskId == lateTask) &&
                    revealedView.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        text.IsEffectivelyVisible && text.DataContext is ScheduledSettingsRow row && row.Overview.Task.TaskId == lateTask),
                    "card reveal refreshes the actual stale Settings list even when the page was retained");
                Select(EnvironmentPicker(settings), item => item is ScheduledScopeChoice { All: true });
                Select(ProjectPicker(settings), item => item is ScheduledProjectChoice { Id: otherProject });
                Require(!page.EditorOpen && page.EnvironmentFilter is { All: true } &&
                    page.Rows.Select(row => row.Overview.Task.TaskId).SequenceEqual([otherTask]) &&
                    driver.Calls == 1 && reopenedTasks.List().OrderBy(task => task.TaskId).SequenceEqual(allBeforeReveal),
                    "changing the actual list scope never reopens a task, persists draft edits, or dispatches");
                settings.Close(); Await(() => !vm.IsSettingsOpen, "settings closes after scope change");
                var ordinaryId = reopened.ListThreads().Single(thread => thread.Title == "Ordinary same-text prompt").ThreadId;
                // Let a real second card click reach the exact editor-open
                // notification, then synchronously retire that conversation
                // before the settings handoff can complete.
                var retiredAtOpen = false;
                PropertyChangedEventHandler retireOnOpen = (_, args) =>
                {
                    if (retiredAtOpen || args.PropertyName != nameof(ScheduledTasksPageViewModel.EditorOpen) || !page.EditorOpen)
                        return;
                    retiredAtOpen = true;
                    vm.ActiveThread = reopened.GetThread(ordinaryId);
                };
                page.PropertyChanged += retireOnOpen;
                try
                {
                    var again = Find<Button>("OpenScheduledPromptTask");
                    again.BringIntoView(); Pump(40); Click(window, again);
                    Await(() => retiredAtOpen && vm.ActiveThread?.ThreadId == ordinaryId &&
                        !vm.IsSettingsOpen && GetSettings() is null && !page.EditorOpen,
                        "reentrant source retirement at actual card editor opening cannot reopen Settings");
                }
                finally { page.PropertyChanged -= retireOnOpen; }
                Require(page.ProjectFilter?.Id == otherProject && page.EnvironmentFilter is { All: true },
                    "retired exact editor was closed without revealing stale filters");

                // Exercise both the parent publication and its nested filter
                // callback on real card visits. The interrupted publication
                // may already have committed; no later old filter publication
                // can change the prior project or rows.
                RetireDuringFilter(nameof(ScheduledTasksPageViewModel.EnvironmentFilters), environmentAlreadyChanged: false);
                RetireDuringFilter(nameof(ScheduledTasksPageViewModel.ProjectFilters), environmentAlreadyChanged: true);
                Await(() => vm.ActiveThread?.ThreadId == ordinaryId &&
                    HasBody() && !timeline.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "ScheduledPromptDisclosure" && b.IsEffectivelyVisible),
                    "ordinary identical prompt text is never classified as a scheduled card");
                var retired = InvokeHistoricalCard(originalTurn);
                Await(() => retired.IsCompleted, "retired source callback settles after switching conversation");
                Require(retired.IsCompletedSuccessfully && !vm.IsSettingsOpen && !page.EditorOpen &&
                    page.ProjectFilter?.Id == otherProject && driver.Calls == 1 &&
                    reopenedTasks.List().OrderBy(task => task.TaskId).SequenceEqual(allBeforeReveal),
                    "retired history cannot reveal a scope or edit a task in a different visit");
                Console.WriteLine("native scheduled card scope accepted: local scope, fresh list, physical Cancel and filters, unsaved editor and reentrant retirement unchanged");

                void RetireDuringFilter(string propertyName, bool environmentAlreadyChanged)
                {
                    vm.ActiveThread = reopened.GetThread(owner);
                    Await(() => vm.ActiveThread?.ThreadId == owner && !vm.IsSettingsOpen && !page.EditorOpen &&
                        timeline.GetVisualDescendants().OfType<Button>().Any(button =>
                            button.Name == "OpenScheduledPromptTask" && button.IsEffectivelyVisible),
                        "actual history card returns for filter-publication retirement");
                    Require(page.EnvironmentFilter is { All: true } && page.ProjectFilter?.Id == otherProject &&
                        page.Rows.Select(row => row.Overview.Task.TaskId).SequenceEqual([otherTask]),
                        "historical card starts with the retained incompatible scope");
                    var beforeEnvironment = page.EnvironmentFilter;
                    var beforeProject = page.ProjectFilter;
                    var beforeRows = page.Rows;
                    var retiredAtFilter = false;
                    PropertyChangedEventHandler retire = (_, args) =>
                    {
                        if (retiredAtFilter || args.PropertyName != propertyName || !page.EditorOpen ||
                            vm.ActiveThread?.ThreadId != owner) return;
                        retiredAtFilter = true;
                        vm.ActiveThread = reopened.GetThread(ordinaryId);
                    };
                    page.PropertyChanged += retire;
                    try
                    {
                        var card = Find<Button>("OpenScheduledPromptTask");
                        card.BringIntoView(); Pump(40); Click(window, card);
                        Await(() => retiredAtFilter && vm.ActiveThread?.ThreadId == ordinaryId &&
                            !vm.IsSettingsOpen && GetSettings() is null && !page.EditorOpen,
                            "actual filter publication retires the exact card editor before Settings opens");
                    }
                    finally { page.PropertyChanged -= retire; }
                    Require((environmentAlreadyChanged
                            ? page.EnvironmentFilter is { All: false, Host: null }
                            : ReferenceEquals(page.EnvironmentFilter, beforeEnvironment)) &&
                        ReferenceEquals(page.ProjectFilter, beforeProject) && ReferenceEquals(page.Rows, beforeRows),
                        "retired filter publication must not continue to change the prior project or rows");
                    Console.WriteLine("native scheduled card filter retirement accepted: " + propertyName);
                }

                SettingsWindow? GetSettings() =>
                    typeof(MainWindow).GetField("_settingsWindow", hidden)!.GetValue(window) as SettingsWindow;
                static ScheduledTasksSettingsView ScheduledView(SettingsWindow settings) =>
                    settings.GetVisualDescendants().OfType<ScheduledTasksSettingsView>().Single(view => view.IsEffectivelyVisible);
                static ComboBox EnvironmentPicker(SettingsWindow settings) =>
                    ScheduledView(settings).FindControl<ComboBox>("ScheduledEnvironmentFilter")!;
                ComboBox ProjectPicker(SettingsWindow settings) =>
                    ScheduledView(settings).GetVisualDescendants().OfType<ComboBox>().Single(combo =>
                        combo.IsEffectivelyVisible && combo.Items.OfType<ScheduledProjectChoice>().Any(project => project.Id == otherProject));
                Task InvokeHistoricalCard(ChatTurnViewModel turn) =>
                    (Task)typeof(MainWindowViewModel).GetMethod("OpenScheduledPromptTaskAsync", hidden)!.Invoke(vm, [turn])!;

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
