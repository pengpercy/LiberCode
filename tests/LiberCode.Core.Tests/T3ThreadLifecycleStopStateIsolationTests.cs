using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ThreadLifecycleStopStateIsolationTests
{
    [Theory]
    [InlineData("thread-a", "thread-b")]
    [InlineData("thread-b", "thread-a")]
    public void FinishingOnePendingMarkerLeavesTheOtherThreadsMarkerUntouched(string first, string second)
    {
        var state = new ComposerRunStopState();
        var firstRun = new object();
        var secondRun = new object();
        // These entries are pure state markers, not CancellationTokenSources.
        Assert.True(state.TryRequest(first, firstRun, firstRun, isFinalizing: false));
        Assert.True(state.TryRequest(second, secondRun, secondRun, isFinalizing: false));
        Assert.True(state.IsStopping(first, firstRun));
        Assert.True(state.IsStopping(second, secondRun));

        Assert.False(state.Complete(second, firstRun, secondRun));
        Assert.True(state.Complete(first, firstRun));
        Assert.False(state.IsStopping(first, firstRun));
        Assert.True(state.IsStopping(second, secondRun));

        Assert.True(state.Complete(second, secondRun));
        Assert.False(state.IsStopping(second, secondRun));
    }
}
