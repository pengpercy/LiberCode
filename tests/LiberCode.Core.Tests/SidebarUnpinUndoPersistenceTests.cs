using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarUnpinUndoPersistenceTests
{
    [Fact]
    public void FirstUnpinCannotRestoreOrRetireASecondExactUnpin()
    {
        var dir = Directory.CreateTempSubdirectory("lc-unpin-receipt-");
        try
        {
            var path = Path.Combine(dir.FullName, "fixture.db");
            using var owner = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var model = new ModelSelection("fixture-codex", ProviderDriverKind.Codex, "fixture", "");
            var thread = owner.CreateThread("fixture", "Fixture", "Primary", model) with { IsPinned = true };
            var other = owner.CreateThread("fixture", "Fixture", "Neighbor", model);
            var pinned = new ThreadUiState(true, false, false, null, false, 17, null, null);
            var neighbor = new ThreadUiState(false, false, false, null, false, 23, null, null);
            owner.WriteThreadUiStates([new(thread.ThreadId, pinned), new(other.ThreadId, neighbor)]);
            owner.WriteComposerDraft(other.ThreadId, "Neighbor draft");
            var first = Assert.IsType<SidebarUnpinUndoReceipt>(owner.TryUnpinSidebarThreadWithUndo(thread, pinned));
            Assert.Equal(pinned with { IsPinned = false }, peer.ReadThreadUiStates()[thread.ThreadId]);
            peer.WriteThreadUiStates([new(thread.ThreadId, pinned)]);
            var second = Assert.IsType<SidebarUnpinUndoReceipt>(peer.TryUnpinSidebarThreadWithUndo(thread, pinned));
            Assert.Equal(first.Unpinned, second.Unpinned);
            Assert.Null(owner.TryUndoSidebarUnpin(first));
            Assert.Equal(second.Unpinned, owner.ReadThreadUiStates()[thread.ThreadId]);
            Assert.Equal(pinned, peer.TryUndoSidebarUnpin(second));
            Assert.Null(owner.TryUndoSidebarUnpin(second));
            Assert.Equal(pinned, peer.ReadThreadUiStates()[thread.ThreadId]);
            Assert.Equal(neighbor, peer.ReadThreadUiStates()[other.ThreadId]);
            Assert.Equal("Neighbor draft", peer.ReadComposerDraft(other.ThreadId));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void LiveSnoozedUnpinRestoresTheExactPriorRankAndDeadlineOnce()
    {
        WithLiveSnoozedPin((owner, peer, thread, pinned, clock) =>
        {
            Assert.Null(owner.TryUnpinSidebarThreadWithUndo(thread, pinned));
            var receipt = Assert.IsType<SidebarUnpinUndoReceipt>(owner.TryUnpinSnoozedSidebarThreadWithUndo(thread, pinned, clock));
            Assert.Equal(pinned with { IsPinned = false }, peer.ReadThreadUiStates()[thread.ThreadId]);
            Assert.Null(peer.TryUndoSidebarUnpin(receipt));
            Assert.Equal(pinned, peer.TryUndoSnoozedSidebarUnpin(receipt, clock));
            Assert.Null(owner.TryUndoSnoozedSidebarUnpin(receipt, clock));
            Assert.Equal(pinned, owner.ReadThreadUiStates()[thread.ThreadId]);
        });
    }

    [Fact]
    public void ExpiredSnoozeCannotAcquireOrUseAnUnpinReceipt()
    {
        WithLiveSnoozedPin((owner, peer, thread, pinned, clock) =>
        {
            var deadline = pinned.SnoozedUntil!.Value;
            Assert.Null(owner.TryUnpinSnoozedSidebarThreadWithUndo(thread, pinned, new FixedClock(deadline)));
            Assert.Null(owner.TryUnpinSnoozedSidebarThreadWithUndo(thread, pinned,
                new ExpireOnCommitClock(clock.GetUtcNow(), deadline)));
            Assert.Equal(pinned, peer.ReadThreadUiStates()[thread.ThreadId]);

            var receipt = Assert.IsType<SidebarUnpinUndoReceipt>(owner.TryUnpinSnoozedSidebarThreadWithUndo(thread, pinned, clock));
            Assert.Null(peer.TryUndoSnoozedSidebarUnpin(receipt, new ExpireOnCommitClock(clock.GetUtcNow(), deadline)));
            Assert.Null(owner.TryUndoSnoozedSidebarUnpin(receipt, new FixedClock(deadline)));
            Assert.Equal(pinned with { IsPinned = false }, peer.ReadThreadUiStates()[thread.ThreadId]);
        });
    }

    [Fact]
    public void PeerRescheduleAndDeadlineAbaCannotBeOverwrittenByAnOldOffer()
    {
        WithLiveSnoozedPin((owner, peer, thread, pinned, clock) =>
        {
            var receipt = Assert.IsType<SidebarUnpinUndoReceipt>(owner.TryUnpinSnoozedSidebarThreadWithUndo(thread, pinned, clock));
            var rescheduled = receipt.Unpinned with { SnoozedUntil = pinned.SnoozedUntil!.Value.AddDays(1) };
            peer.WriteThreadUiStates([new(thread.ThreadId, rescheduled)]);
            Assert.Null(owner.TryUndoSnoozedSidebarUnpin(receipt, clock));
            Assert.Equal(rescheduled, owner.ReadThreadUiStates()[thread.ThreadId]);
            peer.WriteThreadUiStates([new(thread.ThreadId, receipt.Unpinned)]);
            Assert.Null(owner.TryUndoSnoozedSidebarUnpin(receipt, clock));
            Assert.Equal(receipt.Unpinned, owner.ReadThreadUiStates()[thread.ThreadId]);
        });
    }

    private static void WithLiveSnoozedPin(
        Action<SqliteOrchestrationEngine, SqliteOrchestrationEngine, ThreadRecord, ThreadUiState, FixedClock> action)
    {
        var dir = Directory.CreateTempSubdirectory("lc-snoozed-unpin-receipt-");
        try
        {
            var path = Path.Combine(dir.FullName, "fixture.db");
            using var owner = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var model = new ModelSelection("fixture-codex", ProviderDriverKind.Codex, "fixture", "");
            var thread = owner.CreateThread("fixture", "Fixture", "Primary", model) with { IsPinned = true };
            var other = owner.CreateThread("fixture", "Fixture", "Neighbor", model);
            var clock = new FixedClock(new DateTimeOffset(2040, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var pinned = new ThreadUiState(true, false, false, clock.GetUtcNow().AddHours(1), false, 17, null, null);
            var neighbor = new ThreadUiState(false, false, false, null, false, 23, null, null);
            owner.WriteThreadUiStates([new(thread.ThreadId, pinned), new(other.ThreadId, neighbor)]);
            owner.WriteComposerDraft(other.ThreadId, "Neighbor draft");
            action(owner, peer, thread, pinned, clock);
            Assert.Equal(neighbor, peer.ReadThreadUiStates()[other.ThreadId]);
            Assert.Equal("Neighbor draft", peer.ReadComposerDraft(other.ThreadId));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            dir.Delete(recursive: true);
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class ExpireOnCommitClock(DateTimeOffset before, DateTimeOffset deadline) : TimeProvider
    {
        private int _reads;

        public override DateTimeOffset GetUtcNow() => ++_reads == 1 ? before : deadline;
    }
}
