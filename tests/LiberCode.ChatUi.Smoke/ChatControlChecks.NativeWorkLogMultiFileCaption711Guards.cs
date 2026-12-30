using System.ComponentModel;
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
    // Separate exact native display guards. All files are inert stored
    // label strings; no file reference, patch, copy, provider or path action.
    internal static void NativeWorkLogMultiFileCaption711Guards()
    {
        Require(OperatingSystem.IsLinux(), "Linux Headless native work-log display guard only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "frozen-worklog-711-guards";
        const string draft = "Unchanged ordinary local guard draft";
        const string sentinel = "unchanged local guard clipboard";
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
            var thread = store.CreateThread(project, "Fixture", "Bounded caption guard rows", Selection);
            var thought = new TurnActivityItem("guard-thought", ActivityKind.Reasoning, "Thought",
                "Already stored ordinary thought.", Time, Lifecycle: TurnActivityLifecycle.Completed);
            var two = Edit("two", "src/x.ts", ["src/x.ts", "src/y.ts"], "src/x.ts\nsrc/y.ts");
            var duplicate = Edit("duplicate", "src/dup.ts", ["src/dup.ts", "src/other.ts", "src/dup.ts"]);
            var titleConflict = Edit("title-conflict", "Existing ordinary edit caption", ["src/m.ts", "src/n.ts"]);
            var traversal = Edit("traversal", "src/traverse.ts", ["src/traverse.ts", "../literal.ts"]);
            var many = Enumerable.Range(0, 17).Select(index => $"src/bounded-{index}.ts").ToArray();
            var oversized = Edit("oversized", many[0], many);
            var single = Edit("single", "src/single.ts", ["src/single.ts"]);
            var absolute = Edit("absolute", "src/absolute.ts", ["src/absolute.ts", "/synthetic/never-open.ts"]);
            var failed = Edit("failed", "src/failed.ts", ["src/failed.ts", "src/failed-peer.ts"], lifecycle: TurnActivityLifecycle.Failed);
            var incomplete = Edit("incomplete", "src/running.ts", ["src/running.ts", "src/running-peer.ts"], lifecycle: TurnActivityLifecycle.Running);
            var diffCount = Edit("diff-count", "src/diff.ts", ["src/diff.ts", "src/diff-peer.ts"], added: 1);
            var bodyConflict = Edit("detail-conflict", "src/detail.ts", ["src/detail.ts", "src/detail-peer.ts"], "Existing separate inert explanation.");
            var duplicateIdA = Edit("ambiguous-id", "src/ambiguous-a.ts", ["src/ambiguous-a.ts", "src/ambiguous-b.ts"]);
            var duplicateIdB = Edit("ambiguous-id", "src/ambiguous-c.ts", ["src/ambiguous-c.ts", "src/ambiguous-d.ts"]);
            var output = Edit("output-conflict", "src/output.ts", ["src/output.ts", "src/output-peer.ts"],
                output: "Existing inert recorded output.");
            TurnActivityItem[] groupA = [thought, two, duplicate, titleConflict, traversal, oversized, single];
            TurnActivityItem[] groupB = [thought, absolute, failed, incomplete, diffCount, bodyConflict, duplicateIdA, duplicateIdB, output];
            var a = store.AppendTurn(thread.ThreadId, "First settled guard prompt", "First settled answer", Selection,
                activities: groupA, execution: new(Selection, null, null, Status: ThreadStatus.Completed), workLog: MakeWork(0));
            var b = store.AppendTurn(thread.ThreadId, "Second settled guard prompt", "Second settled answer", Selection,
                activities: groupB, execution: new(Selection, null, null, Status: ThreadStatus.Completed), workLog: MakeWork(0));
            store.WriteComposerDraft(thread.ThreadId, draft);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var source = Exact(observer.GetThread(thread.ThreadId) ?? throw new InvalidOperationException("Missing current durable guard fixture."));
            var savedDraft = observer.ReadComposerDraftWriteGuard(thread.ThreadId);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = vm.Threads.Single(item => item.ThreadId == thread.ThreadId);
            var modelA = vm.ActiveTurns.Single(model => model.Record.TurnId == a.TurnId);
            var modelB = vm.ActiveTurns.Single(model => model.Record.TurnId == b.TurnId);
            var viewA = new TurnWorkLogView { DataContext = modelA };
            var viewB = new TurnWorkLogView { DataContext = modelB };
            // Isolated existing native projection-only lifecycle guard; it
            // never changes the real stored canonical guard turns above.
            var lifeRecord = a with { TurnId = "synthetic-caption-lifecycle", Activities = [thought, two] };
            var life = new ChatTurnViewModel(lifeRecord);
            var lifeView = new TurnWorkLogView { DataContext = life };
            var host = new StackPanel { Spacing = 15, Children = { viewA, viewB, lifeView } };
            var window = new Window { Width = 960, Height = 830, Content = new ScrollViewer { Content = host }, DataContext = vm };
            window.Show(); window.Activate();
            try
            {
                Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                    Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                    "inert fixture disables application update routes");
                Pump(160);
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native clipboard.");
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                Require(Owns() && Durable() && NoCopy(), "exact local current persisted guard turn owners");
                var groupOwnerA = OpenGroup(viewA, modelA, groupA);
                foreach (var item in groupA.Skip(1))
                {
                    var step = WaitStep(viewA, item.Title);
                    var expected = ReferenceEquals(item, two) ? "src/x.ts +1 more" : item.Title;
                    Require(RowMatches(step, item, expected), "exact bounded/duplicate/conflict/traversal/oversized/single native caption " + item.Id);
                }
                var positive = WaitStep(viewA, two.Title);
                var positiveRow = (TurnActivityViewModel)positive.DataContext!;
                Press(positive, "physical grouped two-label positive expands existing inert labels");
                WaitFor(() => positiveRow.IsExpanded && Labels(viewA, two.ChangedFiles!).SequenceEqual(two.ChangedFiles!),
                    "actual authentic joined-detail source expands the same two stored inert destination labels");
                var expandedPositive = WaitStep(viewA, two.Title);
                Require(ReferenceEquals(expandedPositive.DataContext, positiveRow) &&
                    positiveRow.Item.Detail == two.Detail && Caption(expandedPositive) == "src/x.ts +1 more" &&
                    Passive(positiveRow) && Owns() && Durable() && NoCopy(),
                    "two-label suffix does not change source, physical inert expanded labels or file authority");
                Press(WaitStep(viewA, two.Title), "physical fold positive guard row");
                WaitFor(() => !positiveRow.IsExpanded && Labels(viewA, two.ChangedFiles!).Length == 0,
                    "physical two-label guard fold retires literal labels");
                CloseGroup(viewA, groupOwnerA);

                var groupOwnerB = OpenGroup(viewB, modelB, groupB);
                foreach (var item in groupB.Skip(1))
                {
                    var step = WaitStep(viewB, item.Title);
                    Require(RowMatches(step, item, item.Title), "exact absolute/failed/incomplete/diff/detail/ambiguous-ID/output native caption remains unchanged " + item.Title);
                }
                Require(Owns() && Durable() && NoCopy(), "all actual grouped negative captions preserve original source and clipboard");
                CloseGroup(viewB, groupOwnerB);
                Console.WriteLine("Native work-log multi-file caption guards: exact two-label grouped positive and bounded duplicate/conflict/invalid/oversized/lifecycle/ambiguous-source negatives remain inert.");

                var lifeGroup = OpenGroup(lifeView, life, [thought, two]);
                var lifeStep = WaitStep(lifeView, two.Title);
                var lifeRow = (TurnActivityViewModel)lifeStep.DataContext!;
                Require(Caption(lifeStep) == "src/x.ts +1 more" && Passive(lifeRow), "exact independent settled lifecycle source starts admitted");
                var sameSourceNotices = 0;
                void ObserveSameSource(object? sender, PropertyChangedEventArgs change)
                {
                    if (change.PropertyName is nameof(TurnActivityViewModel.RowLabel) or nameof(TurnActivityViewModel.RowCaption))
                        sameSourceNotices++;
                }
                lifeRow.PropertyChanged += ObserveSameSource;
                try { Complete(life.Record); }
                finally { lifeRow.PropertyChanged -= ObserveSameSource; }
                Require(sameSourceNotices == 0 && ReferenceEquals(lifeGroup, Group(lifeView)?.DataContext) &&
                    ReferenceEquals(WaitStep(lifeView, two.Title).DataContext, lifeRow) &&
                    Caption(WaitStep(lifeView, two.Title)) == "src/x.ts +1 more",
                    "same exact settled record rebuild does not churn caption notifications or native group/row identity");
                var changed = Edit(two.Id, "src/new.ts", ["src/new.ts", "src/new-peer.ts", "src/new-third.ts"]);
                var observedReplacement = false;
                void ObserveReplacement(object? sender, PropertyChangedEventArgs change)
                {
                    if (change.PropertyName != nameof(TurnActivityViewModel.Item) || !ReferenceEquals(lifeRow.Item, changed)) return;
                    observedReplacement = true;
                    Require(lifeRow.RowLabel == changed.Title,
                        "same-ID replacement cannot inherit an old grouped caption admission before exact durable source rebuild");
                }
                lifeRow.PropertyChanged += ObserveReplacement;
                try { Complete(lifeRecord with { Activities = [thought, changed] }); }
                finally { lifeRow.PropertyChanged -= ObserveReplacement; }
                WaitFor(() => Step(lifeView, changed.Title) is { } step && ReferenceEquals(step.DataContext, lifeRow) &&
                    Caption(step) == "src/new.ts +2 more", "same native row re-admits new exact stored label source");
                Require(observedReplacement && ReferenceEquals(lifeGroup, Group(lifeView)?.DataContext) &&
                    lifeRow.Item == changed && Passive(lifeRow), "actual same-row replacement preserves exact group and exposes new suffix only after ownership");
                var removed = life.Record with { Activities = [thought] };
                Complete(removed);
                WaitFor(() => life.VisibleActivities.Count == 1 && Step(lifeView, changed.Title) is null &&
                    lifeRow.RowLabel == changed.Title, "removed externally retained former row retires its old grouped caption");
                Require(ReferenceEquals(life.Record, removed) && lifeRow.Item == changed && OwnedNoFile(),
                    "detached old row retains only original source title and no file authority");
                var inherited = lifeRecord with { Activities = [thought, changed], IsInherited = true };
                Complete(inherited);
                var inheritedStep = WaitStep(lifeView, changed.Title);
                Require(Caption(inheritedStep) == changed.Title && AutomationProperties.GetName(inheritedStep) == changed.Title &&
                    !ReferenceEquals(inheritedStep.DataContext, lifeRow) && Durable() && NoCopy(),
                    "actual inherited display and fresh source identity retain ordinary existing caption");
                Complete(lifeRecord with { Activities = [thought, changed], IsInherited = false });
                WaitFor(() => Step(lifeView, changed.Title) is { } step && Caption(step) == "src/new.ts +2 more",
                    "fresh exact ordinary grouped owner re-admits after inherited control");
                var reentryRow = (TurnActivityViewModel)WaitStep(lifeView, changed.Title).DataContext!;
                var reentryItem = Edit(changed.Id, "src/reentry.ts", ["src/reentry.ts", "src/reentry-peer.ts"]);
                var newer = lifeRecord with { Activities = [thought] };
                var reentered = false;
                void RetireFromCaption(object? sender, PropertyChangedEventArgs change)
                {
                    if (reentered || change.PropertyName != nameof(TurnActivityViewModel.RowLabel) ||
                        !ReferenceEquals(reentryRow.Item, reentryItem) || reentryRow.RowLabel != "src/reentry.ts +1 more") return;
                    reentered = true;
                    // Synchronous synthetic presentation replacement only:
                    // no real thread or SQLite/provider source is touched.
                    Complete(newer);
                }
                reentryRow.PropertyChanged += RetireFromCaption;
                try { Complete(lifeRecord with { Activities = [thought, reentryItem] }); }
                finally { reentryRow.PropertyChanged -= RetireFromCaption; }
                WaitFor(() => reentered && ReferenceEquals(life.Record, newer) && life.VisibleActivities.Count == 1 &&
                    Step(lifeView, reentryItem.Title) is null && reentryRow.RowLabel == reentryItem.Title,
                    "newer synchronous caption observer retires exact stale group/source admission and actual former row");
                Require(OwnedNoFile() && Durable() && NoCopy(), "reentrant synthetic presentation never changes durable local guard state");
                Console.WriteLine("Native work-log multi-file caption ownership guards: same-source no churn, same-ID revalidation, removed/inherited source and synchronous caption retirement preserve current owner and durable local state.");

                void Complete(ChatTurnRecord replacement) =>
                    typeof(ChatTurnViewModel).GetMethod("Complete", hidden)!.Invoke(life, [replacement]);
                bool Owns() => window.IsActive && ReferenceEquals(window.DataContext, vm) &&
                    ReferenceEquals(vm.ActiveThread, vm.Threads.Single(item => item.ThreadId == thread.ThreadId)) &&
                    ReferenceEquals(vm.ActiveTurns.Single(model => model.Record.TurnId == a.TurnId), modelA) &&
                    ReferenceEquals(vm.ActiveTurns.Single(model => model.Record.TurnId == b.TurnId), modelB) &&
                    ReferenceEquals(viewA.DataContext, modelA) && ReferenceEquals(viewB.DataContext, modelB) &&
                    vm.Providers.Count == 0 && vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0 && OwnedNoFile();
                bool NoCopy() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel;
                bool OwnedNoFile() => !window.GetVisualDescendants().OfType<InlineFileChip>().Any(chip => chip.IsEffectivelyVisible) &&
                    !window.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible && button.Name == "AwaitRecordedEditButton");
                bool Passive(TurnActivityViewModel row) => row.File is null && !row.HasFile && !row.HasRecordedEdit &&
                    !row.HasTruncatedRecordedEdit && !row.CanAwaitRecordedEdit && !row.CanReviewRecordedEdit && OwnedNoFile();
                bool RowMatches(Button step, TurnActivityItem item, string expected) =>
                    step.DataContext is TurnActivityViewModel row && row.Item.Id == item.Id && row.Item.Title == item.Title &&
                    row.Item.ChangedFiles?.SequenceEqual(item.ChangedFiles!) == true && row.Item.Detail == item.Detail &&
                    row.Item.Lifecycle == item.Lifecycle && row.Item.CommandOutput == item.CommandOutput &&
                    row.Item.AddedLines == item.AddedLines && row.HasDiff == item.AddedLines.HasValue &&
                    row.RowLabel == expected && Caption(step) == expected &&
                    AutomationProperties.GetName(step) == expected && !row.IsExpanded && Passive(row);
                TurnActivityGroupViewModel OpenGroup(TurnWorkLogView view, ChatTurnViewModel model, TurnActivityItem[] items)
                {
                    var heading = view.FindControl<Button>("TurnWorkHeader")!;
                    if (!model.ShowWorkDetails) Press(heading, "physical actual stored guard work header");
                    WaitFor(() => model.ShowWorkDetails && Group(view) is not null, "actual stored guard group header is mounted");
                    var header = Group(view)!;
                    var group = (TurnActivityGroupViewModel)header.DataContext!;
                    Require(group.Entries.Select(row => row.Item.Title).SequenceEqual(items.Select(item => item.Title)) &&
                        Caption(header) == group.Label && AutomationProperties.GetName(header) == group.Label,
                        "exact grouped original row order and unchanged group summary");
                    if (!group.IsExpanded) Press(header, "physical exact grouped guard disclosure");
                    WaitFor(() => group.IsExpanded && items.Where(item => item.Kind == ActivityKind.FileEdit).All(item => Step(view, item.Title) is not null),
                        "actual grouped guard fixture mounts every exact passive edit row");
                    return group;
                }
                void CloseGroup(TurnWorkLogView view, TurnActivityGroupViewModel group)
                {
                    var header = Group(view)!;
                    Require(ReferenceEquals(header.DataContext, group), "same actual guard group owns close");
                    Press(header, "physical exact group guard close");
                    WaitFor(() => !group.IsExpanded, "same exact guard group closes");
                }
                static Button? Group(TurnWorkLogView view) => view.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader"));
                static Button? Step(TurnWorkLogView view, string title) => view.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("workStep") &&
                        button.DataContext is TurnActivityViewModel row && row.Item.Title == title);
                Button WaitStep(TurnWorkLogView view, string title)
                {
                    Button? found = null;
                    WaitFor(() => (found = Step(view, title)) is not null && Caption(found) is not null,
                        "actual mounted exact native edit step " + title);
                    return found!;
                }
                static string? Caption(Button button) => button.GetVisualDescendants().OfType<WorkCaption>()
                    .SingleOrDefault(text => text.IsEffectivelyVisible)?.Caption.Text;
                static string[] Labels(TurnWorkLogView view, IReadOnlyList<string> paths) =>
                    view.GetVisualDescendants().OfType<FindTextBlock>().Where(text =>
                        text.IsEffectivelyVisible && text.Bounds.Height > 0 && text.DataContext is string value &&
                        paths.Contains(value, StringComparer.Ordinal)).Select(text => text.Text ?? "").ToArray();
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
        static TurnActivityItem Edit(string id, string title, string[] paths, string detail = "",
            TurnActivityLifecycle lifecycle = TurnActivityLifecycle.Completed, int? added = null, string? output = null) =>
            new(id, ActivityKind.FileEdit, title, detail, Time, AddedLines: added, CommandOutput: output,
                ChangedFiles: paths, Lifecycle: lifecycle);
        static string Exact(ThreadRecord thread) => JsonSerializer.Serialize(thread, LiberCodeJsonContext.Default.ThreadRecord);
    }
}
