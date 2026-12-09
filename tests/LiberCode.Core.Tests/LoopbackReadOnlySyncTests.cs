using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LoopbackReadOnlySyncTests
{
    private static readonly GuestThreadScope Shared = new("environment:local", "project:one", "thread:one");
    private static readonly GuestThreadScope Other = new("environment:local", "project:one", "thread:other");
    private static string Secret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public async Task TwoAuthenticatedClientsReconnectAtIndependentPositionsAndSnapshotAfterReplayEviction()
    {
        var one = Secret();
        var two = Secret();
        var revoked = 0;
        var feed = new LoopbackReadOnlySyncFeed(Shared, [new("message:1", "approved display text")]);
        await using var server = LoopbackReadOnlySyncServer.Start(feed,
            (guest, scope, secret) => scope == Shared &&
                (guest == "first" && secret == one && Volatile.Read(ref revoked) == 0 || guest == "second" && secret == two),
            enabled: true);
        var first = new LoopbackReadOnlySyncClient(server.Endpoint, "first", Shared, one);
        var second = new LoopbackReadOnlySyncClient(server.Endpoint, "second", Shared, two);
        Assert.Equal(new[] { LoopbackSyncStatus.Snapshot, LoopbackSyncStatus.Snapshot },
            await Task.WhenAll(first.PullAsync(), second.PullAsync()));
        Assert.Equal("approved display text", first.Projection!.Rows["message:1"]);
        Assert.Equal(first.Projection.Stream, second.Projection!.Stream);
        Assert.Equal(0, second.Projection.Sequence);

        Assert.Equal(ProjectionIncrementDisposition.WrongStream, feed.Publish(Other, "foreign", "not shareable"));
        Assert.Equal(ProjectionIncrementDisposition.Applied, feed.Publish(Shared, "message:1", "approved edit"));
        // Every Pull opens a new authenticated TCP/TLS connection; second remains offline.
        Assert.Equal(LoopbackSyncStatus.Replay, await first.PullAsync());
        Assert.Equal("approved edit", first.Projection!.Rows["message:1"]);
        Assert.Equal("approved display text", second.Projection.Rows["message:1"]);
        Assert.Equal(ProjectionIncrementDisposition.Applied, feed.Publish(Shared, "message:1", null));
        Assert.Equal(LoopbackSyncStatus.Replay, await second.PullAsync());
        Assert.Equal(2, second.Projection!.Sequence);
        Assert.Empty(second.Projection.Rows);

        for (var i = 0; i < LoopbackReadOnlySyncFeed.ReplayCapacity + 2; i++)
            Assert.Equal(ProjectionIncrementDisposition.Applied, feed.Publish(Shared, "visible", i.ToString()));
        Assert.Equal(LoopbackSyncStatus.Snapshot, await first.PullAsync());
        Assert.Equal(LoopbackSyncStatus.Snapshot, await second.PullAsync());
        Assert.Equal(first.Projection!.Rows["visible"], second.Projection!.Rows["visible"]);
        Assert.DoesNotContain("foreign", first.Projection.Rows.Keys);

        Volatile.Write(ref revoked, 1);
        Assert.Equal(LoopbackSyncStatus.Denied, await first.PullAsync());
        Assert.Null(first.Projection);
        Assert.Equal(LoopbackSyncStatus.Replay, await second.PullAsync());
    }

    [Fact]
    public async Task OptInExactIdentityVersionAndServerPinAreRequired()
    {
        var secret = Secret();
        var authorizations = 0;
        var feed = new LoopbackReadOnlySyncFeed(Shared, [new("visible", "scope-bound")]);
        bool Authorize(string guest, GuestThreadScope scope, string token)
        {
            Interlocked.Increment(ref authorizations);
            return guest == "guest" && scope == Shared && token == secret;
        }
        Assert.Throws<InvalidOperationException>(() => LoopbackReadOnlySyncServer.Start(feed, Authorize));
        Assert.Equal(0, authorizations);
        await using var server = LoopbackReadOnlySyncServer.Start(feed, Authorize, enabled: true);
        var wrongPin = new LoopbackReadOnlySyncClient(server.Endpoint with { CertificateSha256 = new string('0', 64) }, "guest", Shared, secret);
        await Assert.ThrowsAnyAsync<AuthenticationException>(() => wrongPin.PullAsync());
        Assert.Equal(0, authorizations); // failed pin never submits the authentication material

        var otherThread = new LoopbackReadOnlySyncClient(server.Endpoint, "guest", Other, secret);
        Assert.Equal(LoopbackSyncStatus.Denied, await otherThread.PullAsync());
        Assert.Equal(0, authorizations); // feed rejects mismatched scope independent of authorizer
        Assert.Null(otherThread.Projection);

        foreach (var (guest, token) in new[] { ("not-the-device", secret), ("guest", Secret()) })
        {
            var refused = new LoopbackReadOnlySyncClient(server.Endpoint, guest, Shared, token);
            Assert.Equal(LoopbackSyncStatus.Denied, await refused.PullAsync());
            Assert.Null(refused.Projection);
        }

        var unsupported = new LoopbackReadOnlySyncClient(server.Endpoint, "guest", Shared, secret, [99]);
        Assert.Equal(LoopbackSyncStatus.VersionUnavailable, await unsupported.PullAsync());
        Assert.Null(unsupported.Projection);
        var supported = new LoopbackReadOnlySyncClient(server.Endpoint, "guest", Shared, secret, [99, 1]);
        Assert.Equal(LoopbackSyncStatus.Snapshot, await supported.PullAsync());
        Assert.Equal(1, supported.Projection!.ProtocolVersion);
    }

    [Fact]
    public async Task PairingChallengeIsNotReadAuthorityAndOnlyRedeemsInsideItsExactScope()
    {
        var challenge = Secret();
        var credential = Secret();
        var redeemed = 0;
        var feed = new LoopbackReadOnlySyncFeed(Shared, [new("allowed", "local note")]);
        await using var server = LoopbackReadOnlySyncServer.Start(feed,
            (guest, scope, secret) => guest == "guest" && scope == Shared && secret == credential && Volatile.Read(ref redeemed) == 1,
            enabled: true, redeem: (guest, scope, secret) =>
                guest == "guest" && scope == Shared && secret == challenge && Interlocked.CompareExchange(ref redeemed, 1, 0) == 0
                    ? credential : null);
        Assert.Null(await LoopbackReadOnlySyncClient.RedeemAsync(server.Endpoint, "guest", Other, challenge));
        Assert.Null(await LoopbackReadOnlySyncClient.RedeemAsync(server.Endpoint, "impostor", Shared, challenge));
        var challengeClient = new LoopbackReadOnlySyncClient(server.Endpoint, "guest", Shared, challenge);
        Assert.Equal(LoopbackSyncStatus.Denied, await challengeClient.PullAsync());
        var issued = await LoopbackReadOnlySyncClient.RedeemAsync(server.Endpoint, "guest", Shared, challenge);
        Assert.NotNull(issued);
        Assert.Null(await LoopbackReadOnlySyncClient.RedeemAsync(server.Endpoint, "guest", Shared, challenge));
        var paired = new LoopbackReadOnlySyncClient(server.Endpoint, "guest", Shared, issued!);
        Assert.Equal(LoopbackSyncStatus.Snapshot, await paired.PullAsync());
        Assert.Equal("local note", paired.Projection!.Rows["allowed"]);
    }

    [Fact]
    public async Task NewServerIdentitiesDoNotAcceptOldPinOrReuseCursor()
    {
        var secret = Secret();
        var firstFeed = new LoopbackReadOnlySyncFeed(Shared, [new("old", "approved old display")]);
        var server = LoopbackReadOnlySyncServer.Start(firstFeed, (_, _, token) => token == secret, enabled: true);
        var first = new LoopbackReadOnlySyncClient(server.Endpoint, "guest", Shared, secret);
        Assert.Equal(LoopbackSyncStatus.Snapshot, await first.PullAsync());
        await server.DisposeAsync();
        var secondFeed = new LoopbackReadOnlySyncFeed(Shared, [new("new", "approved new display")]);
        await using var second = LoopbackReadOnlySyncServer.Start(secondFeed, (_, _, token) => token == secret, enabled: true);
        Assert.NotEqual(server.Endpoint.CertificateSha256, second.Endpoint.CertificateSha256);
        var stale = new LoopbackReadOnlySyncClient(second.Endpoint with { CertificateSha256 = server.Endpoint.CertificateSha256 },
            "guest", Shared, secret);
        await Assert.ThrowsAnyAsync<AuthenticationException>(() => stale.PullAsync());
        var next = new LoopbackReadOnlySyncClient(second.Endpoint, "guest", Shared, secret);
        Assert.Equal(LoopbackSyncStatus.Snapshot, await next.PullAsync());
        Assert.NotEqual(first.Projection!.Stream, next.Projection!.Stream);
        Assert.DoesNotContain("old", next.Projection.Rows.Keys);
    }
}
