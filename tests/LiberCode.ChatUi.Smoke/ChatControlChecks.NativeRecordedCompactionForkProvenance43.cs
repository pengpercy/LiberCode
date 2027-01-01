using System.Globalization;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Existing :43 display observation must remain owned by its original
    // native session. Portable transcript forks already clear session identity
    // and measured ClaudeContext; the new compact receipt must follow it.
    // Every operation here is a local inert synthetic record, never a provider.
    internal static void NativeRecordedCompactionForkProvenance43()
    {
        using var directory = new TempInspectorFindDirectory();
        var root = directory.Root.CreateSubdirectory("checkout");
        var database = Path.Combine(directory.Root.FullName, "fork-context.db");
        var project = Guid.NewGuid().ToString("N");
        var selection = new ModelSelection("fixture-claude", ProviderDriverKind.Claude, "fixture", "default");
        const string sourceSession = "fixture-source-native-session";
        const string sourceScope = "fixture-source-native-scope";
        const string forkSession = "fixture-new-local-session";
        const string knownId = "9dba157f-119e-48eb-a5a5-627f5ae7925e";
        const string unknownId = "0049cffc-6874-4a62-8ed5-5d45c6f16b55";
        const string sourceDraft = "Keep exact source draft.";
        const string revisionText = "An independent edit-fork draft.";
        var clock = DateTimeOffset.Parse("2026-06-20T00:00:00.000Z", CultureInfo.InvariantCulture);
        var known = ContextWindowTokens.RecordCompaction(new(sourceSession, knownId, 2_000), clock)!;
        var unknown = ContextWindowTokens.RecordCompaction(new(sourceSession, unknownId, null), clock.AddMinutes(1))!;
        using var store = new SqliteOrchestrationEngine(database);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        Require(store.TryRegisterLocalProject(project, root.FullName, out _), "isolated local project registered");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");

        TurnExecutionInfo Execution(string native = sourceSession, string scope = sourceScope) =>
            new(selection, null, null, SessionId: native, SessionScope: scope,
                NativeSessionConfirmed: true, ProviderCompletedAt: clock.AddMinutes(3));
        var owner = store.CreateThread(project, "Fixture", "Original observation owner", selection);
        var prior = store.AppendTurn(owner.ThreadId, "Prior inert question", "Prior inert answer", selection,
            execution: Execution() with
            {
                ClaudeContext = new(sourceSession, 985_000, null, clock.AddMinutes(-5)),
                ClaudeUsage = new(ClaudeUsageStatus.Complete, false, InputTokens: 777_777, OutputTokens: 99)
            });
        var compact = store.AppendTurn(owner.ThreadId, "Inert saved compact", "Inert saved compact result", selection,
            execution: Execution() with { ClaudeContextCompaction = known });
        var later = store.AppendTurn(owner.ThreadId, "Later inert compact", "Unknown result", selection,
            execution: Execution() with { ClaudeContextCompaction = unknown });
        var revision = store.AppendTurn(owner.ThreadId, revisionText, "Independent inert reply", selection,
            execution: Execution() with { ClaudeContext = new(sourceSession, 4_200, null, clock.AddMinutes(2)) });
        store.WriteComposerDraft(owner.ThreadId, sourceDraft);
        var original = peer.GetThread(owner.ThreadId)!;
        var originalPayload = Payload(owner.ThreadId);
        var originalEvents = peer.GetEvents(owner.ThreadId).ToArray();
        Require(original.Turns is [var first, var second, var third, var fourth] &&
            first.TurnId == prior.TurnId && first.Execution?.ClaudeContext?.UsedTokens == 985_000 &&
            first.Execution?.ClaudeUsage?.InputTokens == 777_777 &&
            second.TurnId == compact.TurnId && second.Execution?.ClaudeContextCompaction == known &&
            third.TurnId == later.TurnId && third.Execution?.ClaudeContextCompaction == unknown &&
            fourth.TurnId == revision.TurnId && fourth.Execution?.ClaudeContext?.UsedTokens == 4_200 &&
            ContextWindowTokens.LatestRecorded(original) == 4_200 &&
            ContainsReceipt(originalPayload, 1, known) && ContainsReceipt(originalPayload, 2, unknown),
            "real typed source SQLite payload and exact known/unknown receipt controls before explicit portable fork");

        // The production Sqlite path calls the exact shared ThreadFork.Create
        // and persists both the thread and its own thread.forked event.
        var fork = store.ForkThread(owner.ThreadId, "Portable fork through known boundary", compact.TurnId);
        var persisted = peer.GetThread(fork.ThreadId)!;
        var copiedPayload = Payload(fork.ThreadId);
        var forkEvent = peer.GetEvents(fork.ThreadId).Single(item => item.EventType == "thread.forked");
        Require(fork.ThreadId != owner.ThreadId && persisted.ForkedFrom == new ThreadForkOrigin(owner.ThreadId, compact.TurnId) &&
            persisted.Turns.Count == 2 && TranscriptCopied(persisted, original, 2) &&
            persisted.Turns.All(NativeIdentityCleared) &&
            ContextWindowTokens.LatestRecorded(persisted) is null && SourceUnchanged(),
            "actual portable fork already clears native identity and measured context; same source transcript and draft untouched");
        Console.WriteLine("Native recorded compaction fork43 preflight: real typed original known/unknown receipts, actual portable fork through exact response strips native identity and measured context, source and draft unchanged.");
        if (persisted.Turns[1].Execution?.ClaudeContextCompaction == known &&
            ContainsReceipt(copiedPayload, 1, known) && ContainsReceipt(forkEvent.PayloadJson, 1, known))
            Console.WriteLine("Native recorded compaction fork43 old outcome: inherited native session identity cleared but original compact receipt persisted in both fork thread payload and fork-created event.");
        Require(persisted.Turns.All(CompactionCleared) && NoReceipt(copiedPayload) && NoReceipt(forkEvent.PayloadJson),
            "portable fork must not persist the source native compaction receipt after clearing native identity");

        var all = store.ForkThread(owner.ThreadId, "Portable fork entire history");
        var allRead = peer.GetThread(all.ThreadId)!;
        Require(allRead.ForkedFrom == new ThreadForkOrigin(owner.ThreadId, revision.TurnId) &&
            TranscriptCopied(allRead, original, 4) && allRead.Turns.All(NativeIdentityCleared) &&
            allRead.Turns.All(CompactionCleared) && NoReceipt(Payload(all.ThreadId)) &&
            NoReceipt(peer.GetEvents(all.ThreadId).Single(item => item.EventType == "thread.forked").PayloadJson) &&
            ContextWindowTokens.LatestRecorded(allRead) is null,
            "entire portable fork retains exact visible prose but no known or unknown source compaction metadata");
        var nested = store.ForkThread(all.ThreadId, "Nested portable history", allRead.Turns[1].TurnId);
        var nestedRead = peer.GetThread(nested.ThreadId)!;
        Require(nestedRead.ForkedFrom == new ThreadForkOrigin(all.ThreadId, allRead.Turns[1].TurnId) &&
            TranscriptCopied(nestedRead, allRead, 2) && nestedRead.Turns.All(NativeIdentityCleared) &&
            nestedRead.Turns.All(CompactionCleared) && NoReceipt(Payload(nested.ThreadId)),
            "nested portable copy cannot resurrect stripped native provenance");

        // Independent composer edit-fork strips complete execution metadata
        // by design; preserve that stricter existing route.
        var edit = store.TryCreateComposerEditFork(owner.ThreadId, revision.TurnId, revisionText,
            "Portable edit history")!;
        var editRead = peer.GetThread(edit.ThreadId)!;
        Require(editRead.ForkedFrom == new ThreadForkOrigin(owner.ThreadId, revision.TurnId) &&
            TranscriptCopied(editRead, original, 3) && editRead.Turns.All(item => item.Execution is null) &&
            NoReceipt(Payload(edit.ThreadId)) && peer.ReadComposerDraft(edit.ThreadId) == revisionText,
            "actual composer edit-fork still carries visible history only and unsent revised prompt, no source execution");

        // A target's genuine later ordinary local observation remains usable;
        // the selected portable history never acquires the source session.
        store.AppendTurn(fork.ThreadId, "Independent target question", "Independent target answer", selection,
            execution: Execution(forkSession, "fixture-new-local-scope") with
            { ClaudeContext = new(forkSession, 333, null, clock.AddMinutes(2)) });
        var target = peer.GetThread(fork.ThreadId)!;
        Require(target.Turns.Take(2).All(CompactionCleared) &&
            ContextWindowTokens.LatestRecorded(target) == 333 && ContextWindowTokens.LatestRecorded(original) == 4_200 &&
            SourceUnchanged() && peer.ReadComposerQueue().Count == 0,
            "fresh genuine target observation independent of original retained usage; no provider queue or source mutation");

        // In-memory engine shares the same exact production fork builder.
        var memory = new InMemoryOrchestrationEngine([original]);
        var memoryFork = memory.ForkThread(original, compact.TurnId, "Transient portable copy");
        Require(TranscriptCopied(memoryFork, original, 2) && memoryFork.Turns.All(NativeIdentityCleared) &&
            memoryFork.Turns.All(CompactionCleared) && ContextWindowTokens.LatestRecorded(memoryFork) is null &&
            NoReceipt(memory.GetEvents(memoryFork.ThreadId).Single().PayloadJson) &&
            ReferenceEquals(memory.GetThread(original.ThreadId), original),
            "actual independent in-memory fork clears source compact provenance under same portable builder");
        Console.WriteLine("Native recorded compaction fork43 accepted: exact response/full/nested and edit history, SQLite and in-memory fork receipts strip native compaction provenance; target observation and original source independent.");

        bool SourceUnchanged() => Payload(owner.ThreadId) == originalPayload &&
            peer.GetEvents(owner.ThreadId).SequenceEqual(originalEvents) &&
            peer.ReadComposerDraft(owner.ThreadId) == sourceDraft &&
            peer.GetThread(owner.ThreadId)?.Turns[1].Execution?.ClaudeContextCompaction == known &&
            peer.GetThread(owner.ThreadId)?.Turns[2].Execution?.ClaudeContextCompaction == unknown;

        string Payload(string id)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            using var query = connection.CreateCommand();
            query.CommandText = "SELECT payload_json FROM threads WHERE thread_id=$id";
            query.Parameters.AddWithValue("$id", id);
            return (string)query.ExecuteScalar()!;
        }

        static bool NativeIdentityCleared(ChatTurnRecord turn) => turn.IsInherited &&
            turn.Execution is { SessionId: null, SessionScope: null, NativeSessionConfirmed: false, ClaudeContext: null };
        static bool CompactionCleared(ChatTurnRecord turn) => turn.Execution?.ClaudeContextCompaction is null;
        static bool TranscriptCopied(ThreadRecord target, ThreadRecord source, int count) =>
            target.Turns.Count == count && target.Turns.Zip(source.Turns).All(pair =>
                pair.First.IsInherited && pair.First.TurnId != pair.Second.TurnId &&
                pair.First.UserMessage == pair.Second.UserMessage && pair.First.AssistantMarkdown == pair.Second.AssistantMarkdown);
        static bool ContainsReceipt(string raw, int index, ClaudeContextCompactionSnapshot expected)
        {
            using var document = JsonDocument.Parse(raw);
            var execution = document.RootElement.GetProperty("turns")[index].GetProperty("execution");
            if (!execution.TryGetProperty("claudeContextCompaction", out var receipt)) return false;
            return receipt.GetProperty("nativeSessionId").GetString() == expected.NativeSessionId &&
                receipt.GetProperty("nativeBoundaryId").GetString() == expected.NativeBoundaryId &&
                receipt.GetProperty("observedAt").GetDateTimeOffset() == expected.ObservedAt &&
                (expected.PostTokens is { } count ? receipt.GetProperty("postTokens").GetInt64() == count
                    : !receipt.TryGetProperty("postTokens", out var tokens) || tokens.ValueKind == JsonValueKind.Null);
        }
        static bool NoReceipt(string raw)
        {
            using var document = JsonDocument.Parse(raw);
            return document.RootElement.GetProperty("turns").EnumerateArray().All(turn =>
                !turn.TryGetProperty("execution", out var execution) || execution.ValueKind == JsonValueKind.Null ||
                !execution.TryGetProperty("claudeContextCompaction", out _));
        }
    }
}
