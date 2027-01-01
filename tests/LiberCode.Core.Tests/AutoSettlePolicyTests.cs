using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AutoSettlePolicyTests
{
    private static readonly DateTimeOffset Enrollment = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MissingSettingIsOffAndRequiresExplicitEnrollment()
    {
        Assert.True(AutoSettlePolicy.TryRead(null, out var absent));
        Assert.False(absent.Enabled);
        Assert.Null(absent.Serialize());
        Assert.False(absent.TryGetInactivityAnchor(Enrollment.AddDays(-1000), Enrollment, out _));
        Assert.True(AutoSettlePolicy.TryCreate(14, Enrollment, absent, out var enabled));
        Assert.True(enabled.Enabled);
        Assert.Equal(14, enabled.Days);
        Assert.Equal(Enrollment, enabled.EnrolledAtUtc);
        Assert.NotEqual(Guid.Empty, enabled.Revision);
        Assert.True(AutoSettlePolicy.TryRead(enabled.Serialize(), out var parsed));
        Assert.Equal(enabled, parsed);
        Assert.False(parsed.TryGetInactivityAnchor(Enrollment.AddDays(-1000), Enrollment, out _));
    }

    [Fact]
    public void ThresholdChangePreservesEnrollmentButRetiringAndReenablingDoesNot()
    {
        Assert.True(AutoSettlePolicy.TryCreate(14, Enrollment, default, out var first));
        Assert.True(AutoSettlePolicy.TryCreate(30, Enrollment.AddDays(2), first, out var changed));
        Assert.Equal(Enrollment, changed.EnrolledAtUtc);
        Assert.NotEqual(first.Revision, changed.Revision);
        Assert.True(AutoSettlePolicy.TryCreate(30, Enrollment.AddDays(3), changed, out var noOp));
        Assert.Equal(changed, noOp);
        Assert.True(AutoSettlePolicy.TryCreate(null, Enrollment.AddDays(3), changed, out var disabled));
        Assert.False(disabled.Enabled);
        Assert.Null(disabled.EnrolledAtUtc);
        Assert.NotEqual(changed.Revision, disabled.Revision);
        Assert.NotNull(disabled.Serialize());
        Assert.True(AutoSettlePolicy.TryRead(disabled.Serialize(), out var parsed));
        Assert.Equal(disabled, parsed);
        Assert.False(parsed.TryGetInactivityAnchor(Enrollment, Enrollment.AddDays(100), out _));
        Assert.True(AutoSettlePolicy.TryCreate(30, Enrollment.AddDays(4), parsed, out var again));
        Assert.Equal(Enrollment.AddDays(4), again.EnrolledAtUtc);
        Assert.NotEqual(disabled.Revision, again.Revision);
        Assert.NotEqual(changed.Revision, again.Revision);
    }

    [Fact]
    public void CutoffIsStrictAndUsesLaterActivityOrEnrollmentNotSweepTime()
    {
        Assert.True(AutoSettlePolicy.TryCreate(14, Enrollment, default, out var policy));
        var priorActivity = Enrollment.AddDays(-100);
        Assert.False(policy.TryGetInactivityAnchor(priorActivity, Enrollment.AddDays(14).AddTicks(-1), out _));
        Assert.False(policy.TryGetInactivityAnchor(priorActivity, Enrollment.AddDays(14), out _));
        Assert.True(policy.TryGetInactivityAnchor(priorActivity, Enrollment.AddDays(14).AddTicks(1), out var initial));
        Assert.Equal(Enrollment, initial);
        var newActivity = Enrollment.AddDays(5).ToOffset(TimeSpan.FromHours(8));
        Assert.False(policy.TryGetInactivityAnchor(newActivity, Enrollment.AddDays(19), out _));
        Assert.True(policy.TryGetInactivityAnchor(newActivity, Enrollment.AddDays(19).AddTicks(1), out var later));
        Assert.Equal(newActivity.ToUniversalTime(), later);
        Assert.Equal(TimeSpan.Zero, later.Offset);
        Assert.False(policy.TryGetInactivityAnchor(newActivity, Enrollment.AddDays(-10), out _));
        Assert.False(policy.TryGetInactivityAnchor(Enrollment.AddDays(100), Enrollment, out _));
        Assert.False(policy.TryGetInactivityAnchor(DateTimeOffset.MinValue, DateTimeOffset.MinValue, out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(91)]
    [InlineData(int.MaxValue)]
    [InlineData(-1)]
    public void InvalidThresholdCannotReplacePriorPolicy(int invalid)
    {
        Assert.True(AutoSettlePolicy.TryCreate(14, Enrollment, default, out var existing));
        Assert.False(AutoSettlePolicy.TryCreate(invalid, Enrollment.AddDays(1), existing, out var unchanged));
        Assert.Equal(existing, unchanged);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("90", 90)]
    [InlineData("30", 30)]
    public void RecognizesBoundedLiteralDayInput(string text, int expected)
    {
        Assert.True(AutoSettlePolicy.TryParseDays(text, out var days));
        Assert.Equal(expected, days);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("91")]
    [InlineData("-1")]
    [InlineData(" 1")]
    [InlineData("1.0")]
    [InlineData("1e1")]
    [InlineData("١٤")]
    [InlineData("１４")]
    [InlineData("+3")]
    public void InvalidLiteralDayInputNeverSuppliesAnEnabledValue(string? text)
    {
        Assert.False(AutoSettlePolicy.TryParseDays(text, out var days));
        Assert.Equal(0, days);
    }

    [Fact]
    public void CorruptOrUnknownPersistedShapeFailsClosed()
    {
        Assert.True(AutoSettlePolicy.TryCreate(14, Enrollment, default, out var policy));
        var raw = Assert.IsType<string>(policy.Serialize());
        var invalid = new[]
        {
            "", "null", "true", "14", "[]", "{}", new string('x', 257),
            raw.Replace("\"days\":14", "\"days\":0"),
            raw.Replace("\"days\":14", "\"days\":91"),
            raw.Replace("\"days\":14", "\"days\":1.4e1"),
            raw.Replace("\"days\":14", "\"days\":null"),
            raw.Replace("\"days\":14", "\"days\":\"14\""),
            raw.Replace("\"days\":14", "\"days\":14,\"days\":14"),
            raw.Replace("\"days\":14", "\"unknown\":14"),
            raw.Replace(Enrollment.ToString("O"), "2027-01-01T00:00:00.0000000+08:00"),
            raw.Replace(Enrollment.ToString("O"), "2027-01-01"),
            raw.Replace(policy.Revision.ToString("N"), Guid.Empty.ToString("N")),
            raw[..^1] + ",\"extra\":1}",
            raw[..^1] + ",\"revision\":\"" + policy.Revision.ToString("N") + "\"}",
            raw + "{}"
        };
        foreach (var candidate in invalid)
        {
            Assert.False(AutoSettlePolicy.TryRead(candidate, out var rejected));
            Assert.False(rejected.Enabled);
            Assert.False(rejected.TryGetInactivityAnchor(Enrollment, Enrollment.AddDays(100), out _));
        }
    }
}
