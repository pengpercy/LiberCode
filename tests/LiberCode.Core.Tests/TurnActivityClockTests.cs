using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TurnActivityClockTests
{
    [Fact]
    public void ActivityStartsOnAcceptanceAndReadsMonotonicElapsedAcrossMinuteBoundary()
    {
        var source = new TestTimeProvider();
        source.Advance(8_000); // Still queued, before the activity clock has been created.
        var activity = new TurnActivityClock(source);
        Assert.Equal(0, activity.ElapsedMilliseconds);

        source.Advance(1_000);
        Assert.Equal(1_000, activity.ElapsedMilliseconds);
        source.Advance(58_000);
        Assert.Equal(59_000, activity.ElapsedMilliseconds);
        source.Advance(999);
        Assert.Equal(59_999, activity.ElapsedMilliseconds);
        source.Advance(1);
        Assert.Equal(60_000, activity.ElapsedMilliseconds);
    }

    [Fact]
    public void WallClockChangesDoNotAffectActivityAndStopFreezesTheFirstSnapshot()
    {
        var source = new TestTimeProvider();
        var activity = new TurnActivityClock(source);
        source.Advance(901);
        source.WallTime = source.WallTime.AddDays(-2);
        Assert.Equal(901, activity.ElapsedMilliseconds);
        source.WallTime = source.WallTime.AddDays(9);
        activity.Stop();
        source.Advance(10_000);
        activity.Stop();
        Assert.Equal(901, activity.ElapsedMilliseconds);
    }

    [Fact]
    public void ImmediateTerminalStateFreezesAtZero()
    {
        var source = new TestTimeProvider();
        var activity = new TurnActivityClock(source);
        activity.Stop();
        source.Advance(2_000);
        Assert.Equal(0, activity.ElapsedMilliseconds);
    }

    [Fact]
    public void ActivityTimeKeepsPreparationSeparateFromTheProviderMetric()
    {
        var source = new TestTimeProvider();
        var activity = new TurnActivityClock(source);
        var provider = new ProviderTurnClock(source);
        source.Advance(2_000); // Local preparation counts toward visible activity.
        provider.Start();
        source.Advance(750);
        provider.MarkProviderCompleted();
        activity.Stop();
        source.Advance(1_000); // Local settlement no longer advances either clock.
        provider.BeginLocalSettlement();
        Assert.Equal(2_750, activity.ElapsedMilliseconds);
        Assert.Equal(750, provider.DurationMilliseconds);
    }

    private sealed class TestTimeProvider : TimeProvider
    {
        private long _timestamp;
        public DateTimeOffset WallTime { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => WallTime;
        public override long GetTimestamp() => _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(long milliseconds)
        {
            _timestamp += milliseconds * TimeSpan.TicksPerMillisecond;
            WallTime = WallTime.AddMilliseconds(milliseconds);
        }
    }
}
