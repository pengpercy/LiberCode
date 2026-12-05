using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

// Small, synthetic cross-step replay. The wire-specific cases live in the
// provider suites; Mac layout, focus and scroll checks are in the acceptance doc.
public sealed class T3ChatAcceptanceReplayTests
{
    private static readonly ModelSelection Codex = new("local-codex", ProviderDriverKind.Codex, "codex-fixture", "");
    private static readonly ModelSelection Claude = new("local-claude", ProviderDriverKind.Claude, "claude-fixture", "");

    [Fact]
    public void DraftSelectionAndLateStoppedProviderDoNotRewriteAcceptedHistory()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture", "Chat replay", "History", Codex);
        Assert.Null(ConversationContextHandoff.Pending(thread.Turns, Claude, targetUsable: true));
        var older = Enumerable.Range(0, 500).Select(i =>
            engine.AppendTurn(thread.ThreadId, $"message {i}", $"reply {i}", Codex)).ToArray();
        var latest = engine.AppendTurn(thread.ThreadId, "previous user turn", "previous completed reply", Codex,
            execution: new(Codex, null, null, "codex-scope", "codex-native", ProviderCompletedAt: DateTimeOffset.UnixEpoch));
        var history = engine.GetThread(thread.ThreadId)!.Turns;

        Assert.Equal(new ConversationHandoffPresentation(Codex, Claude, ConversationHandoffState.Pending),
            ConversationContextHandoff.Pending(history, Claude, targetUsable: true));
        Assert.Null(ConversationContextHandoff.Pending(history, Codex, targetUsable: true));
        Assert.Null(ConversationContextHandoff.Pending(history, Claude, targetUsable: false));
        Assert.Equal(501, engine.GetThread(thread.ThreadId)!.Turns.Count);
        Assert.Equal(latest, history[^1]);
        Assert.Equal(older[0], history[0]);

        var time = new ReplayTime();
        var visible = new TurnActivityClock(time);
        var provider = new ProviderTurnClock(time);
        time.Advance(1250); // accepted locally, while provider preparation is still underway
        Assert.Equal(1250, visible.ElapsedMilliseconds);
        Assert.Null(provider.StartedAt);
        provider.Start();
        var plan = ProviderHandoffPlanner.Plan(history, "claude-scope", checkpoint: null);
        Assert.Contains("previous completed reply", plan.Context);
        Assert.Null(plan.NativeSessionId);
        var execution = new TurnExecutionInfo(Claude, Codex, plan.Strategy, "claude-scope", "claude-native",
            ThreadStatus.Running, ContextTransferAttached: true);
        Assert.Equal(ConversationHandoffState.InProgress, ConversationContextHandoff.Committed(execution)!.State);
        Assert.Null(ConversationContextHandoff.Pending(history, Claude, targetUsable: true, liveExecution: execution));

        time.Advance(250);
        Assert.True(provider.ObserveProviderEvent(false, CancellationToken.None));
        const string partial = "Partial reply before stop.";
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        visible.Stop();
        provider.BeginLocalSettlement();
        Assert.Throws<OperationCanceledException>(() => provider.ObserveProviderEvent(false, stop.Token));
        Assert.False(provider.ObserveProviderEvent(true, stop.Token, ownsCurrentRun: false));
        Assert.False(provider.ProviderCompleted);
        time.Advance(3000);
        Assert.Equal(1500, visible.ElapsedMilliseconds);
        Assert.Equal(250, provider.DurationMilliseconds);

