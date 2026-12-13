using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ThreadRelativeAgeTests
{
    private static readonly DateTimeOffset At = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    // apps/mobile/src/lib/time.test.ts:26-35 checks arithmetic, not physical timer precision.
    [Theory]
    [InlineData(59_999, "<1m", "1m")]
    [InlineData(3_599_999, "59m", "1h")]
    [InlineData(86_399_999, "23h", "1d")]
    public void NextBoundary(int elapsed, string before, string after)
    {
        var now = At.AddMilliseconds(elapsed);
        var age = ThreadRelativeAge.At(At, now);
        Assert.Equal(before, age.CompactLabel);
        Assert.Equal(1, age.MillisecondsUntilChange);
        Assert.Equal(after, ThreadRelativeAge.At(At, now.AddMilliseconds(1)).CompactLabel);
    }

    [Fact]
    public void DeadlinesStayPositiveAcrossOffsetsAndFractionalTicks()
    {
        var stamp = At.AddSeconds(23).ToOffset(TimeSpan.FromHours(5));
        var now = At.AddSeconds(23).AddHours(1);
        Assert.Equal(1, ThreadRelativeAge.At(stamp, now.AddTicks(-1)).MillisecondsUntilChange);
        Assert.Equal(3_600_000, ThreadRelativeAge.At(stamp, now).MillisecondsUntilChange);
        Assert.Equal(86_400_000, ThreadRelativeAge.At(stamp, now.AddHours(23)).MillisecondsUntilChange);
        Assert.Equal(61_000, ThreadRelativeAge.At(stamp, stamp.AddSeconds(-1)).MillisecondsUntilChange);
        Assert.Equal(86_400_000, ThreadRelativeAge.At(DateTimeOffset.MaxValue, At).MillisecondsUntilChange);
    }
}
