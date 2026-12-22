using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarBulkSettleUndoPersistenceTests
{
    private static readonly ModelSelection Selection = new("fixture-codex", ProviderDriverKind.Codex, "fixture", "");
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 7, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoresLiveSnoozeOnceDespitePeerReopenOrEqualStateAba(bool aba)
    {
        using var f = new Fixture();
        var receipt = f.Apply();
        var rows = f.Peer.ReadThreadUiStates();
        Assert.All(receipt.Applied.Keys, id =>
        {
            Assert.True(rows[id].IsSettled);
            Assert.False(rows[id].IsPinned);
            Assert.Null(rows[id].SnoozedUntil);
        });

        var peerState = rows[f.Pin.ThreadId] with { IsSettled = false, SettledAt = null };
        f.Peer.WriteThreadUiStates([new(f.Pin.ThreadId, peerState)]);
        if (aba)
        {
            peerState = rows[f.Pin.ThreadId];
            f.Peer.WriteThreadUiStates([new(f.Pin.ThreadId, peerState)]);
        }

        Assert.Empty(f.Peer.TryUndoSidebarBulkSettle(receipt, f.Ids, f.Clock));
        var restored = f.Store.TryUndoSidebarBulkSettle(receipt, f.Ids, f.Clock);
        Assert.Equal(f.Snoozed, Assert.Single(restored).Value);
        rows = f.Peer.ReadThreadUiStates();
        Assert.Equal(peerState, rows[f.Pin.ThreadId]);
        Assert.Equal(f.Snoozed, rows[f.Sleep.ThreadId]);
        Assert.Equal(f.NeighborState, rows[f.Neighbor.ThreadId]);
        Assert.Empty(f.Store.TryUndoSidebarBulkSettle(receipt, f.Ids, f.Clock));
    }

    [Fact]
    public void RestoresBothExactStatesWhenStillCurrent()
    {
        using var f = new Fixture();
        var receipt = f.Apply();
        var restored = f.Store.TryUndoSidebarBulkSettle(receipt, f.Ids, f.Clock);
        Assert.Equal(f.Pinned, restored[f.Pin.ThreadId]);
        Assert.Equal(f.Snoozed, restored[f.Sleep.ThreadId]);
    }

    [Fact]
    public void DeniedApplyDoesNotSettleAnyRow()
    {
        using var f = new Fixture();
        var newer = f.Snoozed with { SnoozedUntil = Now.AddHours(2) };
        f.Peer.WriteThreadUiStates([new(f.Sleep.ThreadId, newer)]);
        Assert.Null(f.Store.TrySettleSidebarThreadsWithUndo(f.Targets, f.Clock));
        Assert.Equal(f.Pinned, f.Peer.ReadThreadUiStates()[f.Pin.ThreadId]);
        Assert.Equal(newer, f.Peer.ReadThreadUiStates()[f.Sleep.ThreadId]);
    }

    [Theory]
    [InlineData("shelf")]
    [InlineData("order")]
    [InlineData("group")]
    public void ChangedShelfOrderOrGroupDocumentDeniesWholeRestore(string drift)
    {
        using var f = new Fixture();
        var receipt = f.Apply();
        if (drift == "shelf")
            f.Peer.WriteThreadUiStates([new(f.Neighbor.ThreadId, f.NeighborState with { SortIndex = 99 })]);
        else if (drift == "order")
            f.Peer.WriteSetting("sidebar.manualSettledOrder:" + f.Pin.ProjectId, "[]");
        else
            f.Peer.WriteSetting(SidebarActiveGroupDocument.Key,
                Assert.IsType<string>(SidebarActiveGroupDocument.SetEnabled(null, Guid.Empty, true)));
        Assert.Empty(f.Store.TryUndoSidebarBulkSettle(receipt, f.Ids, f.Clock));
        foreach (var row in receipt.Applied)
            Assert.Equal(row.Value, f.Peer.ReadThreadUiStates()[row.Key]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExpiredOrRescheduledTargetCannotUndoEvenThoughIndependentPinRestores(bool expired)
    {
        using var f = new Fixture();
        var receipt = f.Apply();
        var expected = receipt.Applied[f.Sleep.ThreadId];
        if (expired)
            f.Clock.Now = f.Snoozed.SnoozedUntil!.Value;
        else
        {
            expected = f.Snoozed with { SnoozedUntil = Now.AddHours(2) };
            f.Peer.WriteThreadUiStates([new(f.Sleep.ThreadId, expected)]);
        }
        var restored = Assert.Single(f.Store.TryUndoSidebarBulkSettle(receipt, f.Ids, f.Clock));
        Assert.Equal(f.Pin.ThreadId, restored.Key);
        Assert.Equal(f.Pinned, restored.Value);
        Assert.Equal(expected, f.Peer.ReadThreadUiStates()[f.Sleep.ThreadId]);
    }

    [Fact]
    public void PeerTargetCannotBeDisplacedFromNewPinRank()
    {
        using var f = new Fixture();
        var receipt = f.Apply();
        var repinned = f.Pinned;
        f.Peer.WriteThreadUiStates([new(f.Sleep.ThreadId, repinned)]);
        Assert.Empty(f.Store.TryUndoSidebarBulkSettle(receipt, f.Ids, f.Clock));
        Assert.Equal(repinned, f.Peer.ReadThreadUiStates()[f.Sleep.ThreadId]);
        Assert.Equal(receipt.Applied[f.Pin.ThreadId], f.Peer.ReadThreadUiStates()[f.Pin.ThreadId]);
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = SidebarBulkSettleUndoPersistenceTests.Now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-bulk-settle-core-");
        public Fixture()
        {
            var path = Path.Combine(_directory.FullName, "fixture.db");
            Store = new(path);
            Peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Pin = Store.CreateThread("p", "Fixture", "Pin", Selection) with { IsPinned = true };
            Sleep = Store.CreateThread("p", "Fixture", "Sleep", Selection);
            Neighbor = Store.CreateThread("p", "Fixture", "Neighbor", Selection);
            Store.WriteThreadUiStates([new(Pin.ThreadId, Pinned), new(Sleep.ThreadId, Snoozed),
                new(Neighbor.ThreadId, NeighborState)]);
        }
        public SqliteOrchestrationEngine Store { get; }
        public SqliteOrchestrationEngine Peer { get; }
        public TestClock Clock { get; } = new();
        public ThreadRecord Pin { get; }
        public ThreadRecord Sleep { get; }
        public ThreadRecord Neighbor { get; }
        public ThreadUiState Pinned { get; } = new(true, false, false, null, false, 17, null, null);
        public ThreadUiState Snoozed { get; } = new(false, false, false, Now.AddMinutes(1), false, 5, null, null);
        public ThreadUiState NeighborState { get; } = new(false, false, false, null, false, 11, null, null);
        public IReadOnlyList<(ThreadRecord, ThreadUiState)> Targets => [(Pin, Pinned), (Sleep, Snoozed)];
        public IReadOnlySet<string> Ids => new HashSet<string>(StringComparer.Ordinal) { Pin.ThreadId, Sleep.ThreadId };
        public SidebarBulkSettleUndoReceipt Apply() =>
            Assert.IsType<SidebarBulkSettleUndoReceipt>(Store.TrySettleSidebarThreadsWithUndo(Targets, Clock));
        public void Dispose()
        {
            Peer.Dispose();
            Store.Dispose();
            _directory.Delete(recursive: true);
        }
    }
}
