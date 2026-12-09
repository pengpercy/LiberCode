using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ContextWindowReportMetadataTests
{
    // Frozen contextWindow.test.ts:90, native transport-free metadata subset.
    // Response counters are not a measurement of the current context window.
    [Theory]
    [InlineData(200_000L, 200_000L)]
    [InlineData(0L, null)]
    public void ReportedModelCapacityStaysSeparateFromTurnAndThreadCounters(long capacity, long? expected)
    {
        var report = new CodexTokenAccounting("synthetic-thread", "synthetic-turn");
        using var frame = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            method = "thread/tokenUsage/updated",
            @params = new
            {
                threadId = "synthetic-thread",
                turnId = "synthetic-turn",
                tokenUsage = new
                {
                    modelContextWindow = capacity,
                    last = new { inputTokens = 40_000, outputTokens = 2_000 },
                    total = new { inputTokens = 140_000, outputTokens = 8_000 }
                }
            }
        }));
        report.Observe(frame.RootElement);
        var usage = Assert.IsType<CodexTurnUsage>(report.Report(completed: false));
        Assert.Equal(expected, usage.ModelContextWindow);
        Assert.Equal(40_000L, usage.LastResponse.Input);
        Assert.Equal(2_000L, usage.LastResponse.Output);
        Assert.Equal(140_000L, usage.ThreadTotal.Input);
        Assert.Equal(8_000L, usage.ThreadTotal.Output);
        Assert.False(usage.TurnCompleted);
    }
}
