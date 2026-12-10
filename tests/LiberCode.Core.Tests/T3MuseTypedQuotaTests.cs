using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3MuseTypedQuotaTests
{
    [Fact]
    public void TypedQuotaUsesReportedResetWithoutRateLimitText()
    {
        var now = new DateTimeOffset(2026, 10, 8, 12, 0, 0, TimeSpan.Zero);
        var reset = new DateTimeOffset(2026, 10, 8, 13, 19, 17, TimeSpan.Zero);
        using var payload = JsonDocument.Parse($$$"""
            {"terminal":"failed","error":{"kind":"modelError","message":"Model request refused.",
            "quota":{"limitKind":"tierLimit","resetsAtMs":{{{reset.ToUnixTimeMilliseconds()}}} },"retryable":true}}
            """);

        var outcome = ProviderSetup.MuseTerminalOutcome(payload.RootElement, default, now);

        Assert.Equal(ProviderStreamEventKind.Error, outcome.Kind);
        Assert.Equal("Model request refused.", outcome.Text);
        Assert.Equal(reset, outcome.UsageLimit?.ResetAt);
    }
}
