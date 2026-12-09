using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3CodexMonthlyUsageEvidenceTests
{
    [Fact]
    public void MonthlyEvidenceSurvivesOmissionAndForeignSnapshotButNotExplicitNull()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(2_000_000_000);
        var evidence = new CodexUsageLimit(TimeZoneInfo.Utc);
        using var terminal = JsonDocument.Parse("""{"codexErrorInfo":"usageLimitExceeded"}""");
        Observe("""{"limitId":"codex","individualLimit":{"remainingPercent":0,"resetsAt":2000200000}}""");
        Observe("""{"limitId":"codex","primary":{"usedPercent":100,"resetsAt":2000100000}}""");
        var mainRevision = evidence.SnapshotVersion;

        Observe("""{"limitId":"spark","primary":{"usedPercent":0},"individualLimit":null}""");
        Assert.Equal(mainRevision, evidence.SnapshotVersion);
        Assert.Equal(now.AddSeconds(200_000), evidence.AtTerminal(terminal.RootElement, now)?.Limit.ResetAt);

        Observe("""{"limitId":"codex","individualLimit":null}""");
        Assert.Equal(now.AddSeconds(100_000), evidence.AtTerminal(terminal.RootElement, now)?.Limit.ResetAt);

        void Observe(string text)
        {
            using var json = JsonDocument.Parse(text);
            evidence.ObserveSnapshot(json.RootElement);
        }
    }
}
