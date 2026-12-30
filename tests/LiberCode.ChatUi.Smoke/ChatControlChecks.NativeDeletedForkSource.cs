using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen EventSink.test.ts:33: a fork prepared before source deletion
    // must not publish a target on either attempt. No agent or external work.
    internal static void NativeDeletedForkSource()
    {
        using var directory = new TempInspectorFindDirectory();
        var database = Path.Combine(directory.Root.FullName, "fork-source-fixture.db");
        using var sqlite = new SqliteOrchestrationEngine(database);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var memory = new InMemoryOrchestrationEngine();
        const string removedProject = "fixture-deleted-source-project", peerProject = "fixture-independent-peer";
        const string sourceText = "Revoked local inherited fixture history";
        const string peerText = "Independent untouched fixture history";

        (ThreadRecord Source, ChatTurnRecord Turn, ThreadRecord Peer) Seed(IOrchestrationEngine engine)
        {
            var created = engine.CreateThread(removedProject, "Deleted source", "Source", Selection);
            var turn = engine.AppendTurn(created.ThreadId, "Prepare ordinary response fork", sourceText, Selection);
            var peer = engine.CreateThread(peerProject, "Peer", "Independent", Selection);
            engine.AppendTurn(peer.ThreadId, "Peer request", peerText, Selection);
            return (engine.GetThread(created.ThreadId)!, turn, engine.GetThread(peer.ThreadId)!);
        }

        static string Snapshot(ThreadRecord thread) =>
            JsonSerializer.Serialize(thread, LiberCodeJsonContext.Default.ThreadRecord);
        static bool ExactFork(ThreadRecord? fork, ThreadRecord source, ChatTurnRecord turn, string text) =>
            fork is { ForkedFrom: { } origin, Turns: [var inherited] } &&
            fork.ThreadId != source.ThreadId && origin.ThreadId == source.ThreadId && origin.TurnId == turn.TurnId &&
            fork.ProjectId == source.ProjectId && inherited.TurnId != turn.TurnId && inherited.IsInherited &&
            inherited.AssistantMarkdown == text && inherited.Execution is null;

        static (bool Missing, ThreadRecord? Created) TryFork(IOrchestrationEngine engine, ThreadRecord stale, ChatTurnRecord turn)
        {
            try { return (false, engine.ForkThread(stale, turn.TurnId, "Must refuse deleted source")); }
            catch (KeyNotFoundException error) when (error.Message == $"Thread not found: {stale.ThreadId}")
            { return (true, null); }
        }

        var durable = Seed(sqlite);
        var durablePeer = Snapshot(observer.GetThread(durable.Peer.ThreadId)!);
        var durablePeerEvents = observer.GetEvents(durable.Peer.ThreadId).ToArray();
        Require(durable.Source.Turns is [var originalDurable] && originalDurable.TurnId == durable.Turn.TurnId &&
            originalDurable.AssistantMarkdown == sourceText && observer.ListThreads().Count == 2,
            "isolated durable source and its independent peer exist before deletion");
        sqlite.DeleteThread(durable.Source.ThreadId);
        bool DurableNegative() => observer.GetThread(durable.Source.ThreadId) is null &&
            observer.GetEvents(durable.Source.ThreadId).Count == 0 &&
            observer.ListThreads() is [var only] && only.ThreadId == durable.Peer.ThreadId && Snapshot(only) == durablePeer &&
            observer.GetEvents(durable.Peer.ThreadId).SequenceEqual(durablePeerEvents);
        var durableFirst = TryFork(sqlite, durable.Source, durable.Turn);
        var durableAgain = TryFork(sqlite, durable.Source, durable.Turn);
        Require(durableFirst is { Missing: true, Created: null } && durableAgain is { Missing: true, Created: null } &&
            DurableNegative(), "existing SQLite transaction rejects repeated stale fork with independent reader and no target");

        var cached = Seed(memory);
        var peerImage = Snapshot(cached.Peer);
        var peerEvents = memory.GetEvents(cached.Peer.ThreadId).ToArray();
        Require(cached.Source.Turns is [var originalMemory] && originalMemory.TurnId == cached.Turn.TurnId &&
            originalMemory.AssistantMarkdown == sourceText && memory.ListThreads().Count == 2 &&
            ReferenceEquals(memory.GetThread(cached.Source.ThreadId), cached.Source),
            "actual memory engine caches an existing source and exact independent peer");
        // This is only a newly allocated fixture engine, never a real project.
        memory.DeleteProject(removedProject);
        bool MemoryPeer() => ReferenceEquals(memory.GetThread(cached.Peer.ThreadId), cached.Peer) &&
            Snapshot(memory.GetThread(cached.Peer.ThreadId)!) == peerImage &&
            memory.GetEvents(cached.Peer.ThreadId).SequenceEqual(peerEvents);
        Require(memory.GetThread(cached.Source.ThreadId) is null && memory.GetEvents(cached.Source.ThreadId).Count == 0 &&
            memory.ListThreads() is [var onlyMemory] && onlyMemory.ThreadId == cached.Peer.ThreadId && MemoryPeer() && DurableNegative(),
            "actual memory deletion removed exact source before either stale fork while peer and durable contrast remain unchanged");
        Console.WriteLine("Native deleted fork source preflight: isolated SQLite rejects twice; deleted memory source and exact independent peer observed.");

        var first = TryFork(memory, cached.Source, cached.Turn);
        var again = TryFork(memory, cached.Source, cached.Turn);
        if (first.Created is { } firstOrphan && again.Created is { } secondOrphan && firstOrphan.ThreadId != secondOrphan.ThreadId &&
            ExactFork(firstOrphan, cached.Source, cached.Turn, sourceText) && ExactFork(secondOrphan, cached.Source, cached.Turn, sourceText) &&
            ReferenceEquals(memory.GetThread(firstOrphan.ThreadId), firstOrphan) && ReferenceEquals(memory.GetThread(secondOrphan.ThreadId), secondOrphan) &&
            memory.GetEvents(firstOrphan.ThreadId) is [{ EventType: "thread.created" }] &&
            memory.GetEvents(secondOrphan.ThreadId) is [{ EventType: "thread.created" }] &&
            memory.ListThreads().Count == 3 && MemoryPeer() && DurableNegative())
            Console.WriteLine("Native deleted fork source OLD red: both stale memory requests recreated deleted history and published distinct target events.");
        Require(first is { Missing: true, Created: null } && again is { Missing: true, Created: null } &&
            memory.ListThreads() is [var surviving] && surviving.ThreadId == cached.Peer.ThreadId &&
            memory.GetThread(cached.Source.ThreadId) is null && memory.GetEvents(cached.Source.ThreadId).Count == 0 && MemoryPeer() && DurableNegative(),
            "repeated stale memory fork must refuse the deleted source without publishing a target or events");

        // A current existing source must still fork normally, and stale caller
        // metadata must not override a subsequently tightened runtime mode.
        foreach (var engine in new IOrchestrationEngine[] { memory, sqlite })
        {
            var source = engine.CreateThread("fixture-fresh-source", "Fresh", "Fresh ordinary source", Selection);
            var turn = engine.AppendTurn(source.ThreadId, "Fresh ordinary request", "Fresh ordinary reply", Selection);
            var stale = engine.GetThread(source.ThreadId)!;
            Require(stale.RuntimeMode == RuntimeMode.Auto, "fresh source begins with existing ordinary default runtime mode");
            var tightened = engine.SetRuntimeMode(source.ThreadId, RuntimeMode.ApprovalRequired);
            Require(tightened.RuntimeMode == RuntimeMode.ApprovalRequired && stale.RuntimeMode == RuntimeMode.Auto,
                "current source has a newer stricter runtime mode than the caller snapshot");
            var currentImage = Snapshot(tightened);
            var currentEvents = engine.GetEvents(source.ThreadId).ToArray();
            var fork = engine.ForkThread(stale, turn.TurnId, "Fresh inherited fork");
            Require(ExactFork(fork, tightened, turn, "Fresh ordinary reply") &&
                fork.RuntimeMode == RuntimeMode.ApprovalRequired && fork.Selection == tightened.Selection &&
                Snapshot(engine.GetThread(source.ThreadId)!) == currentImage && engine.GetEvents(source.ThreadId).SequenceEqual(currentEvents) &&
                Snapshot(engine.GetThread(fork.ThreadId)!) == Snapshot(fork),
                "ordinary fresh fork uses exact current source, preserves tighter authority and leaves source untouched");
            if (ReferenceEquals(engine, sqlite))
                Require(Snapshot(observer.GetThread(fork.ThreadId)!) == Snapshot(fork) &&
                    Snapshot(observer.GetThread(source.ThreadId)!) == currentImage && observer.GetEvents(source.ThreadId).SequenceEqual(currentEvents),
                    "independent SQLite reader sees exact unchanged current source and newly inherited target");
        }
        Require(MemoryPeer() && Snapshot(observer.GetThread(durable.Peer.ThreadId)!) == durablePeer &&
            observer.GetEvents(durable.Peer.ThreadId).SequenceEqual(durablePeerEvents) &&
            memory.GetThread(cached.Source.ThreadId) is null && observer.GetThread(durable.Source.ThreadId) is null,
            "fresh positive control cannot restore removed sources or change independent peers");
        Console.WriteLine("Native deleted fork source accepted: repeated deleted memory and SQLite sources refuse, fresh current inherited forks preserve stricter mode and peers.");
    }
}
