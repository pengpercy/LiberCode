using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarSettleUndoPersistenceTests
{
    private static readonly ModelSelection Selection = new("fixture-codex", ProviderDriverKind.Codex, "fixture", "");
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 7, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Deadline = new(2099, 1, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void RestoresExactPinnedRankAndFutureSnoozeOnceThroughIndependentConnection()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-settle-undo-core-");
        try
        {
            var path = Path.Combine(directory.FullName, "workspace.sqlite");
            using var owner = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var (thread, prior, neighbor, neighborState) = CreatePinnedFixture(owner);

            var receipt = Assert.IsType<SidebarSettleUndoReceipt>(
                owner.TrySettleSidebarThreadWithUndo(thread, prior, Now));
            Assert.Equal(prior, receipt.Previous);
            var settled = peer.ReadThreadUiStates()[thread.ThreadId];
            Assert.Equal(receipt.Settled, settled);
            Assert.True(settled.IsSettled);
            Assert.False(settled.IsPinned);
            Assert.Null(settled.SnoozedUntil);
            Assert.Equal(neighborState, peer.ReadThreadUiStates()[neighbor.ThreadId]);

            Assert.Equal(prior, peer.TryUndoSidebarSettle(receipt, Now.AddSeconds(1)));
            Assert.Null(owner.TryUndoSidebarSettle(receipt, Now.AddSeconds(2)));
            var stored = owner.ReadThreadUiStates();
            Assert.Equal(prior, stored[thread.ThreadId]);
            Assert.Equal(Deadline, stored[thread.ThreadId].SnoozedUntil);
            Assert.Equal(17, stored[thread.ThreadId].SortIndex);
            Assert.Equal(neighborState, stored[neighbor.ThreadId]);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void StaleReceiptDoesNotOverwritePeerRankSameStateResettleOrExpiredSnooze()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-settle-stale-core-");
        try
        {
            var path = Path.Combine(directory.FullName, "workspace.sqlite");
            using var owner = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var (thread, prior, neighbor, neighborState) = CreatePinnedFixture(owner);
            var first = Assert.IsType<SidebarSettleUndoReceipt>(
                owner.TrySettleSidebarThreadWithUndo(thread, prior, Now));

            var peerRank = first.Settled with { SortIndex = 19 };
            peer.WriteThreadUiStates([new(thread.ThreadId, peerRank)]);
            Assert.Null(owner.TryUndoSidebarSettle(first, Now.AddSeconds(1)));
            Assert.Equal(peerRank, owner.ReadThreadUiStates()[thread.ThreadId]);

            var repeatedAt = Now.AddSeconds(2);
            peer.WriteThreadUiStates([new(thread.ThreadId, prior)]);
            var second = Assert.IsType<SidebarSettleUndoReceipt>(
                peer.TrySettleSidebarThreadWithUndo(thread, prior, repeatedAt));
            Assert.Equal(prior, owner.TryUndoSidebarSettle(second, repeatedAt));
            var third = Assert.IsType<SidebarSettleUndoReceipt>(
                owner.TrySettleSidebarThreadWithUndo(thread, prior, repeatedAt));
            Assert.Equal(repeatedAt, third.Settled.SettledAt);
            Assert.Equal(second.Settled, third.Settled);
            Assert.Null(peer.TryUndoSidebarSettle(second, repeatedAt));
            Assert.Equal(third.Settled, peer.ReadThreadUiStates()[thread.ThreadId]);

            // A generic writer may restore its old snapshot without using
            // the typed settle API. Byte-identical sidebar state cannot rearm Undo.
            peer.WriteThreadUiStates([new(thread.ThreadId, prior)]);
            peer.WriteThreadUiStates([new(thread.ThreadId, third.Settled)]);
            Assert.Equal(third.Settled, owner.ReadThreadUiStates()[thread.ThreadId]);
            Assert.Null(owner.TryUndoSidebarSettle(third, repeatedAt));

            peer.WriteThreadUiStates([new(thread.ThreadId, prior)]);
            var fresh = Assert.IsType<SidebarSettleUndoReceipt>(
                peer.TrySettleSidebarThreadWithUndo(thread, prior, repeatedAt));
            Assert.Null(owner.TryUndoSidebarSettle(fresh, Deadline));
            var stored = owner.ReadThreadUiStates();
            Assert.Equal(fresh.Settled, stored[thread.ThreadId]);
            Assert.Equal(prior, owner.TryUndoSidebarSettle(fresh, repeatedAt));
            Assert.Equal(neighborState, stored[neighbor.ThreadId]);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static (ThreadRecord Source, ThreadUiState Prior, ThreadRecord Neighbor, ThreadUiState NeighborState)
        CreatePinnedFixture(SqliteOrchestrationEngine store)
    {
        const string project = "local-settle-project";
        var source = store.CreateThread(project, "Local project", "Snoozed pinned source", Selection) with { IsPinned = true };
        var neighbor = store.CreateThread(project, "Local project", "Unaffected pinned neighbor", Selection) with { IsPinned = true };
        var prior = new ThreadUiState(true, false, false, Deadline, true, 17, null, null);
        var neighborState = new ThreadUiState(true, false, false, null, true, 23, null, null);
        store.WriteThreadUiStates([new(source.ThreadId, prior), new(neighbor.ThreadId, neighborState)]);
        return (source, prior, neighbor, neighborState);
    }
}
