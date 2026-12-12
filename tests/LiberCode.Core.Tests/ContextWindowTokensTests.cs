using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ContextWindowTokensTests
{
    [Theory]
    [InlineData(999, "999")]
    [InlineData(1_149, "1.1k")]
    [InlineData(1_150, "1.2k")]
    [InlineData(1_151, "1.2k")]
    [InlineData(9_950, "10k")]
    [InlineData(999_499, "999k")]
    [InlineData(999_500, "1m")]
    [InlineData(9_950_000, "10m")]
    public void ExactHalfStepsRoundUp(int count, string expected) =>
        Assert.Equal(expected, ContextWindowTokens.Format(count, CultureInfo.GetCultureInfo("en")));

    [Theory]
    [InlineData(1_500, "1,5k")]
    [InlineData(12_000, "12k")]
    [InlineData(1_500_000, "1,5m")]
    public void FractionUsesTheFormattingLocale(int count, string expected) =>
        Assert.Equal(expected, ContextWindowTokens.Format(count, CultureInfo.GetCultureInfo("de")));

    [Fact]
    public void HistoricalLabelsNeverBorrowProviderBillingOrAnotherSession()
    {
        var selection = new ModelSelection("local", ProviderDriverKind.Claude, "fixture", "default");
        var turn = new TurnExecutionInfo(selection, null, null, SessionId: "owner", SessionScope: "local",
            NativeSessionConfirmed: true, ClaudeUsage: new(ClaudeUsageStatus.Complete, false, 99999))
            { ClaudeContext = new("owner", 1150, null, DateTimeOffset.UtcNow) };
        Assert.Equal(1150L, ContextWindowTokens.Measured(turn));
        Assert.Null(ContextWindowTokens.Measured(turn with { ClaudeContext = null }));
        Assert.Null(ContextWindowTokens.Measured(turn with { NativeSessionConfirmed = false }));
        Assert.Null(ContextWindowTokens.Measured(turn with { SessionId = "peer" }));
        Assert.Null(ContextWindowTokens.Measured(turn with { Status = ThreadStatus.Failed }));
        Assert.Null(ContextWindowTokens.Measured(turn with { SessionScope = null }));
        Assert.Null(ContextWindowTokens.Measured(turn with { Selection = selection with { Driver = ProviderDriverKind.Codex } }));
    }
}
