using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3SettledThreadOrderingTests
{
    private static readonly ModelSelection Selection = new("codex-fixture", ProviderDriverKind.Codex, "fixture", "");
    private static readonly DateTimeOffset Baseline = new(2026, 3, 9, 10, 0, 0, TimeSpan.Zero);

    [Theory] // Frozen T3 threadSort.test.ts:31, :58.
    [InlineData(0, 60, 90, 120, 0)]
    [InlineData(null, 0, 30, 120, 30)]
    [InlineData(null, 4, null, 120, 4)]
    [InlineData(null, 40, 30, 120, 40)]
    [InlineData(null, null, null, 120, 120)]
    [InlineData(null, null, null, null, null)]
    public void SettledStampThenVerifiedTurnTimeThenOrdinaryActivity(
        int? settled, int? user, int? completed, int? activity, int? expected)
    {
        var engine = new InMemoryOrchestrationEngine();
        var row = engine.CreateThread("fixture", "Fixture", "Fixture", Selection) with
        {
            IsSettled = true,
            LastActivityAt = At(activity),
            Turns =
            [
                new("turn-fixture", "Prompt", "", "Codex", "Fixture", "", "", [], [],
                    Execution: new(Selection, null, null, UserMessageAt: At(user), ProviderCompletedAt: At(completed)))
            ]
        };
        Assert.Equal(At(expected), LocalSettledThreadOrder.EffectiveTimestamp(row, At(settled)));
    }

    private static DateTimeOffset? At(int? minutes) => minutes is { } value ? Baseline.AddMinutes(value) : null;
}
