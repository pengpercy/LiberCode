using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // FINAL-only direct guards for the native no-work / thin-signoff slice.
    // No provider or persistence action, and no invented phase information.
    internal static void NativeProgressPlan1080Direct()
    {
        const string plan = "Round 2 scope covers the fold guard in client-runtime, the web and mobile timeline mappers, and the ACP closing-segment narration filter. Both reviewers get the same brief before we open the pull request.";
        const string final = "Both reviewers approved.";
        var ordinary = Record(plan, final);
        var started = ordinary.Execution!;
        var positive = 0;
        var folded = 0;
        Keep(ordinary, "exact frozen plan with thin final");
        Keep(Record(Text(180), Text(120)), "180 chars / exact 1.5 ratio");
        Keep(Record(Text(390), Text(260)), "260-char thin final bound and exact ratio");
        Keep(Record(Text(400), final), "400-char earlier prose bound");
        var blank = new TurnProgressMessage(0, "   ", "2026-06-20T00:00:04.000Z");
        var blankNotes = ordinary.WorkLog!.ProgressMessages.Append(blank).ToArray();
        var blankRecord = ordinary with { WorkLog = ordinary.WorkLog! with { ProgressMessages = blankNotes } };
        Keep(blankRecord, "blank retained in raw record but no body");
        Keep(blankRecord with { AssistantMarkdown = plan + "\n\n   \n\n" + final },
            "canonical transcript containing retained blank note");

        Fold(Record("The result is ready.", "Done"), "exact :1057 short no-tool progress");
        Fold(Record(Text(179), Text(120)), "179 chars below minimum");
        Fold(Record(Text(180), Text(121)), "just below required 1.5 ratio");
        Fold(Record(Text(400), Text(261)), "261-char final outside thin bound");
        Fold(Record(Text(401), final), "401-char progress outside literal budget");
        Fold(Record("I'll check " + plan, final), "short first-person interim narration");
        Fold(Record("Let me check " + plan, final), "let-me interim narration");
        Fold(Record("Now I will review " + plan, final), "now interim narration");
        Fold(Record(plan + "\n\n# Details", final), "rich heading");
        Fold(Record(plan + "\n- Item", final), "rich list");
        Fold(Record(plan + " https://example.test", final), "URI remains ordinary folded");
        Fold(Record(plan + " example.test", final), "bare domain remains folded");
        Fold(Record(plan, "[Done](https://example.test)"), "rich final");
        Fold(ordinary with { AssistantMarkdown = "Unrelated transcript" }, "incoherent raw transcript");
        Fold(WithNotes(ordinary, [new(1, plan, Time)]), "impossible activity count");
        Fold(WithNotes(ordinary, [new(0, plan, Time), new(0, "Additional substantive note.", Time)]),
            "two nonblank progress notes");
        Fold(WithNotes(ordinary, [new(0, plan, Time), new(1, "   ", Time)]), "invalid blank activity anchor");
        Fold(WithNotes(ordinary, [new(0, plan, Time), .. Enumerable.Repeat(blank, 16)]), "excess note count");
        Fold(ordinary with { WorkLog = ordinary.WorkLog! with { IsContinuation = true } }, "continuation");

        var activity = new TurnActivityItem("fixture-recorded", ActivityKind.Command, "Inert work", "", Time,
            Lifecycle: TurnActivityLifecycle.Completed);
        var mixed = ordinary with { Activities = [activity] };
        Fold(mixed, "actual mixed work");
        var hiddenMixed = new ChatTurnViewModel(mixed) { HideSuccessfulTools = true };
        CheckFold(hiddenMixed, mixed, "visible filtered tools cannot erase raw actual work");

        Fold(ordinary with { IsInherited = true }, "inherited history");
        CheckFold(new ChatTurnViewModel(ordinary) { IsReadOnlyConversation = true }, ordinary, "read-only history");
        Fold(ordinary with { Execution = null }, "missing ordinary completion receipt");
        Fold(ordinary with { Execution = started with { Started = false } }, "not started");
        Fold(ordinary with { Execution = started with { IsAgentWake = true } }, "agent wake");
        Fold(ordinary with { Execution = started with { DeliveryRunId = "fixture-delivery" } }, "delegated delivery");
        Fold(ordinary with { Execution = started with { SenderThreadId = "fixture-sender" } }, "sender");
        Fold(ordinary with { Execution = started with { ScheduledPrompt = new("fixture-task", "Fixture", "fixture-project") } },
            "scheduled turn");
        Fold(ordinary with { Execution = started with { ComposerQueueId = Guid.Parse("00000000-0000-0000-0000-000000001080") } },
            "queued turn");
        Fold(ordinary with { Execution = started with { ProviderRetry = new(1, 3, "Inert retry", DateTimeOffset.UnixEpoch) } },
            "provider retry");
        Fold(ordinary with { Execution = started with { ProviderStreamEndedEarly = true } }, "incomplete provider stream");
        Fold(ordinary with { Execution = started with { FreshContext = true } }, "fresh-context turn");
        Fold(ordinary with { Execution = started with { DeliveredTaskIds = ["fixture-task"] } }, "delivered task");
        Fold(ordinary with { Execution = started with { NativeSteerMessages = [new("Inert steer", 0, 0, Time)] } }, "steer");
        Fold(ordinary with { Notices = [new(TurnNoticeKind.ContextCompaction, "Inert notice")] }, "notice");
        Fold(ordinary with { ReplyTo = new("fixture-thread", "fixture-turn", "Inert quote") }, "quoted reply");
        Fold(ordinary with { UserMessage = "" }, "no user prompt");
        Fold(ordinary with { Execution = started with { Status = ThreadStatus.Failed, UsageLimit = new(null) } },
            "usage failure retains existing fold");

        // These states already intentionally have no settled fold. Preserve
        // their original display and do not mistake this for new admission.
        foreach (var status in new[] { ThreadStatus.Failed, ThreadStatus.Cancelled, ThreadStatus.Interrupted })
        {
            var record = ordinary with { Execution = started with { Status = status } };
            var turn = new ChatTurnViewModel(record);
            Require(!turn.ShowWorkHeader && turn.ShowWorkDetails && turn.PresentedWorkRows is [TurnProgressViewModel row] &&
                row.Message == record.WorkLog!.ProgressMessages.Single() && ReferenceEquals(turn.Record, record),
                $"existing terminal failure/cancel/interruption presentation unchanged: {status}");
        }
        var runningRecord = ordinary with { Execution = started with { Status = ThreadStatus.Running } };
        var live = new ChatTurnViewModel(runningRecord) { IsLive = true };
        Require(!live.ShowWorkHeader && live.ShowWorkDetails && !live.HasFinalReply &&
            live.PresentedWorkRows is [TurnProgressViewModel liveRow] &&
            liveRow.Message == runningRecord.WorkLog!.ProgressMessages.Single() && ReferenceEquals(live.Record, runningRecord),
            "existing live display still direct and has no settled final reply");

        // Real historical-card-only state is a separate work ownership
        // boundary even where the raw activities array is empty.
        var owner = new ChatTurnViewModel(ordinary);
        var initial = (TurnProgressViewModel)owner.PresentedWorkRows.Single();
        var changed = new HashSet<string?>();
        owner.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        var timestamp = DateTimeOffset.UnixEpoch;
        var child = new DelegatedTaskRecord("fixture-child", "fixture-parent", "fixture-child-thread", "Inert child",
            Selection, DelegationIsolation.Shared, null, DelegatedTaskState.Completed, "Inert result", timestamp, timestamp);
        owner.HistoricalAgents = [new HistoricalAgentCard(new AgentRunRow(child, null))];
        Require(owner.HasHistoricalAgents && owner.Record.Activities.Count == 0 && owner.ShowWorkHeader &&
            !owner.ShowWorkDetails && owner.PresentedWorkRows.Count == 0 &&
            Notifications(), "historical child-only receipt retires ordinary direct projection and refreshes bindings");
        changed.Clear();
        owner.HistoricalAgents = [];
        Require(!owner.ShowWorkHeader && owner.ShowWorkDetails &&
            ReferenceEquals(owner.PresentedWorkRows.Single(), initial) && Notifications(),
            "removing the child receipt restores the same exact progress row and binding state");
        changed.Clear();
        owner.SetExecution(started with { DeliveryRunId = "fixture-delivery" });
        Require(owner.ShowWorkHeader && !owner.ShowWorkDetails && owner.PresentedWorkRows.Count == 0 &&
            Notifications(), "same model execution ownership change retires direct presentation");
        changed.Clear();
        owner.SetExecution(started);
        Require(!owner.ShowWorkHeader && owner.ShowWorkDetails &&
            ReferenceEquals(owner.PresentedWorkRows.Single(), initial) &&
            owner.Record.AssistantMarkdown == ordinary.AssistantMarkdown &&
            owner.Record.WorkLog == ordinary.WorkLog && owner.Record.Execution == started && Notifications(),
            "restoring ordinary ownership publishes the original row with unchanged durable record");

        Require(positive == 6 && folded == 39, "all configured direct positive and folded cases executed");
        Console.WriteLine("Native progress-plan 1080 direct: exact text and 180/260/400 bounds, ratio, short/mixed/special/owner refusals, original live/terminal states, historical and execution retirement.");

        static string Text(int length) => "Result " + new string('a', length - 7);

        ChatTurnRecord Record(string note, string answer) => new("fixture-1080-turn", "Run checks",
            note + "\n\n" + answer, "Fixture", "Offline", "", Time, [], [],
            Execution: new(Selection, null, null, Started: true, Status: ThreadStatus.Completed),
            WorkLog: new(Time, 2000, [new(0, note, Time)], answer));

        static ChatTurnRecord WithNotes(ChatTurnRecord record, TurnProgressMessage[] notes) =>
            record with { WorkLog = record.WorkLog! with { ProgressMessages = notes },
                AssistantMarkdown = string.Join("\n\n", notes.Select(note => note.Markdown).Append(record.WorkLog!.FinalMarkdown)) };

        void Keep(ChatTurnRecord record, string why)
        {
            var turn = new ChatTurnViewModel(record);
            var note = record.WorkLog!.ProgressMessages.Single(message => !string.IsNullOrWhiteSpace(message.Markdown));
            Require(!turn.IsLive && turn.HasFinalReply && !turn.ShowWorkHeader && turn.ShowWorkDetails &&
                turn.ShowWorkRowsDisclosure && turn.PresentedWorkRows is [TurnProgressViewModel row] &&
                row.Message == note && ReferenceEquals(row.Turn, turn) &&
                turn.AssistantMessage == record.WorkLog!.FinalMarkdown && ReferenceEquals(turn.Record, record),
                "direct substantive reply expected: " + why);
            positive++;
        }

        void Fold(ChatTurnRecord record, string why) => CheckFold(new ChatTurnViewModel(record), record, why);

        void CheckFold(ChatTurnViewModel turn, ChatTurnRecord record, string why)
        {
            Require(!turn.IsLive && turn.ShowWorkHeader && !turn.ShowWorkDetails && !turn.ShowWorkRowsDisclosure &&
                turn.PresentedWorkRows.Count == 0 && ReferenceEquals(turn.Record, record),
                "existing settled work fold expected: " + why);
            folded++;
        }

        bool Notifications() => changed.Contains(nameof(ChatTurnViewModel.ShowWorkHeader)) &&
            changed.Contains(nameof(ChatTurnViewModel.ShowWorkDetails)) &&
            changed.Contains(nameof(ChatTurnViewModel.PresentedWorkRows));
    }
}
