using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeWeeklyResetProjectionTests
{
    [Fact]
    public void WeeklyLimitUsesCanonicalUtcSuffixRatherThanLocalDisplayClock()
    {
        const string message = "You've hit your weekly limit · resets 9pm (Europe/Paris) Resets at 2026-11-02T20:00:00.000Z.";
        var reset = new DateTimeOffset(2026, 11, 2, 20, 0, 0, TimeSpan.Zero);
        var payload = JsonSerializer.SerializeToElement(new { type = "provider.unknown", message });

        var before = OpenCodeServerTurn.OpenCodeTerminalFailure(payload, reset.AddSeconds(-1));
        Assert.Equal(ProviderStreamEventKind.Error, before.Kind);
        Assert.Equal(message, before.Text);
        Assert.Equal(reset, before.UsageLimit?.ResetAt);

        var atReset = OpenCodeServerTurn.OpenCodeTerminalFailure(payload, reset);
        Assert.NotNull(atReset.UsageLimit);
        Assert.Null(atReset.UsageLimit.ResetAt);
    }
}
