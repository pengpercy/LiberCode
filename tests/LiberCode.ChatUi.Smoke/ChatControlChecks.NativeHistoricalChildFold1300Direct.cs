using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // FINAL-only synthetic unit-like exercise of the real view-model
    // presentation latch. Initial adoption is intentionally invoked as an
    // internal fixture seam; the separate real mounted test proves durable
    // factory admission and actual header clicks. No task/provider action.
    internal static void NativeHistoricalChildFold1300Direct()
    {
        const string parent = "fixture-parent";
        const string run = "run-1";
        var time = new DateTimeOffset(2026, 6, 20, 0, 0, 3, TimeSpan.Zero);
        var command = new TurnActivityItem("fixture-command", ActivityKind.Command, "vp check", "vp check",
            Time, CommandOutput: "ok", Lifecycle: TurnActivityLifecycle.Completed) { CommandExitCode = 0 };
        var ordinary = new ChatTurnRecord("fixture-turn", "Run checks", "Done", "Fixture", "Offline", "", Time,
            [command], [], Execution: new(Selection, null, null, Status: ThreadStatus.Completed, ApplicationRunId: run),
            WorkLog: new(Time, 4000, [], "Done"));
        var finished = Task("item-done", DelegatedTaskState.Completed);
        var running = Task("item-live", DelegatedTaskState.Running);

        // Exact complete-only initial candidate, programmatic open/close,
        // Find reveal and filtered-away actual header: only explicit close
        // can fold again once the original hidden latch has been released.
        var basic = Adopt(ordinary);
        var originalCards = basic.HistoricalAgents;
        var originalCard = originalCards.Single();
        basic.IsWorkExpanded = true;
        Require(basic.ShowWorkDetails && basic.ShowHistoricalAgentCards && ReferenceEquals(basic.HistoricalAgents, originalCards),
            "programmatic open releases initial historical fold and preserves original card list");
        basic.IsWorkExpanded = false;
        Require(!basic.ShowWorkDetails && basic.ShowHistoricalAgentCards,
            "programmatic closure never hides an already visible card");
        SyntheticExplicitClose(basic);
        basic.SetFindWorkRevealed(true);
        Require(basic.ShowWorkDetails && basic.ShowHistoricalAgentCards,
            "temporary Find work reveal releases completed card fold");
        basic.SetFindWorkRevealed(false);
        Require(!basic.ShowWorkDetails && basic.ShowHistoricalAgentCards,
            "closing Find does not unexpectedly hide the card");
        SyntheticExplicitClose(basic);
        basic.HideSuccessfulTools = true;
        Require(!basic.ShowWorkHeader && basic.ShowHistoricalAgentCards && basic.HasHistoricalAgents,
            "removing the actual successful command/header releases hidden historical cards");
        basic.HideSuccessfulTools = false;
        Require(basic.ShowWorkHeader && !basic.ShowWorkDetails && basic.ShowHistoricalAgentCards,
            "header reappearance alone cannot hide the previously visible card");
        SyntheticExplicitClose(basic);
        Require(ReferenceEquals(basic.HistoricalAgents.Single(), originalCard) && ReferenceEquals(basic.Record, ordinary),
            "all disclosure transitions retain the exact original card and parent record");

        var staleParent = Adopt(ordinary);
        staleParent.RetireHistoricalAgentFoldIfOwnerChanged("other-parent", ordinary);
        Retired(staleParent, "different cached parent");
        var staleRecord = Adopt(ordinary);
        var valueEqualReplacement = ordinary with { };
        Require(valueEqualReplacement == ordinary && !ReferenceEquals(valueEqualReplacement, ordinary),
            "fixture simulates a value-equal but different cached record reference");
        staleRecord.RetireHistoricalAgentFoldIfOwnerChanged(parent, valueEqualReplacement);
        Retired(staleRecord, "value-equal stale cached record");
        var matching = Adopt(ordinary);
        matching.RetireHistoricalAgentFoldIfOwnerChanged(parent, ordinary);
        Require(!matching.ShowHistoricalAgentCards && matching.HasOwnedHistoricalAgentFoldParent(parent),
            "same exact cached owner and record do not retire legitimate initial fold");

        var replaced = Adopt(ordinary);
        var replacement = new HistoricalAgentCard(new AgentRunRow(running, null));
        var publicationWasVisible = false;
        var publicationCount = 0;
        replaced.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(ChatTurnViewModel.HistoricalAgents)) return;
            publicationCount++;
            publicationWasVisible = replaced.ShowHistoricalAgentCards &&
                ReferenceEquals(replaced.HistoricalAgents.Single(), replacement);
        };
        replaced.HistoricalAgents = [replacement];
        Require(publicationCount == 1 && publicationWasVisible && replaced.ShowHistoricalAgentCards,
            "collection replacement already released hidden latch before its observer notification");
        Retired(replaced, "active card replacement cannot inherit old completed receipt");
        replacement.Complete(running with { State = DelegatedTaskState.Completed, CompletedAt = time.AddSeconds(1) });
        Require(replacement.Row.Task.State == DelegatedTaskState.Completed && replaced.ShowHistoricalAgentCards,
            "real in-place card completion never reacquires or hides on stale receipt");
        Retired(replaced, "completed replacement stays visible without initial receipt");

        var mixed = Model(ordinary, [finished, running]);
        Require(!mixed.CanAdmitHistoricalAgentFold(parent) && mixed.ShowHistoricalAgentCards,
            "initial mixed snapshot is never a completed-only admission");
        mixed.AdoptInitialOwnedHistoricalAgentFold(parent); // refused synthetic admission attempt
        var liveCard = mixed.HistoricalAgents[1];
        liveCard.Complete(running with { State = DelegatedTaskState.Completed, CompletedAt = time.AddSeconds(1) });
        Require(mixed.HistoricalAgents.All(card => card.Row.Task.State == DelegatedTaskState.Completed) &&
            mixed.ShowHistoricalAgentCards && !mixed.HasOwnedHistoricalAgentFoldParent(parent),
            "mixed group becomes all completed without any automatic hide or new initial receipt");
        Retired(mixed, "mixed group completion cannot retroactively claim admission");

        var noWorkRecord = ordinary with { Activities = [] };
        var standalone = Model(noWorkRecord, [finished]);
        Require(!standalone.ShowWorkHeader && standalone.ShowHistoricalAgentCards &&
            !standalone.CanAdmitHistoricalAgentFold(parent),
            "no actual command/header means no historical fold even with a completed card");
        var inherited = Model(ordinary with { IsInherited = true }, [finished]);
        Reject(inherited, "inherited record");
        var readOnly = new ChatTurnViewModel(ordinary) { IsReadOnlyConversation = true,
            HistoricalAgents = [new HistoricalAgentCard(new AgentRunRow(finished, null))] };
        Reject(readOnly, "read-only record");
        Reject(Model(ordinary, [finished with { ParentThreadId = "other-parent" }]), "cross-parent card");
        Reject(Model(ordinary, [finished with { ParentRunId = "other-run" }]), "cross-run card");
        Reject(Model(ordinary, [finished with { IsNative = true }]), "native child");
        Reject(Model(ordinary, [finished with { State = DelegatedTaskState.Failed }]), "failed child");
        Reject(Model(ordinary, [finished with { CompletedAt = null }]), "unknown completion");
        Reject(Model(ordinary, [finished, finished]), "duplicate child task identity");

        var executionChanged = Adopt(ordinary);
        executionChanged.SetExecution(ordinary.Execution! with { DeliveryRunId = "fixture-delivery" });
        Retired(executionChanged, "execution owner replacement");
        var completedAgain = Adopt(ordinary);
        completedAgain.Complete(valueEqualReplacement);
        Retired(completedAgain, "same-valued record completion/rebind");
        var wentLive = Adopt(ordinary);
        wentLive.IsLive = true;
        Require(wentLive.ShowHistoricalAgentCards && !wentLive.ShowWorkHeader,
            "entering live presentation releases historical receipt");
        wentLive.IsLive = false;
        Retired(wentLive, "returning from live state cannot re-adopt a historical fold");

        // Existing Complete reconciliation may keep a value-equal old
        // activity VM; exact source instance is necessary for admission.
        var staleActivity = Model(ordinary, [finished]);
        var copiedCommand = command with { };
        var equalRecordDifferentActivity = ordinary with { Activities = [copiedCommand] };
        staleActivity.Complete(equalRecordDifferentActivity);
        Require(staleActivity.VisibleActivities.Single().Item == copiedCommand &&
            !ReferenceEquals(staleActivity.VisibleActivities.Single().Item, copiedCommand) &&
            !staleActivity.CanAdmitHistoricalAgentFold(parent) && staleActivity.ShowHistoricalAgentCards,
            "value-equal but stale visible command does not acquire exact historical fold authority");

        Console.WriteLine("Native historical child fold 1300 direct accepted: exact initial receipt, stale parent/record/collection and command identity refusals, no auto-hide on child completion or programmatic close, Find/header release and explicit-close latch.");

        DelegatedTaskRecord Task(string id, DelegatedTaskState state) => new(id, parent, "child-" + id,
            "Inspect " + id, Selection, DelegationIsolation.Shared, null, state, null, time,
            state == DelegatedTaskState.Completed ? time : null, ParentRunId: run, WakeParent: false,
            IsNative: false, StartedAt: time);

        static ChatTurnViewModel Model(ChatTurnRecord record, DelegatedTaskRecord[] children) =>
            new(record) { HistoricalAgents = children.Select(child =>
                new HistoricalAgentCard(new AgentRunRow(child, null))).ToArray() };

        ChatTurnViewModel Adopt(ChatTurnRecord record)
        {
            var model = Model(record, [finished]);
            Require(model.HasHistoricalAgents && model.ShowHistoricalAgentCards &&
                model.ShowWorkHeader && !model.ShowWorkDetails && model.CanAdmitHistoricalAgentFold(parent),
                "synthetic direct fixture has exact ordinary candidate before initial adoption");
            model.AdoptInitialOwnedHistoricalAgentFold(parent);
            Require(!model.ShowHistoricalAgentCards && model.HasHistoricalAgents &&
                model.HasOwnedHistoricalAgentFoldParent(parent),
                "synthetic initial adoption hides only the existing exact completed historical card");
            return model;
        }

        void SyntheticExplicitClose(ChatTurnViewModel model)
        {
            Require(model.ShowWorkHeader && !model.ShowWorkDetails &&
                model.HasOwnedHistoricalAgentFoldParent(parent), "synthetic callback must have a current closed owned header");
            model.UpdateOwnedHistoricalAgentFoldFromHeader();
            Require(!model.ShowHistoricalAgentCards && model.HasHistoricalAgents,
                "only explicit owned header-close latch can hide again");
        }

        void Retired(ChatTurnViewModel model, string why)
        {
            Require(model.ShowHistoricalAgentCards && model.HasHistoricalAgents &&
                !model.HasOwnedHistoricalAgentFoldParent(parent), "historical receipt retired: " + why);
            model.UpdateOwnedHistoricalAgentFoldFromHeader();
            Require(model.ShowHistoricalAgentCards, "retired callback cannot hide current card: " + why);
        }

        void Reject(ChatTurnViewModel model, string why)
        {
            Require(!model.CanAdmitHistoricalAgentFold(parent), "admission rejects: " + why);
            model.AdoptInitialOwnedHistoricalAgentFold(parent);
            Require(model.ShowHistoricalAgentCards && !model.HasOwnedHistoricalAgentFoldParent(parent),
                "refused synthetic admission leaves cards visible: " + why);
        }
    }
}
