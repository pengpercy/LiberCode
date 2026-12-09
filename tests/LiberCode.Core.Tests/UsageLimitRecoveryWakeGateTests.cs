using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class UsageLimitRecoveryWakeGateTests
{
    // T3 UsageLimitRecoveryWorker.test.ts:19–71: run the production sweep gate
    // against a virtual 5s desktop timer, observing only when a SQL scan can begin.
    [Fact]
    public void IdleTicksAndStreamingDoNotWakeUntilResetOrRunSettlement()
    {
        var start = new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);
        var gate = new UsageLimitRecoveryWakeGate();
        var queries = new List<int>();

        Tick(0);
        for (var seconds = 5; seconds <= 90; seconds += 5)
        {
            // A streaming assistant item at 90s doesn't invalidate the app recovery schedule.
            Tick(seconds);
        }

        gate.Invalidate(); // Provider turn settlement (including terminal failure).
        Tick(95);

        Assert.Equal([0, 60, 95], queries);

        void Tick(int seconds)
        {
            if (!gate.TryBegin(start.AddSeconds(seconds), out var revision, out _)) return;
            queries.Add(seconds);
            gate.Record(revision, seconds == 0 ? start.AddSeconds(60) : null);
        }
    }

    [Fact]
    public void AFailedSweepCanRetryAndCannotEraseAnInFlightInvalidation()
    {
        var now = DateTimeOffset.UnixEpoch;
        var gate = new UsageLimitRecoveryWakeGate();
        Assert.True(gate.TryBegin(now, out var initial, out var invalidated));
        Assert.True(invalidated);
        gate.Record(initial, now.AddSeconds(5));
        Assert.False(gate.TryBegin(now.AddSeconds(4), out _, out _));
        Assert.True(gate.TryBegin(now.AddSeconds(5), out var retry, out invalidated));
        Assert.False(invalidated);
        gate.Invalidate();
        gate.Record(retry, null);
        Assert.True(gate.TryBegin(now.AddSeconds(5), out _, out invalidated));
        Assert.True(invalidated);
    }
}
