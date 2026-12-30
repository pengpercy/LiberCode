using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen threadFeed.test.ts:711 destination labels only. The native
    // activity has no operation/rename-origin DTO or file/diff reference.
    internal static void NativeWorkLogMultiFileCaption711()
    {
        Require(OperatingSystem.IsLinux(), "Linux Headless native work-log display fixture only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "frozen-worklog-711";
        const string draft = "Unchanged ordinary local draft";
        const string sentinel = "unchanged local work-log clipboard";
        const string first = "src/a.ts";
        const string expected = "src/a.ts +2 more";
        const string count = "Changed 3 files";
        var paths = new[] { first, "src/b.ts", "src/renamed.ts" };
        var uiText = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var setLanguage = uiText.GetMethod("SetLanguage", BindingFlags.Public | BindingFlags.Static)!;
        var previous = (string)uiText.GetProperty("LanguagePreference", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        setLanguage.Invoke(null, ["English"]);
        try
        {
            using var fixture = new TempInspectorFindDirectory();
            var root = fixture.Root.CreateSubdirectory("repo").FullName;
            var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root);
            var thread = store.CreateThread(project, "Fixture", "Frozen bounded work labels", Selection);
            var thought = new TurnActivityItem("prior-local-thought", ActivityKind.Reasoning,
                "Thought", "Previously stored ordinary thought.", "2026-06-20T00:00:03.000Z",
                Lifecycle: TurnActivityLifecycle.Completed);
            // Existing live CaptureActivity uses the first retained changed
            // path as Title. These are exactly that stored display shape.
            var edit = new TurnActivityItem("multi-file-change", ActivityKind.FileEdit, first, "",
                "2026-06-20T00:00:04.000Z", ChangedFiles: paths, Lifecycle: TurnActivityLifecycle.Completed);
            var grouped = store.AppendTurn(thread.ThreadId, "Grouped fixture prompt", "Grouped settled reply", Selection,
                activities: [thought, edit], execution: new(Selection, null, null, Status: ThreadStatus.Completed), workLog: MakeWork(0));
            var standalone = store.AppendTurn(thread.ThreadId, "Standalone fixture prompt", "Standalone settled reply", Selection,
                activities: [edit with { Id = "standalone-file-edit" }], execution: new(Selection, null, null, Status: ThreadStatus.Completed),
                workLog: MakeWork(0));
            store.WriteComposerDraft(thread.ThreadId, draft);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var source = Exact(observer.GetThread(thread.ThreadId) ?? throw new InvalidOperationException("Missing current durable fixture."));
            var savedDraft = observer.ReadComposerDraftWriteGuard(thread.ThreadId);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = vm.Threads.Single(item => item.ThreadId == thread.ThreadId);
            var model = vm.ActiveTurns.Single(item => item.Record.TurnId == grouped.TurnId);
            var other = vm.ActiveTurns.Single(item => item.Record.TurnId == standalone.TurnId);
            var log = new TurnWorkLogView { DataContext = model };
            var peerLog = new TurnWorkLogView { DataContext = other };
            var window = new Window { Width = 960, Height = 800, Content = new ScrollViewer
            {
                Content = new StackPanel { Spacing = 18, Children = { log, peerLog } }
            }, DataContext = vm };
            window.Show(); window.Activate();
            try
            {
                Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                    Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                    "inert fixture disables application update routes");
                Pump(160);
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native clipboard.");
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                Require(Owns() && Durable() && !model.IsLive && !other.IsLive &&
                    model.Record.Execution?.Status == ThreadStatus.Completed && other.Record.Execution?.Status == ThreadStatus.Completed &&
                    model.Record.Activities.Count == 2 && other.Record.Activities.Count == 1,
                    "exact current ordinary local persisted settled grouped and standalone owners, no files or provider");
                OpenWork(peerLog, other);
                var standaloneStep = WaitStep(peerLog, "standalone-file-edit");
                var standaloneRow = (TurnActivityViewModel)standaloneStep.DataContext!;
                Require(standaloneRow.RowLabel == count && Caption(standaloneStep) == count &&
                    AutomationProperties.GetName(standaloneStep) == count &&
                    !standaloneRow.IsExpanded && Passive(standaloneRow) && Owns() && Durable() && NoCopy(),
                    "actual standalone completed three-file row preserves its existing count-only label");
                OpenWork(log, model);
                Button? Group() => log.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader") &&
                    button.DataContext is TurnActivityGroupViewModel group && group.Entries.Any(row => row.Item.Id == edit.Id));
                WaitFor(() => Group() is { } group && Caption(group) == count && group.DataContext is TurnActivityGroupViewModel,
                    "actual completed native group displays exact Changed 3 files summary");
                var header = Group()!;
                var owner = (TurnActivityGroupViewModel)header.DataContext!;
                Require(owner.Entries.Select(row => row.Item.Id).SequenceEqual([thought.Id, edit.Id]) &&
                    owner.Label == count && AutomationProperties.GetName(header) == count && !owner.IsExpanded &&
                    !owner.HasLiveHeader && Owns() && Durable(),
                    "actual grouped reasoning and sole edit preserve ordinary source order, group count and closed disclosure");
                Press(header, "physical exact work group disclosure");
                WaitFor(() => owner.IsExpanded && Step(log, edit.Id) is not null,
                    "physical group disclosure mounts its actual completed edit row");
                var step = WaitStep(log, edit.Id);
                var row = (TurnActivityViewModel)step.DataContext!;
                var collapsedCaption = Caption(step);
                Require(ReferenceEquals(row, owner.Entries[1]) && row.Item.Id == edit.Id &&
                    row.Item.Title == first && row.Item.ChangedFiles?.SequenceEqual(paths) == true &&
                    row.RowLabel == collapsedCaption && AutomationProperties.GetName(step) == collapsedCaption &&
                    !row.IsExpanded && Passive(row) && LiteralLabels().Length == 0 && Owns() && Durable() && NoCopy(),
                    "actual exact grouped destination label row and accessibility match its current native display; no body or file route yet");
                Press(step, "physical exact grouped edit row opens its existing inert label list");
                WaitFor(() => row.IsExpanded && LiteralLabels().SequenceEqual(paths),
                    "actual expanded grouped edit shows exactly three already-received destination labels in source order");
                Require(ReferenceEquals(Step(log, edit.Id)?.DataContext, row) && Passive(row) &&
                    Owns() && Durable() && NoCopy() && Caption(Group()!) == count,
                    "actual expanded passive labels and group count remain current with original SQLite and clipboard untouched");
                Press(WaitStep(log, edit.Id), "physical exact grouped edit row closes its inert list");
                WaitFor(() => !row.IsExpanded && LiteralLabels().Length == 0 && Step(log, edit.Id) is not null,
                    "closing actual edit disclosure hides only inert list and retains same row");
                step = WaitStep(log, edit.Id);
                var closedCaption = Caption(step);
                Require(ReferenceEquals(step.DataContext, row) && row.RowLabel == closedCaption &&
                    AutomationProperties.GetName(step) == closedCaption && Caption(Group()!) == count &&
                    Passive(row) && Owns() && Durable() && NoCopy(),
                    "exact remounted grouped row, unchanged group count, independent source and clipboard before target witness");
                Console.WriteLine("Native work-log frozen multi-file caption preflight: actual grouped Changed 3 files, standalone count, physical exact three destination labels and original durable/clipboard/no-file authority intact.");
                if (collapsedCaption == first && closedCaption == first)
                    Console.WriteLine("Native work-log frozen multi-file caption actual mismatch: exact grouped completed edit row shows only src/a.ts instead of src/a.ts +2 more.");
                Require(collapsedCaption == expected && closedCaption == expected,
                    "native frozen multi-file caption red: exact grouped completed edit row should show src/a.ts +2 more while group retains Changed 3 files");
                Console.WriteLine("Native work-log frozen multi-file caption accepted: exact grouped src/a.ts +2 more, unchanged count, expanded three literal destination labels and durable owner.");

                bool Owns() => window.IsActive && ReferenceEquals(window.DataContext, vm) &&
                    ReferenceEquals(vm.ActiveThread, vm.Threads.Single(item => item.ThreadId == thread.ThreadId)) &&
                    ReferenceEquals(vm.ActiveTurns.Single(item => item.Record.TurnId == grouped.TurnId), model) &&
                    ReferenceEquals(vm.ActiveTurns.Single(item => item.Record.TurnId == standalone.TurnId), other) &&
                    ReferenceEquals(log.DataContext, model) && ReferenceEquals(peerLog.DataContext, other) &&
                    log.IsEffectivelyVisible && peerLog.IsEffectivelyVisible &&
                    vm.Providers.Count == 0 && vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0;
                bool NoCopy() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel;
                bool Passive(TurnActivityViewModel activity) => activity.Item.Kind == ActivityKind.FileEdit &&
                    activity.Item.Lifecycle == TurnActivityLifecycle.Completed && activity.File is null &&
                    !activity.HasFile && !activity.HasDiff && !activity.HasRecordedEdit && !activity.CanAwaitRecordedEdit &&
                    activity.DisplayChangedFiles?.SequenceEqual(paths) == true &&
                    !window.GetVisualDescendants().OfType<InlineFileChip>().Any(chip => chip.IsEffectivelyVisible) &&
                    !window.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                        button.Name == "AwaitRecordedEditButton");
                string[] LiteralLabels() => log.GetVisualDescendants().OfType<FindTextBlock>().Where(text =>
                    text.IsEffectivelyVisible && text.Bounds.Height > 0 && text.DataContext is string value &&
                    paths.Contains(value, StringComparer.Ordinal)).Select(text => text.Text ?? "").ToArray();
                void OpenWork(TurnWorkLogView view, ChatTurnViewModel turn)
                {
                    var button = view.FindControl<Button>("TurnWorkHeader")!;
                    if (!turn.ShowWorkDetails) Press(button, "physical actual work header disclosure");
                    WaitFor(() => turn.ShowWorkDetails && turn.IsWorkDisclosureOpen, "actual stored work details are opened");
                }
                Button? Step(TurnWorkLogView view, string id) => view.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("workStep") &&
                        button.DataContext is TurnActivityViewModel activity && activity.Item.Id == id);
                Button WaitStep(TurnWorkLogView view, string id)
                {
                    Button? found = null;
                    WaitFor(() => (found = Step(view, id)) is not null && Caption(found) is not null,
                        "actual mounted native work step " + id);
                    return found!;
                }
                static string? Caption(Button button) => button.GetVisualDescendants().OfType<WorkCaption>()
                    .SingleOrDefault(text => text.IsEffectivelyVisible)?.Caption.Text;
                void Press(Button button, string reason)
                {
                    button.BringIntoView();
                    Point? point = null;
                    WaitFor(() =>
                    {
                        if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
                            button.Bounds.Width <= 0 || button.Bounds.Height <= 0 ||
                            button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window) is not { } at ||
                            window.InputHitTest(at) is not Visual hit ||
                            !(ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit))) return false;
                        point = at; return true;
                    }, reason);
                    window.MouseMove(point!.Value); window.MouseDown(point.Value, MouseButton.Left); window.MouseUp(point.Value, MouseButton.Left);
                    Pump(200);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
            bool Durable() => Directory.GetFileSystemEntries(root).Length == 0 &&
                observer.GetThread(thread.ThreadId) is { } current && Exact(current) == source &&
                observer.ReadComposerDraftWriteGuard(thread.ThreadId) == savedDraft &&
                observer.ReadComposerQueue().Count == 0 && observer.ListThreads().Count == 1 && vm.ComposerText == draft;
        }
        finally { setLanguage.Invoke(null, [previous]); }
        static string Exact(ThreadRecord thread) => JsonSerializer.Serialize(thread, LiberCodeJsonContext.Default.ThreadRecord);
    }
}
