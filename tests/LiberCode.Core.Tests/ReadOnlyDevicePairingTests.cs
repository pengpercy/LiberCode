using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ReadOnlyDevicePairingTests
{
    private static readonly GuestThreadScope Scope = new(ReadOnlyDevicePairing.LocalEnvironmentId, "project-one", "thread-one");
    private const string Device = "device-one";

    [Fact]
    public void OwnerChallengeAndCredentialHaveDifferentPurposesAndBindExactScope()
    {
        var policy = New();
        Assert.False(policy.Authorize(Device, Scope, new string('0', 64)));
        Assert.Null(policy.Begin(Device, Scope with { EnvironmentId = "other" }));
        Assert.Null(policy.Begin("*", Scope));
        var challenge = Assert.IsType<PairingChallenge>(policy.Begin(Device, Scope));
        Assert.DoesNotContain(challenge.Secret, challenge.ToString());
        Assert.True(Assert.Single(policy.List()).IsPending);
        Assert.False(policy.Authorize(Device, Scope, challenge.Secret));
        Assert.Null(policy.Begin(Device, Scope));
        Assert.Null(policy.Redeem("device-two", Scope, challenge.Secret));
        Assert.Null(policy.Redeem(Device, Scope with { ProjectId = "project-two" }, challenge.Secret));
        Assert.Null(policy.Redeem(Device, Scope with { ThreadId = "thread-two" }, challenge.Secret));
        Assert.Null(policy.Redeem(Device, Scope, new string('Z', 64)));
        var credential = Assert.IsType<PairingCredential>(policy.Redeem(Device, Scope, challenge.Secret));
        Assert.DoesNotContain(credential.Secret, credential.ToString());
        Assert.False(Assert.Single(policy.List()).IsPending);
        Assert.Null(policy.Redeem(Device, Scope, challenge.Secret));
        Assert.False(policy.Authorize(Device, Scope, challenge.Secret));
        Assert.False(policy.Authorize(Device.ToUpperInvariant(), Scope, credential.Secret));
        Assert.False(policy.Authorize(Device, Scope with { EnvironmentId = "other" }, credential.Secret));
        Assert.False(policy.Authorize(Device, Scope with { ProjectId = "project-two" }, credential.Secret));
        Assert.False(policy.Authorize(Device, Scope with { ThreadId = "thread-two" }, credential.Secret));
        Assert.True(policy.Authorize(Device, Scope, credential.Secret));
        Assert.True(policy.Authorize(Device, Scope, credential.Secret)); // authenticated reconnect
        Assert.False(New().Authorize(Device, Scope, credential.Secret)); // no persistence
        Assert.True(policy.Revoke(Device, Scope));
        Assert.False(policy.Authorize(Device, Scope, credential.Secret));
        Assert.Empty(policy.List());
        var next = policy.Begin(Device, Scope)!;
        Assert.Null(policy.Redeem(Device, Scope, challenge.Secret));
        Assert.NotNull(policy.Redeem(Device, Scope, next.Secret));
    }

    [Fact]
    public async Task ConcurrentRedemptionCanOnlyProduceOneCredential()
    {
        var policy = New();
        var challenge = policy.Begin(Device, Scope)!;
        var results = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => policy.Redeem(Device, Scope, challenge.Secret))));
        Assert.Single(results.OfType<PairingCredential>());
    }

    [Fact]
    public void ExpiryIsExclusiveAndNotExtendedByAWallClockRollback()
    {
        var time = new PairClock();
        var policy = New(time);
        var challenge = policy.Begin(Device, Scope)!;
        time.Advance(ReadOnlyDevicePairing.ChallengeLifetime);
        Assert.Null(policy.Redeem(Device, Scope, challenge.Secret));
        var next = policy.Begin(Device, Scope)!;
        var credential = policy.Redeem(Device, Scope, next.Secret)!;
        time.Advance(ReadOnlyDevicePairing.GrantLifetime);
        time.Wall = credential.ExpiresAt.AddSeconds(-1);
        Assert.False(policy.Authorize(Device, Scope, credential.Secret));
        Assert.Empty(policy.List());
    }

    [Fact]
    public void RemovedRegistrationInvalidatesTheGrantAndRestorationDoesNotReviveIt()
    {
        var registered = true;
        var policy = new ReadOnlyDevicePairing(scope => registered && scope == Scope);
        var challenge = policy.Begin(Device, Scope)!;
        var credential = policy.Redeem(Device, Scope, challenge.Secret)!;
        registered = false;
        Assert.False(policy.Authorize(Device, Scope, credential.Secret));
        registered = true;
        Assert.False(policy.Authorize(Device, Scope, credential.Secret));
    }

    [Fact]
    public void OutstandingRequestsAreBoundedAndRevokingPendingDoesNotActivateIt()
    {
        var policy = New();
        var challenge = policy.Begin(Device, Scope)!;
        for (var i = 0; i < 31; i++) Assert.NotNull(policy.Begin($"another-{i}", Scope));
        Assert.Null(policy.Begin("exceeded", Scope));
        Assert.True(policy.Revoke(Device, Scope));
        Assert.Null(policy.Redeem(Device, Scope, challenge.Secret));
        Assert.NotNull(policy.Begin("new-device", Scope));
    }

    private static ReadOnlyDevicePairing New(TimeProvider? time = null) => new(scope => scope == Scope, time);
    private sealed class PairClock : TimeProvider
    {
        public DateTimeOffset Wall = DateTimeOffset.UnixEpoch.AddDays(365);
        private long _ticks;
        public override DateTimeOffset GetUtcNow() => Wall;
        public override long GetTimestamp() => _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(TimeSpan duration) { Wall += duration; _ticks += duration.Ticks; }
    }
}
