using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexCapacityCorrectionTests
{
    [Theory]
    [InlineData("", 0L, 200_000L)]
    [InlineData("200000", 200_000L, 258_400L)]
    public void DuplicateCountersRefreshExplicitOwnedCapacityWithoutChargingAgain(string initialValue, long initialExpected, long corrected)
    {
        var accounting = new CodexTokenAccounting("owned-thread", "owned-turn");
        Observe(initialValue);
        Assert.Equal(initialExpected == 0 ? null : (long?)initialExpected, accounting.Report(completed: false)?.ModelContextWindow);
        Observe(corrected.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Observe("900000", turn: "other-turn");
        Observe("900000", thread: "other-thread");
        Observe("0"); // No valid replacement.
        Observe("\"900000\""); // Numeric strings are not provider evidence.
        Observe("");
        var usage = Assert.IsType<CodexTurnUsage>(accounting.Report(completed: true));
        Assert.Equal(corrected, usage.ModelContextWindow);
        Assert.Equal(10L, usage.ObservedTurn.Input);
        Assert.Equal(2L, usage.ObservedTurn.Output);
        Assert.Equal(10L, usage.LastResponse.Input);
        Assert.Equal(110L, usage.ThreadTotal.Input);

        void Observe(string capacity, string thread = "owned-thread", string turn = "owned-turn")
        {
            var optionalCapacity = capacity.Length == 0 ? "" : $",\"modelContextWindow\":{capacity}";
            using var doc = JsonDocument.Parse($$$"""
                {"method":"thread/tokenUsage/updated","params":{
                    "threadId":"{{{thread}}}","turnId":"{{{turn}}}","tokenUsage":{
                        "last":{"inputTokens":10,"outputTokens":2},
                        "total":{"inputTokens":110,"outputTokens":22}{{{optionalCapacity}}}
                    }
                }}
                """);
            accounting.Observe(doc.RootElement);
        }
    }
}
