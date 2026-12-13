using System.Globalization;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public static class ContextWindowTokens
{
    // A turn's final assistant window is neither billing nor a model capacity estimate.
    public static long? Measured(TurnExecutionInfo? execution) =>
        execution is { Started: true, Status: ThreadStatus.Completed, Selection.Driver: ProviderDriverKind.Claude,
            NativeSessionConfirmed: true, SessionScope.Length: > 0,
            ClaudeContext: { UsedTokens: > 0 and <= 9_007_199_254_740_991 } snapshot } &&
        ProviderSessionCheckpoint.IsNativeSessionId(execution.SessionId) && execution.SessionId == snapshot.NativeSessionId
            ? snapshot.UsedTokens : null;

    public static string Format(long count, CultureInfo culture)
    {
        // Decimal division keeps the 1,150 / 9,950 / 999,500 boundaries exact.
        static decimal Rounded(decimal value, int places) => Math.Round(value, places, MidpointRounding.AwayFromZero);
        return count switch
        {
            < 1_000 => count.ToString(culture),
            < 10_000 => Rounded(count / 1_000m, 1).ToString("0.#", culture) + "k",
            < 999_500 => Rounded(count / 1_000m, 0).ToString("0", culture) + "k",
            _ => Rounded(count / 1_000_000m, 1).ToString("0.#", culture) + "m"
        };
    }
}
