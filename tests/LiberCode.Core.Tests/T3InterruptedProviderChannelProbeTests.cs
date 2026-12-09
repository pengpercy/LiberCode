using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3InterruptedProviderChannelProbeTests
{
    [Fact] // Frozen maintenanceResolver.test.ts:1304 (read-only version cache counterpart)
    public async Task InterruptedObservationCanRetryAndWaiterOutlivesRetryInitiator()
    {
        var cache = new ProviderModelVersionCache();
        var key = new ProviderModelChannelKey("/opt/homebrew", "fixture", false);
        var known = new Version(2, 0, 0);
        var first = new TaskCompletionSource<ProviderModelVersionObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = new TaskCompletionSource<ProviderModelVersionObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookups = 0;
        Task<ProviderModelVersionObservation> Lookup() => ++lookups == 1 ? first.Task : retry.Task;

        var interrupted = cache.GetAsync(key, Lookup);
        first.SetCanceled();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => interrupted);

        using var stopInitiator = new CancellationTokenSource();
        var initiator = cache.GetAsync(key, Lookup, stopInitiator.Token);
        var waiter = cache.GetAsync(key, Lookup);
        Assert.Equal(2, lookups);
        stopInitiator.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => initiator);
        Assert.False(waiter.IsCompleted);

        retry.SetResult(new(true, known));
        Assert.Equal(known, await waiter);
        Assert.Equal(known, await cache.GetAsync(key, Lookup));
        Assert.Equal(2, lookups);
    }
}
