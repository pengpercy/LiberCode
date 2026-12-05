using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerRunStopStateTests
{
    [Fact]
    public void RepeatedOrStaleStopCannotCancelAnotherGeneration()
    {
        var state = new ComposerRunStopState();
        var a = new object();
        var b = new object();

        Assert.False(state.TryRequest("thread", a, b, isFinalizing: false));
        Assert.True(state.TryRequest("thread", a, a, isFinalizing: false));
        Assert.False(state.TryRequest("thread", a, a, isFinalizing: false));
        Assert.True(state.IsStopping("thread", a));
        Assert.False(state.IsStopping("thread", b));
        Assert.False(state.IsStopping("other", a));
        Assert.True(state.TryRequest("thread", b, b, isFinalizing: false));
        Assert.False(state.Complete("thread", a));
        Assert.True(state.IsStopping("thread", b));
        Assert.False(state.SuppressesSend("thread"));
    }

    [Fact]
    public void DelayedCompletionDoesNotInstallSendGuardOverANewerActiveRun()
    {
        var state = new ComposerRunStopState();
        var stopped = new object();
        var newer = new object();
        Assert.True(state.TryRequest("thread", stopped, stopped, isFinalizing: false));
        Assert.False(state.Complete("thread", stopped, newer));
        Assert.False(state.IsStopping("thread", stopped));
        Assert.False(state.SuppressesSend("thread"));
    }

    [Fact]
    public void SettlementRejectsStopAndNormalCompletionDoesNotGuardSend()
    {
        var state = new ComposerRunStopState();
        var run = new object();

        Assert.False(state.TryRequest("thread", run, run, isFinalizing: true));
        Assert.False(state.IsStopping("thread", run));
        Assert.False(state.Complete("thread", run));
        Assert.False(state.SuppressesSend("thread"));
    }

    [Fact]
    public void LandedStopGuardIsPerThreadAndExpiresOnMonotonicTime()
    {
        var time = new FakeTimeProvider();
        var state = new ComposerRunStopState(time);
        var run = new object();
        Assert.True(state.TryRequest("thread", run, run, isFinalizing: false));
        time.Advance(30_000);
        Assert.False(state.SuppressesSend("thread")); // Provider is still stopping.
        Assert.True(state.Complete("thread", run));
        Assert.False(state.IsStopping("thread", run));
        Assert.True(state.SuppressesSend("thread"));
        Assert.False(state.SuppressesSend("other"));

        time.Advance(499);
        Assert.True(state.SuppressesSend("thread"));
        time.Advance(1);
        Assert.False(state.SuppressesSend("thread"));
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private long _elapsed;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _elapsed;
        public void Advance(long milliseconds) => _elapsed += milliseconds;
    }
}
