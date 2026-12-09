using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ProviderModelVersionCacheTests
{
    private static readonly ProviderModelChannelKey Key = new("/opt/homebrew", "fixture", false);
    private static readonly Version Known = new(2, 0, 0);
    private static readonly Version Newer = new(2, 1, 0);

    [Fact] // Frozen ProviderLatestVersions.test.ts:10.
    public async Task ConcurrentMissesShareOnlyTheSameHomebrewChannelKey()
    {
        var cache = new ProviderModelVersionCache(new Clock());
        var pending = new TaskCompletionSource<ProviderModelVersionObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookups = 0;
        Task<ProviderModelVersionObservation> Lookup() { lookups++; return pending.Task; }

        var own = cache.GetAsync(Key, Lookup);
        var waiter = cache.GetAsync(Key, Lookup);
        var anotherWaiter = cache.GetAsync(Key, Lookup);
        var anotherPrefix = cache.GetAsync(Key with { Prefix = "/usr/local" }, Lookup);
        var anotherPackage = cache.GetAsync(Key with { Package = "other-fixture" }, Lookup);
        var anotherArtifact = cache.GetAsync(Key with { IsCask = true }, Lookup);
        Assert.Equal(4, lookups);
        pending.SetResult(new(true, Known));

        Assert.All(await Task.WhenAll(own, waiter, anotherWaiter, anotherPrefix, anotherPackage, anotherArtifact),
            version => Assert.Equal(Known, version));
    }

    [Fact] // Frozen ProviderLatestVersions.test.ts:31.
    public async Task CancellingEitherWaiterDoesNotCancelSharedRefreshOrItsCachedResult()
    {
        var cache = new ProviderModelVersionCache(new Clock());
        var pending = new TaskCompletionSource<ProviderModelVersionObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookups = 0;
        Task<ProviderModelVersionObservation> Lookup() { lookups++; return pending.Task; }

        using var ownerCancellation = new CancellationTokenSource();
        using var otherCancellation = new CancellationTokenSource();
        var owner = cache.GetAsync(Key, Lookup, ownerCancellation.Token);
        var cancelledWaiter = cache.GetAsync(Key, Lookup, otherCancellation.Token);
        var waiter = cache.GetAsync(Key, Lookup);
        ownerCancellation.Cancel();
        otherCancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledWaiter);
        Assert.False(waiter.IsCompleted);
        pending.SetResult(new(true, Known));
        Assert.Equal(Known, await waiter);
        Assert.Equal(Known, await cache.GetAsync(Key, Lookup));
        Assert.Equal(1, lookups);
    }

    [Fact] // Frozen ProviderLatestVersions.test.ts:55; expiry uses the native TTL.
    public async Task FailedRefreshCanServeLastKnownVersionWithoutChangingTheNegativeCache()
    {
        var clock = new Clock();
        var cache = new ProviderModelVersionCache(clock);
        var responses = new ProviderModelVersionObservation[] { new(true, Known), new(true, null), new(true, Newer) };
        var lookups = 0;
        Task<ProviderModelVersionObservation> Lookup() => Task.FromResult(responses[lookups++]);

        Assert.Equal(Known, await cache.GetAsync(Key, Lookup));
        clock.Advance(TimeSpan.FromMinutes(60));
        Assert.Equal(Known, await cache.GetAsync(Key, Lookup, staleFallback: true));
        Assert.Null(await cache.GetAsync(Key, Lookup));
        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(Known, await cache.GetAsync(Key, Lookup, staleFallback: true));
        Assert.Equal(2, lookups);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(Newer, await cache.GetAsync(Key, Lookup, staleFallback: true));
        Assert.Equal(3, lookups);
    }

    [Fact]
    public async Task UnconfirmedProvenanceNeverReturnsOrReusesAnEarlierObservation()
    {
        var clock = new Clock();
        var cache = new ProviderModelVersionCache(clock);
        Assert.Equal(Known, await cache.GetAsync(Key, () => Task.FromResult(new ProviderModelVersionObservation(true, Known))));
        clock.Advance(TimeSpan.FromMinutes(60));
        Assert.Null(await cache.GetAsync(Key, () => Task.FromResult(default(ProviderModelVersionObservation)), staleFallback: true));
        Assert.Null(await cache.GetAsync(Key, () => Task.FromResult(new ProviderModelVersionObservation(true, null)), staleFallback: true));
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => _now;
        internal void Advance(TimeSpan elapsed) => _now += elapsed;
    }
}
