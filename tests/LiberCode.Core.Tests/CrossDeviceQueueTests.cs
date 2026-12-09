using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CrossDeviceQueueTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("libercode-cross-device-receipts-");
    private static readonly CrossDeviceQueueScope Scope = new("verified-account", "local-workspace", "shared-draft", "immutable-revision");
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private readonly Clock _clock = new();
    private SqliteOrchestrationEngine Open() => new(Path.Combine(_dir.FullName, "test.sqlite"));

    [Fact]
    public async Task TwoDisconnectedClaimantsGetOneFencedReservationAndOnlyNeverStartedCanBeReclaimed()
    {
        using var hostA = Open();
        using var hostB = Open();
        var a = hostA.OpenCrossDeviceQueue(_clock);
        var b = hostB.OpenCrossDeviceQueue(_clock);
        var id = Guid.NewGuid();
        Assert.Equal(CrossDeviceQueueState.Queued, a.Enqueue(Scope, id).State);
        using var ready = new Barrier(2);
        CrossDeviceQueueLease? Claim(SqliteCrossDeviceQueue queue, string client)
        {
            if (!ready.SignalAndWait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            return queue.Reserve(Scope, id, client, Deadline);
        }
        var initial = Assert.Single((await Task.WhenAll(Task.Run(() => Claim(a, "a")),
            Task.Run(() => Claim(b, "b")))).OfType<CrossDeviceQueueLease>());
        Assert.Equal(CrossDeviceQueueState.Reserved, a.Read(Scope, id)!.State);
        _clock.Advance(Deadline);
        Assert.Equal(CrossDeviceQueueState.Queued, b.Read(Scope, id)!.State);
        var takeover = Assert.IsType<CrossDeviceQueueLease>(b.Reserve(Scope, id, "reconnect", Deadline));
        Assert.NotEqual(initial.Token, takeover.Token);
        Assert.False(a.TryBegin(Scope, initial, Deadline));
        Assert.False(a.TryRelease(Scope, initial));
        Assert.True(b.TryBegin(Scope, takeover, Deadline));
        Assert.False(b.TryBegin(Scope, takeover, Deadline));
        Assert.False(b.TryRelease(Scope, takeover));
        Assert.False(a.TryComplete(Scope, initial, succeeded: true));
    }

    [Fact]
    public void ExactLeaseOwnerCanReconcileButDisconnectNeverReplaysAndStaleProgressDisappearsAfterReopen()
    {
        var id = Guid.NewGuid();
        CrossDeviceQueueLease lease;
        using (var first = Open())
        {
            var queue = first.OpenCrossDeviceQueue(_clock);
            queue.Enqueue(Scope, id);
            lease = Assert.IsType<CrossDeviceQueueLease>(queue.Reserve(Scope, id, "a", Deadline));
            Assert.True(queue.TryBegin(Scope, lease, Deadline));
            Assert.Equal(CrossDeviceQueueState.InFlight, queue.Read(Scope, id)!.State);
        }
        _clock.Advance(Deadline);
        using var newHost = Open();
        var reopened = newHost.OpenCrossDeviceQueue(_clock);
        Assert.Equal(CrossDeviceQueueState.Uncertain, reopened.Read(Scope, id)!.State);
        Assert.Null(reopened.Reserve(Scope, id, "b", Deadline));
        Assert.Equal(CrossDeviceQueueState.Uncertain, reopened.Enqueue(Scope, id).State);
        Assert.False(reopened.TryComplete(Scope, lease with { ClientId = "b" }, succeeded: true));
        Assert.True(reopened.TryComplete(Scope, lease, succeeded: false));
        Assert.False(reopened.TryComplete(Scope, lease, succeeded: true));
        Assert.Equal(CrossDeviceQueueState.Failed, reopened.Enqueue(Scope, id).State);
        Assert.Null(reopened.Reserve(Scope, id, "a", Deadline));
    }

    [Fact]
    public void NoPostOrReceiptCanCrossAccountWorkspaceDraftOrRevisionEvenWithAnExactLease()
    {
        using var host = Open();
        var queue = host.OpenCrossDeviceQueue(_clock);
        var id = Guid.NewGuid();
        queue.Enqueue(Scope, id);
        var claim = Assert.IsType<CrossDeviceQueueLease>(queue.Reserve(Scope, id, "client", Deadline));
        foreach (var foreign in new[] { Scope with { Account = "foreign" }, Scope with { Workspace = "foreign" },
                     Scope with { Draft = "foreign" }, Scope with { Revision = "foreign" } })
        {
            Assert.Null(queue.Read(foreign, id));
            Assert.Null(queue.Reserve(foreign, id, "client", Deadline));
            Assert.False(queue.TryBegin(foreign, claim, Deadline));
            Assert.False(queue.TryRelease(foreign, claim));
            Assert.False(queue.TryComplete(foreign, claim, succeeded: true));
        }
        Assert.True(queue.TryRelease(Scope, claim));
        Assert.Equal(CrossDeviceQueueState.Queued, queue.Enqueue(Scope, id).State);
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delay) => _now += delay;
    }

    public void Dispose()
    {
        SqliteConnection.ClearPool(new SqliteConnection($"Data Source={Path.Combine(_dir.FullName, "test.sqlite")};Cache=Shared"));
        _dir.Delete(recursive: true);
    }
}
