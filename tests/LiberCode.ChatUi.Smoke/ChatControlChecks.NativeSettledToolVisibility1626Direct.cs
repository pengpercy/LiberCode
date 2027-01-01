using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // FINAL-only presentation seam. The separate mounted/SQLite tests prove
    // explicit durable opt-in and local ownership. This direct fixture only
    // exercises exact projection identities after synthetic receipt adoption.
    internal static void NativeSettledToolVisibility1626Direct()
    {
        const string parent = "fixture-parent";
        const string run = "fixture-run";
        var step = new TurnProgressMessage(0, "step", Time);
        var passed = new TurnActivityItem("passed", ActivityKind.Command, "passed", "passed", Time,
            Lifecycle: TurnActivityLifecycle.Completed) { CommandExitCode = 0 };
        var failed = passed with { Id = "failed", Title = "failed", Detail = "failed",
            Lifecycle = TurnActivityLifecycle.Failed, CommandExitCode = 2 };
        var execution = new TurnExecutionInfo(Selection, null, null,
            Status: ThreadStatus.Completed, ApplicationRunId: run);
        var record = new ChatTurnRecord("fixture-turn", "user", "step\n\nfinal", "Fixture", "Offline", "", Time,
            [passed, failed], [], Execution: execution, WorkLog: new(Time, 800, [step], "final"));

        // Default and refused synthetic admission leave the previous policy
        // alone. Turning on the old filter still preserves its exact group.
        var model = new ChatTurnViewModel(record) { HideSuccessfulTools = true, IsWorkExpanded = true };
        Require(model.PresentedWorkRows is [TurnProgressViewModel, TurnActivityGroupViewModel],
            "default OFF retains progress plus failure group");
        var progress = (TurnProgressViewModel)model.PresentedWorkRows[0];
        var group = (TurnActivityGroupViewModel)model.PresentedWorkRows[1];
        group.IsExpanded = true;
        var activities = model.VisibleActivities;
        Require(group.Entries.Count == 1 && ReferenceEquals(group.Entries[0], activities[1]) &&
            progress.Message == step && !model.ShowHiddenSettledToolFailureSummary &&
            model.HiddenSettledToolFailureCount == 0 && model.HiddenSettledToolFailureSummary == "" &&
            model.Record == record && model.AssistantMessage == "final",
            "default and old successful-only policy keep the exact original failure and raw final");
        Require(model.CanAdmitOwnedSettledToolVisibility(parent), "coherent ordinary complete fixture can be admitted");
        model.AdoptOwnedSettledToolVisibility(parent);
        Require(model.HasOwnedSettledToolVisibility(parent) &&
            ReferenceEquals(model.PresentedWorkRows[1], group) &&
            model.HiddenSettledToolFailureCount == 0,
            "accepted ON while expanded must not replace focused details");
        model.IsWorkExpanded = false;
        model.IsWorkExpanded = true;
        Require(ReferenceEquals(model.PresentedWorkRows[1], group) && model.HiddenSettledToolFailureCount == 0,
            "ordinary programmatic closure/reopening never activates pending hide-all");
        model.ApplyOwnedSettledToolVisibilityFromHeader(parent);
        Require(ReferenceEquals(model.PresentedWorkRows[1], group),
            "header callback while expanded does not hide");
        model.IsWorkExpanded = false;
        model.ApplyOwnedSettledToolVisibilityFromHeader("other-parent");
        model.IsWorkExpanded = true;
        Require(ReferenceEquals(model.PresentedWorkRows[1], group),
            "wrong owner cannot activate pending hide");
        model.IsWorkExpanded = false;
        model.ApplyOwnedSettledToolVisibilityFromHeader(parent);
        Require(model.ShowHiddenSettledToolFailureSummary && model.HiddenSettledToolFailureCount == 1 &&
            !string.IsNullOrWhiteSpace(model.HiddenSettledToolFailureSummary),
            "accepted exact closed header exposes passive single failure summary outside fold");
        model.IsWorkExpanded = true;
        Hidden(model, progress, activities);
        model.EnsureWorkExpandedForNavigation("passed");
        Require(model.PresentedWorkRows is [TurnProgressViewModel, TurnActivityViewModel] &&
            ReferenceEquals(model.PresentedWorkRows[0], progress) &&
            ReferenceEquals(model.PresentedWorkRows[1], activities[0]) &&
            model.HiddenSettledToolFailureCount == 1,
            "explicit successful citation reveals exactly its original row, not its failed sibling");
        model.EnsureWorkExpandedForNavigation("failed");
        Require(model.PresentedWorkRows.Count == 2 &&
            ReferenceEquals(model.PresentedWorkRows[1], activities[1]) &&
            !model.ShowHiddenSettledToolFailureSummary && model.HiddenSettledToolFailureCount == 0,
            "explicit failed citation reveals exactly failure; no duplicate hidden-failure count");
        model.IsWorkExpanded = false;
        model.IsWorkExpanded = true;
        Hidden(model, progress, activities);
        model.DisableOwnedSettledToolVisibility();
        Require(!model.HasOwnedSettledToolVisibility(parent) && !model.ShowHiddenSettledToolFailureSummary &&
            ReferenceEquals(model.PresentedWorkRows[0], progress) &&
            ReferenceEquals(model.PresentedWorkRows[1], group) && group.IsExpanded &&
            group.Entries.Count == 1 && ReferenceEquals(group.Entries[0], activities[1]),
            "explicit OFF restores exact existing failure-only group, progress and disclosure state");
        model.HideSuccessfulTools = false;
        Require(ReferenceEquals(model.PresentedWorkRows[1], group) &&
            group.Entries.SequenceEqual(activities) && ReferenceEquals(model.VisibleActivities, activities) &&
            ReferenceEquals(model.Record, record), "old filter OFF restores original activities, identity and source");

        // Initial closed adoption, legacy final-only storage, and exact
        // citation carry-through when explicit OFF restores successful-only.
        var initial = Adopt(record with { AssistantMarkdown = "final" });
        initial.IsWorkExpanded = true;
        var initialProgress = (TurnProgressViewModel)initial.PresentedWorkRows.Single();
        Hidden(initial, initialProgress, initial.VisibleActivities);
        initial.EnsureWorkExpandedForNavigation("passed");
        initial.HideSuccessfulTools = true;
        initial.DisableOwnedSettledToolVisibility();
        Require(initial.PresentedWorkRows is [TurnProgressViewModel, TurnActivityGroupViewModel] &&
            ((TurnActivityGroupViewModel)initial.PresentedWorkRows[1]).Entries.SequenceEqual(initial.VisibleActivities),
            "OFF preserves explicit successful citation reveal under old success-only policy");
        initial.IsWorkExpanded = false;
        initial.IsWorkExpanded = true;
        Require(((TurnActivityGroupViewModel)initial.PresentedWorkRows[1]).Entries.SequenceEqual([initial.VisibleActivities[1]]),
            "closing ordinary disclosure retires transferred citation reveal");

        var twoFailures = Adopt(record with { Activities = [failed, failed with { Id = "second-failed" }] });
        Require(twoFailures.HiddenSettledToolFailureCount == 2 && twoFailures.ShowHiddenSettledToolFailureSummary,
            "two actual failed rows counted individually");
        var onlySuccess = Adopt(record with { Activities = [passed] });
        Require(!onlySuccess.ShowHiddenSettledToolFailureSummary && onlySuccess.HiddenSettledToolFailureCount == 0,
            "successful-only receipt does not fabricate a failure");

        var leftVisit = Adopt(record);
        leftVisit.RetireOwnedSettledToolVisibility();
        Retired(leftVisit, "actual visit retirement seam");
        leftVisit.RetireOwnedSettledToolVisibilityIfChanged(parent, record);
        Require(!leftVisit.HasOwnedSettledToolVisibility(parent),
            "same exact record on revisit cannot revive prior visit proof");
        var ownerChanged = Adopt(record);
        ownerChanged.RetireOwnedSettledToolVisibilityIfChanged("other-parent", record);
        Retired(ownerChanged, "other parent");
        var recordChanged = Adopt(record);
        recordChanged.RetireOwnedSettledToolVisibilityIfChanged(parent, record with { });
        Retired(recordChanged, "value-equal stale record");
        var live = Adopt(record);
        live.IsLive = true;
        live.IsLive = false;
        Retired(live, "live transition");
        var executionChanged = Adopt(record);
        executionChanged.SetExecution(execution with { ApplicationRunId = "replacement-run" });
        Retired(executionChanged, "execution replacement");
        var completedAgain = Adopt(record);
        completedAgain.Complete(record with { });
        Retired(completedAgain, "record completion/rebind");
        var child = new DelegatedTaskRecord("child-task", parent, "child-thread", "inert child", Selection,
            DelegationIsolation.Shared, null, DelegatedTaskState.Completed, null, DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, ParentRunId: run, WakeParent: false, IsNative: false,
            StartedAt: DateTimeOffset.UnixEpoch);
        var childModel = Adopt(record);
        var observedChildPublication = false;
        childModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChatTurnViewModel.HistoricalAgents))
                observedChildPublication = childModel.HasHistoricalAgents &&
                    !childModel.HasOwnedSettledToolVisibility(parent) &&
                    !childModel.ShowHiddenSettledToolFailureSummary;
        };
        childModel.HistoricalAgents = [new HistoricalAgentCard(new AgentRunRow(child, null))];
        Require(observedChildPublication, "retire old projection and count before publishing child replacement");
        Retired(childModel, "new historical child");
        Require(childModel.HasHistoricalAgents && childModel.ShowHistoricalAgentCards,
            "new historical child actually remains visible");

        Reject(record with { Execution = execution with { Status = ThreadStatus.Failed } }, "failed run");
        Reject(record with { Execution = execution with { Status = ThreadStatus.Interrupted } }, "interrupted run");
        Reject(record with { Execution = execution with { Status = ThreadStatus.Cancelled } }, "cancelled run");
        Reject(record with { Execution = execution with { Started = false } }, "not started");
        Reject(record with { Execution = execution with { IsAgentWake = true } }, "agent wake");
        Reject(record with { Execution = execution with { ComposerQueueId = Guid.Empty } }, "queued");
        Reject(record with { IsInherited = true }, "inherited");
        Reject(record with { Activities = [passed with { Lifecycle = TurnActivityLifecycle.Running }] }, "running command");
        Reject(record with { Activities = [passed with { Lifecycle = TurnActivityLifecycle.Unknown }] }, "unconfirmed command");
        Reject(record with { Activities = [failed with { CommandExitCode = null }] }, "unknown failure exit");
        Reject(record with { Activities = [failed with { CommandExitCode = 0 }] }, "contradictory failure exit");
        Reject(record with { Activities = [passed with { Kind = ActivityKind.Tool, Title = "Approval" }] }, "non-command approval");
        Reject(record with { Activities = [passed with { Kind = ActivityKind.Plan }] }, "plan");
        Reject(record with { Activities = [passed with { GeneratedImage = new MessageAttachment("literal.png", "image/png", "") }] }, "image");
        Reject(record with { Activities = [passed, passed] }, "duplicate identity");
        Reject(record with { Activities = [] }, "no work");
        Reject(record with { WorkLog = record.WorkLog! with { ProgressMessages = [step with { AfterActivityCount = 1 }] } }, "non-leading progress");
        Reject(record with { WorkLog = record.WorkLog! with { IsContinuation = true } }, "continuation");
        Reject(record with { AssistantMarkdown = "incoherent" }, "mismatched source");
        Reject(record with { WorkLog = record.WorkLog! with { FinalMarkdown = new string('x', 261) },
            AssistantMarkdown = new string('x', 261) }, "beyond bounded final");
        var readOnly = new ChatTurnViewModel(record) { IsReadOnlyConversation = true };
        Require(!readOnly.CanAdmitOwnedSettledToolVisibility(parent), "read-only admission is refused");
        // Reloading the exact saved source allocates a fresh record and
        // fresh command values. Complete intentionally keeps equal cached
        // activity objects and their disclosure state. Only the old receipt
        // must retire; equivalent presentation values do not imply a stale
        // durable source because the outer caller proved this new record.
        var reloaded = Adopt(record);
        var oldRows = reloaded.VisibleActivities;
        var oldItems = oldRows.Select(row => row.Item).ToArray();
        var freshRecord = record with { Activities = [passed with { }, failed with { }] };
        Require(!ReferenceEquals(freshRecord, record) &&
            freshRecord.Activities.SequenceEqual(record.Activities) &&
            freshRecord.Activities.Zip(oldItems, (item, old) => item == old && !ReferenceEquals(item, old)).All(equal => equal),
            "separately allocated equivalent durable activity values and fresh source record");
        reloaded.Complete(freshRecord);
        Require(ReferenceEquals(reloaded.Record, freshRecord) && ReferenceEquals(reloaded.VisibleActivities, oldRows) &&
            reloaded.VisibleActivities.Select(row => row.Item).SequenceEqual(freshRecord.Activities) &&
            reloaded.VisibleActivities.Zip(oldItems, (row, old) => ReferenceEquals(row.Item, old)).All(same => same) &&
            reloaded.VisibleActivities.Zip(freshRecord.Activities, (row, current) =>
                row.Item == current && !ReferenceEquals(row.Item, current)).All(equal => equal),
            "actual Complete retains equal cached activity identities while replacing the exact durable record");
        Retired(reloaded, "fresh value-equal record and separately allocated activity values");
        Require(!reloaded.CanAdmitOwnedSettledToolVisibility(parent) &&
            reloaded.CanObserveOwnedSettledToolVisibility(parent),
            "unproven admission rejects cached value-equal items; only fresh observation can consider them");
        reloaded.AdoptOwnedSettledToolVisibility(parent);
        Require(!reloaded.HasOwnedSettledToolVisibility(parent),
            "strict direct adoption cannot silently grant a rehydrated receipt");
        // The mounted test separately proves the real durable call. This
        // direct seam exercises presentation after a simulated fresh proof.
        reloaded.AdoptDurablyObservedSettledToolVisibility(parent);
        Require(reloaded.HasOwnedSettledToolVisibility(parent) &&
            !reloaded.HasOwnedSettledToolVisibility("other-parent") &&
            ReferenceEquals(reloaded.Record, freshRecord) && ReferenceEquals(reloaded.VisibleActivities, oldRows) &&
            reloaded.PresentedWorkRows.OfType<TurnActivityGroupViewModel>().Any(),
            "fresh receipt belongs only to current parent/record and preserves open cached disclosures");
        reloaded.IsWorkExpanded = false;
        reloaded.ApplyOwnedSettledToolVisibilityFromHeader(parent);
        reloaded.IsWorkExpanded = true;
        Hidden(reloaded, reloaded.PresentedWorkRows.OfType<TurnProgressViewModel>().Single(), oldRows);
        reloaded.RetireOwnedSettledToolVisibilityIfChanged(parent, record);
        Retired(reloaded, "previous record cannot reuse the newly proven receipt");

        var aba = Adopt(record);
        aba.IsWorkExpanded = true;
        var abaRow = aba.VisibleActivities[0];
        var abaItem = abaRow.Item;
        var abaRevision = abaRow.Revision;
        abaRow.UpdateItem(abaItem with { Detail = "retired interim detail" }, null);
        abaRow.UpdateItem(abaItem, null);
        Require(ReferenceEquals(aba.VisibleActivities[0], abaRow) &&
            ReferenceEquals(abaRow.Item, abaItem) && abaRow.Revision > abaRevision &&
            !aba.HasOwnedSettledToolVisibility(parent) && !aba.ShowHiddenSettledToolFailureSummary,
            "exact item reference restored by ABA cannot revive an older row revision receipt");
        Retired(aba, "per-row revision ABA");

        // The exact value comparison is not an ID-only match. A deliberately
        // changed inert activity projection cannot hide its current owner.
        var mismatched = new ChatTurnViewModel(record);
        mismatched.VisibleActivities[0].UpdateItem(passed with { Detail = "different recorded detail" }, null);
        Require(!mismatched.CanAdmitOwnedSettledToolVisibility(parent) &&
            !mismatched.CanObserveOwnedSettledToolVisibility(parent),
            "same ID but unequal visible command value must still refuse even fresh observation");
        mismatched.AdoptDurablyObservedSettledToolVisibility(parent);
        Require(!mismatched.HasOwnedSettledToolVisibility(parent) && !mismatched.ShowHiddenSettledToolFailureSummary,
            "unequal cached command cannot acquire a fresh receipt");
        Console.WriteLine("Native settled tool visibility 1626 reload: actual Complete retains value-equal cached command objects; old receipt retires, fresh exact source can re-admit, unequal same-ID projection refuses.");

        Console.WriteLine("Native settled tool visibility 1626 direct accepted: exact default and accepted projection, failure counts, pending explicit-close latch, citations, OFF group reuse, stale and special owner refusals.");

        static void Hidden(ChatTurnViewModel turn, TurnProgressViewModel expectedProgress,
            IReadOnlyList<TurnActivityViewModel> expectedActivities)
        {
            Require(turn.ShowWorkDetails && turn.PresentedWorkRows.Count == 1 &&
                ReferenceEquals(turn.PresentedWorkRows[0], expectedProgress) &&
                ReferenceEquals(turn.VisibleActivities, expectedActivities) &&
                turn.HiddenSettledToolFailureCount == 1 && turn.AssistantMessage == "final",
                "hide-all changes only the presented command projection; exact progress, original activities and final persist");
        }

        ChatTurnViewModel Adopt(ChatTurnRecord source)
        {
            var turn = new ChatTurnViewModel(source);
            Require(turn.CanAdmitOwnedSettledToolVisibility(parent), "synthetic shape is eligible");
            turn.AdoptOwnedSettledToolVisibility(parent);
            Require(turn.HasOwnedSettledToolVisibility(parent), "synthetic exact closed initial receipt adopted");
            return turn;
        }

        static void Retired(ChatTurnViewModel turn, string why)
        {
            Require(!turn.HasOwnedSettledToolVisibility(parent) && !turn.ShowHiddenSettledToolFailureSummary,
                "old receipt and summary retired: " + why);
            turn.IsWorkExpanded = false;
            turn.ApplyOwnedSettledToolVisibilityFromHeader(parent);
            turn.IsWorkExpanded = true;
            Require(!turn.HasOwnedSettledToolVisibility(parent) &&
                turn.PresentedWorkRows.OfType<TurnActivityGroupViewModel>().Any(),
                "retired callback cannot hide replacement: " + why);
        }

        static void Reject(ChatTurnRecord source, string why)
        {
            var turn = new ChatTurnViewModel(source);
            Require(!turn.CanAdmitOwnedSettledToolVisibility(parent), "refused shape: " + why);
            turn.AdoptOwnedSettledToolVisibility(parent);
            Require(!turn.HasOwnedSettledToolVisibility(parent) && !turn.ShowHiddenSettledToolFailureSummary,
                "refused synthetic adoption has no hide-all receipt: " + why);
        }
    }
}
