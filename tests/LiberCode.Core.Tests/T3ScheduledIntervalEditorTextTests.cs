using LiberCode.Core.Automation;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ScheduledIntervalEditorTextTests
{
    [Theory]
    [InlineData(1L)]
    [InlineData(30_000L)]
    [InlineData(59_999L)]
    public void PositiveLegacySubMinuteIntervalsDisplayTheWritableMinimum(long duration)
    {
        Assert.Equal("1", ScheduledIntervalEditorText.Format(duration));
    }

    [Theory]
    [InlineData(null, "1")]
    [InlineData(0L, "0")]
    [InlineData(-60_000L, "-1")]
    [InlineData(60_000L, "1")]
    [InlineData(60_001L, "1.0000166666666668")]
    [InlineData(90_000L, "1.5")]
    [InlineData(120_000L, "2")]
    public void IntervalsDisplayInvariantMinutesWithoutTruncation(long? duration, string expected)
    {
        Assert.Equal(expected, ScheduledIntervalEditorText.Format(duration));
    }
}
