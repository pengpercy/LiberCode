using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen thread-feed-scroll-position.test.ts:22 (first vs follow-up).
    // Actual native timeline, real local persisted prior records and direct
    // presentation helper; no provider run, no send or stored new prompt.
    internal static void NativeDirectFollowUpTimelineAnchor()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "direct-followup-anchor-fixture", prompt = "Keep this ordinary direct follow-up at the tail.";
        foreach (var scenario in new[] { "first", "follow-up", "off-tail", "not-started" })
        {
            using var fixture = new TempInspectorFindDirectory();
            var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
            var db = Path.Combine(fixture.Root.FullName, "workspace.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSettings([("project.location:" + project, checkout), ("providers.enableUpdateChecks", "false"),
                ("providers.configured", "[]")]);
            var born = store.CreateThread(project, "Fixture", "Direct prompt anchoring", Selection);
            var count = scenario == "first" ? 0 : 6;
            var started = scenario != "not-started";
            for (var i = 0; i < count; i++)
                store.AppendTurn(born.ThreadId, $"Historical ordinary prompt {i}",
                    string.Join('\n', Enumerable.Repeat("Prior long ordinary response", 24)), Selection,
                    execution: new(Selection, null, null, Started: started));
            store.WriteComposerDraft(born.ThreadId, "Separate unsent draft");
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var durable = observer.GetThread(born.ThreadId)!;
            var baseline = durable.Turns.Select(t => (t.TurnId, t.UserMessage, t.AssistantMarkdown, Started: t.Execution?.Started)).ToArray();
            Require(baseline.Length == count && baseline.All(row => row.Started == started),
                "independent persisted prior root turn count and Started evidence");
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            // Inert, in-memory catalog only. No provider or remote operation.
            var localProvider = new ProviderInstanceInfo(Selection.InstanceId, Selection.Driver, "Local fixture", "", true, true,
                [new(Selection.ModelId, "Fixture model", Selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: Path.Combine(fixture.Root.FullName, "not-a-provider")));
            var remoteProvider = localProvider with { InstanceId = Selection.InstanceId + "-ssh",
                Configuration = new ProviderConfiguration(RemoteHost: "fixture-invalid") };
            var providerCatalog = typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!;
            providerCatalog.SetValue(vm, new[] { localProvider, remoteProvider });
            vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == born.ThreadId);
            var active = vm.ActiveThread!;
            var execution = new TurnExecutionInfo(Selection, null, null, Started: false, UserMessageAt: DateTimeOffset.UtcNow);
            var record = new ChatTurnRecord("live-direct-" + scenario, prompt, "", "Fixture", "Offline", "", Time,
                [], [], Execution: execution);
            var snapshotMethod = typeof(MainWindowViewModel).GetMethod("SnapshotComposer", hidden)!;
            var snapshot = (ComposerSubmission)snapshotMethod.Invoke(vm, [prompt, Selection])!;
            Require(snapshot.ProviderId == Selection.InstanceId && snapshot.RuntimeCeiling == vm.ActiveRuntimeMode &&
                snapshot.InteractionCeiling == InteractionMode.Default,
                "actual existing composer snapshot carries the real ordinary provider and runtime/default-interaction ceilings");
            var prepare = typeof(MainWindowViewModel).GetMethod("PrepareDirectComposerViewportSubmission", hidden);
            var submission = prepare is null ? snapshot :
                (ComposerSubmission)prepare.Invoke(vm, [snapshot, null, true])!;
            var present = typeof(MainWindowViewModel).GetMethod("CreateProviderTimelinePresentation", hidden);
            var receipt = typeof(ChatTurnViewModel).GetProperty("DirectFollowUpAnchor", hidden);
            var owns = typeof(ChatTurnViewModel).GetMethod("OwnsDirectFollowUpAnchor", hidden);
            ChatTurnViewModel Present(ThreadRecord route, ThreadRecord? history, ComposerSubmission draft, ChatTurnRecord row) =>
                present is not null
                    ? (ChatTurnViewModel)present.Invoke(vm, [row, route, history, draft, false])!
                    : new ChatTurnViewModel(row) { IsLive = true };
            var tail = Present(active, durable, submission, record);
            var timeline = new MessagesTimeline { DataContext = vm };
            var window = new Window { Width = 940, Height = 550, Content = timeline };
            var policy = (TimelineFollowPolicy)typeof(MessagesTimeline).GetField("_follow", hidden)!.GetValue(timeline)!;
            try
            {
                window.Show(); window.Activate();
                var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
                var list = timeline.FindControl<ItemsControl>("TurnList")!;
                WaitFor(() => window.IsActive && timeline.IsEffectivelyVisible && policy.ThreadId == born.ThreadId &&
                    scroll.Bounds.Height > 100 && (count == 0 || scroll.ScrollBarMaximum.Y > 100 && AtTail()),
                    "actual ordinary local timeline mounts selected stored route and follows its end");
                Require(typeof(MainWindowViewModel).GetProperty("CurrentProject", hidden)!.GetValue(vm) is ProjectOption { IsRemote: false, IsArchived: false } && vm.ActiveThread?.ThreadId == born.ThreadId &&
                    ReferenceEquals(timeline.DataContext, vm) && vm.ActiveTurns.Count == count &&
                    active.Turns.Count == count && policy.Mode == TimelineFollowMode.FollowingEnd &&
                    policy.AnchorKey is null && SpacerHeight() == 0,
                    "exact local ordinary main route has no existing anchor");
                if (receipt is not null)
                {
                    var shouldHave = count > 0 && started;
                    Require((receipt.GetValue(tail) is not null) == shouldHave,
                        "actual production presentation origin reflects persisted prior Started evidence, not mere visible row count");
                    if (scenario == "follow-up")
                    {
                        Require(owns is not null && owns.Invoke(tail, [active]) is true &&
                            owns.Invoke(tail, [active with { Turns = [record] }]) is false &&
                            owns.Invoke(tail, [active with { ForkedFrom = new ThreadForkOrigin("prior-owner", "prior-turn") }]) is false,
                            "receipt cannot suppress first/latest-turn-only or forked route without exact prior history");
                        var queued = submission with { ComposerQueueId = Guid.NewGuid() };
                        var queuedRow = record with { Execution = execution with { ComposerQueueId = queued.ComposerQueueId } };
                        var fresh = submission with { };
                        typeof(ComposerSubmission).GetProperty("FreshContextRequested", hidden)!.SetValue(fresh, true);
                        var prepared = submission with { };
                        typeof(ComposerSubmission).GetProperty("PreparedAttachments", hidden)!.SetValue(prepared,
                            new[] { new MessageAttachment("fixture.txt", "text/plain", "") });
                        var remoteSelection = Selection with { InstanceId = remoteProvider.InstanceId };
                        var remoteRow = record with { Execution = execution with { Selection = remoteSelection } };
                        var remoteDraft = submission with { ProviderId = remoteProvider.InstanceId };
                        var unregistered = submission with { ProviderId = "other-provider" };
                        var plan = submission with { InteractionCeiling = InteractionMode.Plan };
                        var command = submission with { Text = "/fixture" };
                        var commandRow = record with { UserMessage = command.Text };
                        var special = (ComposerSubmission)prepare!.Invoke(vm, [snapshot, null, false])!;
                        Require(special.Text == submission.Text && special.ProviderId == submission.ProviderId &&
                            special.RuntimeCeiling == submission.RuntimeCeiling &&
                            special.InteractionCeiling == submission.InteractionCeiling &&
                            ReferenceEquals(special.Attachments, submission.Attachments) &&
                            ReferenceEquals(special.Actions, submission.Actions),
                            "false presentation origin keeps the identical ordinary submission fields");
                        var displayOwns = typeof(MainWindowViewModel).GetMethod("OwnsLocalDirectFollowUpTimeline", hidden)!;
                        Require(displayOwns.Invoke(vm, [tail]) is true, "exact local catalog owns the current display receipt");
                        providerCatalog.SetValue(vm, new[] { localProvider, localProvider with { }, remoteProvider });
                        try { Require(displayOwns.Invoke(vm, [tail]) is false,
                            "ambiguous current instance registration cannot own viewport receipt"); }
                        finally { providerCatalog.SetValue(vm, new[] { localProvider, remoteProvider }); }
                        Require(receipt.GetValue(Present(active, durable, queued, queuedRow)) is null &&
                            receipt.GetValue(Present(active, durable, fresh, record)) is null &&
                            receipt.GetValue(Present(active, durable, prepared, record)) is null &&
                            receipt.GetValue(Present(active, durable, remoteDraft, remoteRow)) is null &&
                            receipt.GetValue(Present(active, durable, unregistered, record)) is null &&
                            receipt.GetValue(Present(active, durable, snapshot, record)) is null &&
                            receipt.GetValue(Present(active, durable, special, record)) is null &&
                            receipt.GetValue(Present(active, durable, plan, record)) is null &&
                            receipt.GetValue(Present(active, durable, command, commandRow)) is null &&
                            receipt.GetValue(Present(active with { IsBorrowedWorktree = true }, durable, submission, record)) is null &&
                            receipt.GetValue(Present(active, null, submission, record)) is null &&
                            receipt.GetValue(Present(active, durable with { ThreadId = "other-owner" }, submission, record)) is null &&
                            receipt.GetValue(Present(active with { ForkedFrom = new ThreadForkOrigin("prior-owner", "prior-turn") },
                                durable, submission, record)) is null,
                            "exact creation helper refuses queued, fresh-context, prepared attachments, SSH/unknown registration, borrowed, missing/foreign durable or forked route");
                        Console.WriteLine("Native ordinary follow-up route guard: exact local catalog and prior source, prepared/remote/ambiguous/borrowed/forked/queued/fresh/latest-only routes refuse.");
                        Console.WriteLine("Native ordinary follow-up admission: actual composer runtime snapshot and explicit direct preparation own the presentation; generic snapshot, plan and slash routes refuse.");
                        Console.WriteLine("Native ordinary follow-up special origin: false direct provenance preserves identical submission fields and cannot suppress the anchor.");
                    }
                }

                if (scenario == "off-tail")
                {
                    window.MouseWheel(Center(scroll, window), new Vector(0, 5), default);
                    Pump(470);
                    Require(policy.Mode == TimelineFollowMode.FreeScrolling && !AtTail(),
                        "physical wheel deliberately leaves the existing stored history tail");
                    var reading = VisibleHistoryRows().OrderByDescending(row => row.Coverage).First();
                    vm.ActiveTurns.Add(tail);
                    Pump(650);
                    var retained = VisibleHistoryRows().Where(row => ReferenceEquals(row.Row, reading.Row)).ToArray();
                    Require(policy.Mode == TimelineFollowMode.FreeScrolling && policy.AnchorKey is null && SpacerHeight() == 0 &&
                        retained.Length == 1 && Math.Abs(retained[0].Y - reading.Y) <= 3,
                        "new ordinary follow-up cannot move an explicit physical free-scroll reading position");
                    Require(Unchanged(), "free-scroll contrast neither sends nor changes durable records");
                    Console.WriteLine("Native ordinary follow-up anchor off-tail: actual physical wheel reading position retained and no spacer.");
                    continue;
                }

                if (scenario == "follow-up")
                    Console.WriteLine("Native ordinary follow-up anchor preflight: exact local durable prior Started root and real end-following viewport before projected direct prompt.");
                vm.ActiveTurns.Add(tail);
                Pump(750);
                if (scenario == "follow-up")
                {
                    if (policy.Mode == TimelineFollowMode.AnchoringNewTurn && policy.AnchorKey == record.TurnId &&
                        SpacerHeight() > 0 && PromptY() is >= 0 and < 85)
                    {
                        Console.WriteLine("Native ordinary follow-up anchor old outcome: actual prior Started root nevertheless pushes the next direct prompt to the top with a spacer.");
                        throw new InvalidOperationException("ordinary direct follow-up after prior Started root still anchored to top");
                    }
                    WaitFor(() => policy.Mode == TimelineFollowMode.FollowingEnd && policy.AnchorKey is null &&
                        SpacerHeight() == 0 && AtTail() && PromptY() is > 85,
                        "actual subsequent direct prompt remains near viewport tail without artificial top-anchor spacer");
                    var priorVisit = policy.Visit;
                    typeof(ChatTurnViewModel).GetMethod("SetExecution", hidden)!.Invoke(tail,
                        [execution with { Started = true, Status = ThreadStatus.Running }]);
                    Pump(250);
                    Require(policy.Visit == priorVisit && policy.Mode == TimelineFollowMode.FollowingEnd &&
                        policy.AnchorKey is null && SpacerHeight() == 0 && AtTail() && PromptY() is > 85,
                        "later real model execution transition of this same prompt cannot create a fresh anchor");
                    Require(Unchanged(), "ordinary direct follow-up projection is display-only, no prompt send or store changes");
                    Console.WriteLine("Native ordinary follow-up anchor vector: actual subsequent prompt follows its viewport tail, no artificial spacer, same-row started transition stays at end.");
                }
                else
                {
                    WaitFor(() => policy.Mode == TimelineFollowMode.AnchoringNewTurn && policy.AnchorKey == record.TurnId &&
                        PromptY() is >= 0 and < 85,
                        "first ordinary prompt or history with no prior Started root retains native prompt anchor");
                    Require(Unchanged(), "existing first/never-started anchor has no provider or storage side effects");
                    if (scenario == "first")
                        Console.WriteLine("Native ordinary follow-up anchor first: actual first direct prompt retains the native top anchor.");
                    else
                        Console.WriteLine("Native ordinary follow-up anchor unstarted: history without earlier Started evidence retains native top anchor.");
                }

                bool AtTail() => scroll.ScrollBarMaximum.Y - scroll.Offset.Y <= 14;
                double SpacerHeight() => ((Border?)typeof(MessagesTimeline).GetField("_anchorSpacer", hidden)!.GetValue(timeline))?.Height ?? 0;
                double? PromptY() => timeline.GetVisualDescendants().OfType<Border>().SingleOrDefault(bubble =>
                    bubble.Name == "SearchUserMessage" && bubble.IsEffectivelyVisible && ReferenceEquals(bubble.DataContext, tail))
                    ?.TranslatePoint(default, scroll)?.Y;
                IEnumerable<(ChatTurnViewModel Row, double Y, double Coverage)> VisibleHistoryRows()
                {
                    foreach (var container in list.GetRealizedContainers())
                        if (container.DataContext is ChatTurnViewModel { IsLive: false } row &&
                            container.TranslatePoint(default, scroll) is { Y: var y })
                        {
                            var coverage = Math.Min(y + container.Bounds.Height, scroll.Bounds.Height) - Math.Max(0, y);
                            if (coverage > 0) yield return (row, y, coverage);
                        }
                }
                bool Unchanged() => observer.GetThread(born.ThreadId)!.Turns
                    .Select(t => (t.TurnId, t.UserMessage, t.AssistantMarkdown, Started: t.Execution?.Started)).SequenceEqual(baseline) &&
                    observer.ReadComposerDraft(born.ThreadId) == "Separate unsent draft" &&
                    observer.ReadComposerQueue().Count == 0 && vm.ActiveThread?.ThreadId == born.ThreadId &&
                    ReferenceEquals(vm.ActiveTurns.LastOrDefault(), tail);
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        Console.WriteLine("Native ordinary follow-up anchor accepted: existing first and unstarted anchors retained, proven later ordinary direct prompt follows end, explicit physical free-scroll unchanged.");
    }
}
