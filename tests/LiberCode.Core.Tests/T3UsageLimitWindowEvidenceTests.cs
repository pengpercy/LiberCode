using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3UsageLimitWindowEvidenceTests
{
    // Frozen usageLimits.test.ts:61. The native consumer computes conservative
    // terminal evidence, not a complete dashboard. No clients or processes.
    [Fact]
    public void OmittedWindowKeepsItsEvidenceButIncompleteReplacementDoesNotSupplyAReset()
    {
        var now = new DateTimeOffset(2026, 9, 3, 12, 0, 0, TimeSpan.Zero);
        var shortReset = now.AddHours(2);
        var longReset = now.AddDays(5);
        var evidence = new CodexUsageLimit(TimeZoneInfo.Utc);
        Observe($$"""
            {
                "limitId": "codex",
                "primary": { "usedPercent": 100, "resetsAt": {{shortReset.ToUnixTimeSeconds()}} },
                "secondary": { "usedPercent": 100, "resetsAt": {{longReset.ToUnixTimeSeconds()}} }
            }
            """);
        using var terminal = JsonDocument.Parse("""{"codexErrorInfo":"usageLimitExceeded"}""");
        Assert.Equal(longReset, evidence.AtTerminal(terminal.RootElement, now)?.Limit.ResetAt);

        Observe("""{"limitId":"codex","secondary":{"usedPercent":55}}""");
        Assert.Equal(shortReset, evidence.AtTerminal(terminal.RootElement, now)?.Limit.ResetAt);

        Observe("""{"limitId":"codex","primary":{"usedPercent":100}}""");
        var incomplete = evidence.AtTerminal(terminal.RootElement, now);
        Assert.NotNull(incomplete);
        Assert.Null(incomplete?.Limit.ResetAt);
        Assert.True(incomplete?.NeedsAccountRead is true);

        void Observe(string synthetic)
        {
            using var frame = JsonDocument.Parse(synthetic);
            evidence.ObserveSnapshot(frame.RootElement);
        }
    }
}