        var interrupted = engine.AppendTurn(thread.ThreadId, "new turn", partial, Claude,
            execution: execution with { Status = ThreadStatus.Interrupted },
            workLog: new(provider.StartedAt!.Value.ToString("O"), provider.DurationMilliseconds, [], partial,
                ActivityDurationMilliseconds: visible.ElapsedMilliseconds));
        Assert.Equal(ConversationHandoffState.Failed, ConversationContextHandoff.Committed(interrupted.Execution)!.State);
        Assert.Equal(TurnNoticeKind.Interrupted, ProviderTurnPresentation.FinalNotice(ThreadStatus.Interrupted, true)!.Kind);
        var restored = engine.GetThread(thread.ThreadId)!.Turns;
        Assert.Equal(history.Select(t => t.TurnId), restored.Take(501).Select(t => t.TurnId));
        Assert.Equal(502, restored.Count);
        Assert.Equal(partial, restored[^1].AssistantMarkdown);
    }

    [Fact]
    public void OrderedPlanAndLargeWorkSettleOnceAndRoundTripInNativeHistory()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-chat-replay-");
        var path = Path.Combine(directory.FullName, "workspace.db");
        try
        {
            var output = string.Concat(Enumerable.Repeat(new string('x', 300) + "\r\n", 1700)) + "检查完成 👩🏽‍💻";
            var visibleTail = TimelineToolOutput.RetainTail(output)!;
            var rows = new List<TurnActivityItem> { new("work-1", ActivityKind.Command, "Offline fixture", visibleTail, "00:01") };
            int revision = 0;
            foreach (var json in PlanReplay)
            {
                using var frame = JsonDocument.Parse(json);
                var method = frame.RootElement.GetProperty("method").GetString()!;
                var parameters = frame.RootElement.GetProperty("params");
                if (ProviderTurnPlanProjection.TryParseCodex(method, parameters, "fixture-thread", "fixture-turn", out var plan))
                {
                    Assert.True(ProviderTurnPlanProjection.Apply(rows, plan, (++revision).ToString()));
                }
            }
            Assert.Equal(3, revision);
            Assert.Equal(3, rows.Count);
            Assert.Equal("work-1", rows[0].Id);
            Assert.Equal("1", rows[1].Timestamp);
            Assert.True(Assert.Single(rows[1].Plan!.Steps).IsCompleted);
            Assert.True(rows[2].Plan!.HasProposal);
            Assert.StartsWith(TimelineToolOutput.TruncationMarker, visibleTail);
            Assert.EndsWith("检查完成 👩🏽‍💻", visibleTail);

            const string final = "# Done\n\n```text\nfixture finalized\n```";
            string threadId;
            using (var engine = new SqliteOrchestrationEngine(path))
            {
                var thread = engine.CreateThread("fixture", "Chat replay", "Plan", Codex);
                threadId = thread.ThreadId;
                var time = new ReplayTime();
                var provider = new ProviderTurnClock(time);
                provider.Start();
                time.Advance(2400);
                using var stop = new CancellationTokenSource();
                stop.Cancel();
                Assert.True(provider.ObserveProviderEvent(true, stop.Token));
                time.Advance(2100);
                provider.BeginLocalSettlement();
                Assert.False(provider.ObserveProviderEvent(true, stop.Token));
                const string delivery = "delivery:offline-replay-run";
                var source = engine.CreateThread("fixture", "Chat replay", "Source", Codex);
                var mailbox = new ThreadMailbox(engine);
                mailbox.Accept(new(delivery, "message:offline-replay", source.ThreadId, source.Title,
                    threadId, "Review the fixture", Codex, thread.RuntimeMode, thread.InteractionMode,
                    false, "queued", ThreadStatus.Queued, 1));
                Assert.True(mailbox.TryStart(delivery));
                mailbox.SetStatus(delivery, ThreadStatus.Running);
                var receipt = new TurnExecutionInfo(Codex, null, null, DeliveryRunId: delivery,
                    ProviderCompletedAt: provider.ProviderCompletedAt, LocalSettlementStartedAt: provider.LocalSettlementStartedAt);
                var work = new TurnWorkLog(provider.StartedAt!.Value.ToString("O"), provider.DurationMilliseconds, [], final);
                var original = engine.AppendTurn(threadId, "Review the fixture", final, Codex, activities: rows,
                    execution: receipt, workLog: work);
                var duplicate = engine.AppendTurn(threadId, "Do not replay", "Do not replace", Codex, execution: receipt);
                Assert.Equal(original.TurnId, duplicate.TurnId);
                Assert.Equal(ThreadStatus.Completed, mailbox.Get(delivery)!.Status);
            }

            using var reopened = new SqliteOrchestrationEngine(path);
            var stored = Assert.Single(reopened.GetThread(threadId)!.Turns);
            Assert.Equal(final, stored.AssistantMarkdown);
            Assert.Equal("Review the fixture", stored.UserMessage);
            Assert.Equal(2400, stored.WorkLog!.DurationMilliseconds);
            Assert.Single(reopened.GetEvents(threadId), evt => evt.EventType == "turn.completed");
            Assert.Equal(new[] { "work-1", rows[1].Id, rows[2].Id }, stored.Activities.Select(row => row.Id));
            Assert.True(Assert.Single(stored.Activities[1].Plan!.Steps).IsCompleted);
            Assert.Equal("1. Inspect sample.\n2. Record result.", stored.Activities[2].Plan!.ProposedMarkdown);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }

    // Reduced synthetic equivalents of the pinned T3 todo_list and proposed_plan
    // native frames, not production logs. Includes a foreign-thread replay.
    private static readonly string[] PlanReplay =
    [
        """{"method":"turn/plan/updated","params":{"threadId":"fixture-thread","turnId":"fixture-turn","plan":[{"step":"Inspect sample","status":"inProgress"}]}}""",
        """{"method":"turn/plan/updated","params":{"threadId":"fixture-thread","turnId":"fixture-turn","plan":[{"step":"Inspect sample","status":"completed"}]}}""",
        """{"method":"item/completed","params":{"threadId":"foreign-thread","turnId":"fixture-turn","item":{"type":"plan","id":"other","text":"Do not display."}}}""",
        """{"method":"item/completed","params":{"threadId":"fixture-thread","turnId":"fixture-turn","item":{"type":"plan","id":"proposal","text":"1. Inspect sample.\n2. Record result."}}}"""
    ];

    private sealed class ReplayTime : TimeProvider
    {
        private long _milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _milliseconds;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMilliseconds(_milliseconds);
        public void Advance(long milliseconds) => _milliseconds += milliseconds;
    }
}
