using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3CodexManagedErrorPresentationTests
{
    [Theory]
    [InlineData("""{"code":"subscription_sharing_usage_limit_exceeded","message":"Synthetic detail"}""")]
    [InlineData("""{"additionalDetails":"subscription_sharing_usage_limit_exceeded","message":"Synthetic detail"}""")]
    [InlineData("""{"additionalDetails":"{\"error\":{\"code\":\"subscription_sharing_usage_limit_exceeded\"}}","message":"Synthetic detail"}""")]
    public void ExplicitSharingCodeProducesSafeUsageLabelWithoutRepeatingRawProviderDetail(string json)
    {
        using var frame = JsonDocument.Parse(json);
        var evidence = new CodexUsageLimit(TimeZoneInfo.Utc);
        var result = evidence.AtTerminal(frame.RootElement, DateTimeOffset.UnixEpoch);
        Assert.True(result.HasValue);
        Assert.False(result.Value.NeedsAccountRead);
        Assert.Null(result.Value.Limit.ResetAt);
        Assert.Equal("Your ChatGPT usage limit was reached.", result.Value.SafeMessage);
    }
}
