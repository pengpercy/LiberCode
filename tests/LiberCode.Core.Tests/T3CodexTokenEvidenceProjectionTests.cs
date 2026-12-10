using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3CodexTokenEvidenceProjectionTests
{
    [Fact]
    public void AdmittedTurnIgnoresRepeatedTotalsAndUsesLastResponseOnCounterReset()
    {
        var accounting = new CodexTokenAccounting("fixture-thread", "fixture-turn");
        Observe(total: 100, last: 4);
        Observe(total: 100, last: 4);
        Observe(total: 106, last: 6);
        Observe(total: 2, last: 2);
        Observe(total: 2, last: 2);

        var report = accounting.Report(completed: false);
        Assert.NotNull(report);
        Assert.Equal(12L, report.ObservedTurn.Input);

        void Observe(int total, int last)
        {
            var frame = JsonSerializer.SerializeToElement(new
            {
                method = "thread/tokenUsage/updated",
                @params = new
                {
                    threadId = "fixture-thread",
                    turnId = "fixture-turn",
                    tokenUsage = new { total = new { inputTokens = total }, last = new { inputTokens = last } },
                },
            });
            accounting.Observe(frame);
        }
    }
}
