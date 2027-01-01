using System.Globalization;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen contextWindow.test.ts:43: native local recorded used-count
    // slice only. No provider is run. Existing saved execution payloads
    // receive a synthetic typed receipt JSON member so the same fixture
    // compiles against the older DTO, where the property did not exist.
    internal static void NativeRecordedCompactionContext43()
    {
        using var directory = new TempInspectorFindDirectory();
        var path = Path.Combine(directory.Root.FullName, "context-compaction.db");
        var project = Guid.NewGuid().ToString("N");
        const string session = "fixture-native-session";
        const string scope = "fixture-local-scope";
        var selection = new ModelSelection("fixture-claude", ProviderDriverKind.Claude, "fixture", "default");
        var priorAt = DateTimeOffset.Parse("2026-06-19T23:55:00.000Z", CultureInfo.InvariantCulture);
        var boundaryAt = DateTimeOffset.Parse("2026-06-20T00:00:00.000Z", CultureInfo.InvariantCulture);
        var laterAt = boundaryAt.AddSeconds(1);
        var boundary = "3dc65227-83ef-4b8e-a408-5e7ba32285f1";
        using var store = new SqliteOrchestrationEngine(path);
        Require(store.TryRegisterLocalProject(project, directory.Root.FullName, out _), "isolated registered local project");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("threadDetails.recordedDiagnostics.v1", """{"default":true,"usage":"default","context":"default"}""");
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);

        TurnExecutionInfo Execution(string native = session, string nativeScope = scope,
            ThreadStatus status = ThreadStatus.Completed, bool confirmed = true, bool wake = false) =>
            new(selection, null, null, SessionScope: nativeScope, SessionId: native,
                Status: status, IsAgentWake: wake, NativeSessionConfirmed: confirmed,
                ProviderCompletedAt: laterAt.AddSeconds(1),
                ClaudeUsage: new(ClaudeUsageStatus.Complete, false, InputTokens: 777_777, OutputTokens: 99));
        TurnExecutionInfo Measured(long count, DateTimeOffset at, string native = session) =>
            Execution(native) with { ClaudeContext = new(native, count, null, at) };
        ThreadRecord Baseline(string title)
        {
            var id = store.CreateThread(project, "Fixture", title, selection).ThreadId;
            store.AppendTurn(id, "Prior inert prompt.", "Prior inert reply.", selection, execution: Measured(985_000, priorAt));
            var thread = peer.GetThread(id)!;
            Require(ContextWindowTokens.LatestRecorded(thread) == 985_000,
                "genuine persisted pre-compaction typed measurement control");
            return thread;
        }

        string? Payload(string id)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT payload_json FROM threads WHERE thread_id=$id;";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteScalar() as string;
        }

        ThreadRecord Boundary(ThreadRecord owner, long? count, TurnExecutionInfo? execution = null,
            string receiptSession = session, string? receiptBoundary = null, DateTimeOffset? observed = null)
        {
            store.AppendTurn(owner.ThreadId, "Inert saved manual compaction.", "Inert saved result.", selection,
                execution: execution ?? Execution());
            var raw = JsonSerializer.Serialize(new
            {
                nativeSessionId = receiptSession,
                nativeBoundaryId = receiptBoundary ?? boundary,
                postTokens = count,
                observedAt = observed ?? boundaryAt
            });
            // This one disposable synthetic record is deliberately injected
            // via the exact optional JSON member. OLD can load the same record
            // but drops that member; FINAL decodes the typed receipt.
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()))
            {
                connection.Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = """
                    UPDATE threads SET payload_json=json_set(payload_json,'$.turns[#-1].execution.claudeContextCompaction',json($receipt))
                    WHERE thread_id=$id;
                    """;
                cmd.Parameters.AddWithValue("$receipt", raw);
                cmd.Parameters.AddWithValue("$id", owner.ThreadId);
                Require(cmd.ExecuteNonQuery() == 1, "synthetic exact saved receipt added only to current isolated owner");
            }
            using var doc = JsonDocument.Parse(Payload(owner.ThreadId)!);
            var saved = doc.RootElement.GetProperty("turns").EnumerateArray().Last()
                .GetProperty("execution").GetProperty("claudeContextCompaction");
            Require(saved.GetProperty("nativeSessionId").GetString() == receiptSession &&
                saved.GetProperty("nativeBoundaryId").GetString() == (receiptBoundary ?? boundary) &&
                saved.GetProperty("observedAt").GetDateTimeOffset() == (observed ?? boundaryAt) &&
                (count is { } c ? saved.GetProperty("postTokens").GetInt64() == c :
                    saved.GetProperty("postTokens").ValueKind == JsonValueKind.Null),
                "exact synthetic receipt, nullable count and observation clock are persisted");
            return peer.GetThread(owner.ThreadId)!;
        }

        var counted = Boundary(Baseline("Successful compact with count"), 2_000);
        var rawCounted = Payload(counted.ThreadId);
        Require(counted.Turns.Count == 2 &&
            counted.Turns[0].Execution?.ClaudeContext?.UsedTokens == 985_000 &&
            counted.Turns[1].Execution?.ClaudeContext is null &&
            counted.Turns[1].Execution?.ClaudeUsage?.InputTokens == 777_777,
            "raw prior context, independently recorded billing and missing assistant measurement are real stored controls");
        Console.WriteLine("Native recorded compaction context43 preflight: exact saved same-session successful manual boundary and nullable typed observation, prior 985000 count, no assistant measurement, independent billing.");
        var actual = ContextWindowTokens.LatestRecorded(counted);
        if (actual == 985_000 && Payload(counted.ThreadId) == rawCounted)
            Console.WriteLine("Native recorded compaction context43 old outcome: confirmed saved post-compaction count 2000 discarded, stale 985000 context still shown.");
        Require(actual == 2_000 && Payload(counted.ThreadId) == rawCounted,
            "confirmed same-session recorded compaction must replace stale pre-compaction context count without rewriting source");

        var missing = Boundary(Baseline("Successful compact with no count"), null);
        Require(ContextWindowTokens.LatestRecorded(missing) is null &&
            missing.Turns[0].Execution?.ClaudeContext?.UsedTokens == 985_000,
            "missing count denotes unknown context after exact compaction, not zero or stale prior report");
        var sameInstant = Boundary(Baseline("Same time measured context"), 2_000, Measured(3_000, boundaryAt));
        Require(ContextWindowTokens.LatestRecorded(sameInstant) == 3_000,
            "actual typed measured report at the exact boundary time wins");
        var before = Boundary(Baseline("Earlier assistant measurement"), 2_000, Measured(7_000, priorAt.AddSeconds(1)));
        Require(ContextWindowTokens.LatestRecorded(before) == 2_000,
            "earlier same-turn measurement cannot override actual later compact boundary");
        var after = Boundary(Baseline("Later assistant measurement"), null, Measured(3_100, laterAt));
        Require(ContextWindowTokens.LatestRecorded(after) == 3_100,
            "later real typed measurement overrides unknown compact boundary");
        var late = Boundary(Baseline("Later separate measured turn"), null);
        store.AppendTurn(late.ThreadId, "Later inert prompt.", "Later inert reply.", selection, execution: Measured(4_200, laterAt));
        Require(ContextWindowTokens.LatestRecorded(peer.GetThread(late.ThreadId)!) == 4_200,
            "newer same-session real typed turn measurement supersedes prior unknown boundary");
        foreach (var invalid in new[]
        {
            Boundary(Baseline("Mismatched receipt session"), 2_000, receiptSession: "other-session"),
            Boundary(Baseline("Invalid boundary identity"), 2_000, receiptBoundary: "not-a-guid"),
            Boundary(Baseline("Invalid persisted count"), -1),
            Boundary(Baseline("Missing observation time"), 2_000, observed: default(DateTimeOffset)),
            Boundary(Baseline("Failed terminal boundary"), 2_000, execution: Execution(status: ThreadStatus.Failed)),
            Boundary(Baseline("Unconfirmed native boundary"), 2_000, execution: Execution(confirmed: false)),
            Boundary(Baseline("Agent wake boundary"), 2_000, execution: Execution(wake: true)),
            Boundary(Baseline("Missing successful completion time"), 2_000,
                execution: Execution() with { ProviderCompletedAt = null }),
            Boundary(Baseline("Boundary time after completion"), 2_000, observed: laterAt.AddSeconds(2))
        })
            Require(ContextWindowTokens.LatestRecorded(invalid) == 985_000,
                "invalid, foreign or nonordinary compact observation cannot replace valid same-owner past count");
        var newerSession = Boundary(Baseline("Confirmed newer session boundary"), 2_000, execution: Execution(native: "new-session"));
        Require(ContextWindowTokens.LatestRecorded(newerSession) is null,
            "new confirmed native session never borrows older session count, even with foreign receipt");

        // Actual existing native recorded-details display projection, using
        // independently reopened stored threads. No provider or command.
        var vm = new MainWindowViewModel(peer) { ActiveThread = peer.GetThread(counted.ThreadId) };
        vm.Settings.StopProviderBackgroundRefresh();
        try
        {
            var expected = ContextWindowTokens.Format(2_000, UiText.UsageNumberCulture);
            Require(vm.HasRecordedThreadContext && vm.RecordedThreadContext.Contains(expected, StringComparison.Ordinal),
                "actual existing recorded context detail displays the new compact count");
            vm.ActiveThread = peer.GetThread(missing.ThreadId);
            Require(!vm.HasRecordedThreadContext && vm.RecordedThreadContext.Length == 0,
                "actual existing recorded details hides unknown count after compact");
            vm.ActiveThread = peer.GetThread(late.ThreadId);
            Require(vm.HasRecordedThreadContext &&
                vm.RecordedThreadContext.Contains(ContextWindowTokens.Format(4_200, UiText.UsageNumberCulture),
                    StringComparison.Ordinal),
                "actual recorded details displays later real observation without stale count");
        }
        finally
        {
            vm.StopLocalAutoSettle();
            vm.StopLocalScheduledTasks();
            vm.CloseOrchestration();
        }
        Require(Payload(counted.ThreadId) == rawCounted && peer.ReadComposerQueue().Count == 0,
            "read-only context projections never mutate saved receipt or enqueue provider action");
        Console.WriteLine("Native recorded compaction context43 accepted: exact saved post-count/unknown boundary, true measured tie and newer observation, refusal guards and native recorded details, original source unchanged.");
    }
}
