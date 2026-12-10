using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ProviderFailureDisplayTests
{
    [Fact]
    public void FinalRetryDetailRedactsExplicitCredentialsAndBoundsDisplayLength()
    {
        var tracker = new CodexProviderRetry();
        using var start = JsonDocument.Parse("""{"willRetry":true,"error":{"message":"Retrying 1/2"}}""");
        tracker.Observe(start.RootElement, new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero));
        const string fields = """Authorization: Bearer fixture-bearer {"token":"fixture-json"} max_tokens=4096 """;
        using var terminal = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            additionalDetails = fields + new string('x', 5_000)
        }));

        var detail = tracker.Fail(terminal.RootElement)!.Detail;
        Assert.StartsWith("""Authorization: Bearer [redacted] {"token":"[redacted]"} max_tokens=4096 """, detail);
        Assert.DoesNotContain("fixture-bearer", detail);
        Assert.DoesNotContain("fixture-json", detail);
        Assert.Equal(2_048, detail.Length);
    }
}
