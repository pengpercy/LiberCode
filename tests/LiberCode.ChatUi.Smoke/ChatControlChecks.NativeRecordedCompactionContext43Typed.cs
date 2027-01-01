using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // FINAL-only: actual new typed recorded receipt and source-generated
    // persistence roundtrip. No synthetic JSON mutation or provider launch.
    internal static void NativeRecordedCompactionContext43Typed()
    {
        using var directory = new TempInspectorFindDirectory();
        var path = Path.Combine(directory.Root.FullName, "typed-context-compaction.db");
        using var store = new SqliteOrchestrationEngine(path);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        var selection = new ModelSelection("fixture", ProviderDriverKind.Claude, "fixture", "default");
        const string session = "fixture-native-claude-session";
        const string boundary = "9dba157f-119e-48eb-a5a5-627f5ae7925e";
        var at = DateTimeOffset.Parse("2026-06-20T00:00:00.000Z", System.Globalization.CultureInfo.InvariantCulture);
        var raw = new ClaudeCompactionReceipt(session, boundary, 2_000);
        var measured = ContextWindowTokens.RecordCompaction(raw, at);
        var unknown = ContextWindowTokens.RecordCompaction(raw with { PostTokens = null }, at);
        Require(measured == new ClaudeContextCompactionSnapshot(session, boundary, 2_000, at) &&
            unknown == new ClaudeContextCompactionSnapshot(session, boundary, null, at) &&
            raw.PostTokens == 2_000, "new pure typed projection retains exact existing receipt and missing value is not zero");
        foreach (var invalid in new[]
        {
            raw with { NativeSessionId = "" },
            raw with { NativeBoundaryId = Guid.Empty.ToString() },
            raw with { NativeBoundaryId = "invalid" },
            raw with { PostTokens = 0 },
            raw with { PostTokens = -1 },
            raw with { PostTokens = 9_007_199_254_740_992L },
        })
            Require(ContextWindowTokens.RecordCompaction(invalid, at) is null,
                "malformed synthetic receipt never becomes a recorded compaction boundary");
        Require(ContextWindowTokens.RecordCompaction(raw, default) is null,
            "missing actual observation time cannot become a recorded boundary");

        TurnExecutionInfo Execution() => new(selection, null, null, SessionScope: "fixture-local", SessionId: session,
            NativeSessionConfirmed: true, ProviderCompletedAt: at.AddSeconds(1));
        string Add(string title, ClaudeContextCompactionSnapshot receipt)
        {
            var id = store.CreateThread("fixture", "Fixture", title, selection).ThreadId;
            store.AppendTurn(id, "Prior inert request", "Prior inert reply", selection,
                execution: Execution() with { ClaudeContext = new(session, 985_000, null, at.AddMinutes(-5)) });
            store.AppendTurn(id, "Saved inert compact", "Saved inert result", selection,
                execution: Execution() with { ClaudeContextCompaction = receipt });
            return id;
        }
        var positive = Add("Recorded exact count", measured!);
        var absent = Add("Recorded unknown count", unknown!);
        var savedCount = peer.GetThread(positive)!;
        var savedUnknown = peer.GetThread(absent)!;
        Require(savedCount.Turns.Last().Execution?.ClaudeContextCompaction == measured &&
            savedUnknown.Turns.Last().Execution?.ClaudeContextCompaction == unknown &&
            ContextWindowTokens.LatestRecorded(savedCount) == 2_000 &&
            ContextWindowTokens.LatestRecorded(savedUnknown) is null &&
            savedCount.Turns[0].Execution?.ClaudeContext?.UsedTokens == 985_000 &&
            savedUnknown.Turns[0].Execution?.ClaudeContext?.UsedTokens == 985_000 &&
            peer.ReadComposerQueue().Count == 0,
            "actual typed SQLite write/reopen preserves exact raw prior measurements and known/unknown compaction observations");
        var unknownLater = ContextWindowTokens.RecordCompaction(
            raw with { NativeBoundaryId = "0049cffc-6874-4a62-8ed5-5d45c6f16b55", PostTokens = null }, at.AddSeconds(1))!;
        store.AppendTurn(positive, "Next saved inert compact", "Unknown result", selection,
            execution: Execution() with { ClaudeContextCompaction = unknownLater });
        store.AppendTurn(positive, "Later metadata only", "No report", selection, execution: Execution());
        Require(ContextWindowTokens.LatestRecorded(peer.GetThread(positive)!) is null,
            "frozen known compaction then unknown distinct boundary stays unknown after later neutral turn");
        var replay = ContextWindowTokens.RecordCompaction(raw with
        {
            NativeBoundaryId = Guid.Parse(boundary).ToString("B").ToUpperInvariant(),
            PostTokens = 8_888
        }, at.AddSeconds(2))!;
        store.AppendTurn(positive, "Replay receipt", "No new boundary", selection,
            execution: Execution() with { ClaudeContextCompaction = replay, ProviderCompletedAt = at.AddSeconds(3) });
        Require(ContextWindowTokens.LatestRecorded(peer.GetThread(positive)!) is null,
            "later textual GUID alias replay cannot resurrect a known count after unknown boundary");
        var freshMeasurement = Execution() with
        {
            ClaudeContext = new(session, 4_200, null, at.AddSeconds(2)),
            ProviderCompletedAt = at.AddSeconds(3)
        };
        store.AppendTurn(positive, "Actual later report", "Measured result", selection, execution: freshMeasurement);
        var replayUnknown = ContextWindowTokens.RecordCompaction(raw with
        {
            NativeBoundaryId = Guid.Parse(unknownLater.NativeBoundaryId).ToString("N"),
            PostTokens = null
        }, at.AddSeconds(3))!;
        store.AppendTurn(positive, "Replay unknown", "No new observation", selection,
            execution: Execution() with { ClaudeContextCompaction = replayUnknown, ProviderCompletedAt = at.AddSeconds(4) });
        var replayReadback = peer.GetThread(positive)!;
        Require(ContextWindowTokens.LatestRecorded(replayReadback) == 4_200 &&
            replayReadback.Turns.Last().Execution?.ClaudeContextCompaction == replayUnknown &&
            replayReadback.Turns[1].Execution?.ClaudeContextCompaction == measured &&
            replayReadback.Turns[2].Execution?.ClaudeContextCompaction == unknownLater,
            "later replay cannot hide actual measured context and raw saved observations remain unchanged");
        // Reuse independently reopened typed receipts and inert metadata to
        // prove the exact diagnostics horizon without appending dozens of
        // unnecessary SQLite writes. No global replay-memory claim.
        ChatTurnRecord Neutral(int index) => replayReadback.Turns[3] with
        {
            TurnId = "neutral-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        var exactWindow = new[] { replayReadback.Turns[1], replayReadback.Turns[2] }
            .Concat(Enumerable.Range(0, ContextWindowTokens.RecordedTurnLimit - 3).Select(Neutral))
            .Append(replayReadback.Turns[4]).ToArray();
        var countedOutside = new[] { replayReadback.Turns[0] }
            .Concat(Enumerable.Range(0, ContextWindowTokens.RecordedTurnLimit).Select(Neutral)).ToArray();
        Require(exactWindow.Length == 64 &&
            ContextWindowTokens.LatestRecorded(replayReadback with { Turns = exactWindow }) is null &&
            ContextWindowTokens.LatestRecorded(replayReadback with { Turns = countedOutside }) is null,
            "exact oldest admitted boundary at 64th slot rejects canonical replay; out-of-window prior observation is never read");
        Console.WriteLine("Native recorded compaction context43 replay guards accepted: known to unknown through neutral turn, canonical duplicate GUID cannot overwrite unknown or actual measurement.");
        Console.WriteLine("Native recorded compaction context43 bounded horizon accepted: oldest admitted 64th-slot receipt suppresses replay, outside-horizon prior observation ignored.");
        // Direct, no-reflection regression of the existing same-session
        // measured observation ordering (frozen contextWindow.test.ts:113).
        // Neither later turn position nor later completion is a new sample.
        var order = store.CreateThread("fixture", "Fixture", "Measured observation order", selection).ThreadId;
        TurnExecutionInfo Measure(string native, long count, DateTimeOffset observed, DateTimeOffset completed) =>
            new(selection, null, null, SessionScope: "fixture-local", SessionId: native,
                NativeSessionConfirmed: true, ProviderCompletedAt: completed)
            { ClaudeContext = new(native, count, null, observed) };
        var noon = at.AddHours(12);
        var morning = at.AddHours(9);
        store.AppendTurn(order, "Noon", "Typed", selection,
            execution: Measure(session, 300_000, noon, noon.AddMinutes(5)));
        store.AppendTurn(order, "Neutral", "None", selection, execution: Execution());
        store.AppendTurn(order, "Delayed morning", "Typed", selection,
            execution: Measure(session, 90_000, morning, noon.AddHours(1)));
        store.AppendTurn(order, "Foreign", "Invalid", selection,
            execution: Measure(session, 999_000, noon.AddHours(4), noon.AddHours(5)) with
            { ClaudeContext = new("foreign-session", 999_000, null, noon.AddHours(4)) });
        store.AppendTurn(order, "Wake", "Ignored", selection,
            execution: Measure(session, 888_000, noon.AddHours(3), noon.AddHours(4)) with { IsAgentWake = true });
        store.AppendTurn(order, "Failed", "Independent limit", selection,
            execution: Execution() with
            { Status = ThreadStatus.Failed, UsageLimit = new(noon.AddHours(2), "Pacific/Honolulu") });
        var orderReadback = peer.GetThread(order)!;
        Require(ContextWindowTokens.LatestRecorded(orderReadback) == 300_000 &&
            ContextWindowTokens.Measured(orderReadback.Turns[0].Execution) == 300_000 &&
            ContextWindowTokens.Measured(orderReadback.Turns[2].Execution) == 90_000 &&
            ContextWindowTokens.Measured(orderReadback.Turns[3].Execution) is null &&
            orderReadback.Turns.Last().Execution?.UsageLimit?.ResetAt == noon.AddHours(2),
            "direct order regression: latest same-session time wins, invalid/neutral/wake ignored, independent usage retained");
        const string nextSession = "next-fixture-native-session";
        store.AppendTurn(order, "New native session", "Typed", selection,
            execution: Measure(nextSession, 110_000, morning, noon));
        store.AppendTurn(order, "Same-time subsequent", "Typed", selection,
            execution: Measure(nextSession, 120_000, morning, noon.AddHours(1)));
        Require(ContextWindowTokens.LatestRecorded(peer.GetThread(order)!) == 120_000 &&
            ContextWindowTokens.LatestRecorded(peer.GetThread(positive)!) == 4_200 &&
            ContextWindowTokens.LatestRecorded(peer.GetThread(absent)!) is null &&
            peer.ReadComposerQueue().Count == 0,
            "direct order regression: exact equal-time latest turn in current session and independent owner histories");
        Console.WriteLine("Native recorded compaction context43 direct measured order regression accepted: exact observation times and ties, session and owner isolation, neutral/foreign/wake and independent usage.");
        Console.WriteLine("Native recorded compaction context43 typed accepted: exact successful receipt projection, malformed/refusal controls, typed SQLite positive and unknown roundtrip, original measurements retained.");
    }
}
