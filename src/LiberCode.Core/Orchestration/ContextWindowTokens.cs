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

    public const int RecordedTurnLimit = 64;

    /// <summary>
    /// The newest applicable confirmed native session owns the historical
    /// context indicator; only reports from that exact provider/session/scope
    /// compete by their measured observation time, not turn completion order.
    /// </summary>
    public static long? LatestRecorded(ThreadRecord thread)
    {
        if (thread.Selection.Driver != ProviderDriverKind.Claude) return null;
        string? session = null;
        string? scope = null;
        ClaudeContextSnapshot? latest = null;
        var first = Math.Max(0, thread.Turns.Count - RecordedTurnLimit);
        for (var i = thread.Turns.Count - 1; i >= first; i--)
        {
            if (thread.Turns[i] is not { IsInherited: false, Execution: { IsAgentWake: false, Started: true } execution } ||
                execution.Selection.InstanceId != thread.Selection.InstanceId ||
                execution.Selection.Driver != thread.Selection.Driver) continue;

            // Metadata-free neutral/failure turns do not discard an earlier
            // same-owner measurement. A started explicit fresh-context turn
            // is a boundary even before the new session is confirmed.
            if (execution is not { NativeSessionConfirmed: true, SessionScope.Length: > 0 } ||
                !ProviderSessionCheckpoint.IsNativeSessionId(execution.SessionId))
            {
                if (execution.FreshContext) break;
                continue;
            }

            // Confirmed execution identity and report eligibility are separate.
            // A malformed report cannot resurrect a prior confirmed session.
            if (session is null)
            {
                session = execution.SessionId;
                scope = execution.SessionScope;
            }
            else if (session != execution.SessionId || scope != execution.SessionScope)
                break;

            // The reverse walk makes ties favor the later turn; only a strictly
            // more recent typed observation may replace it.
            if (Measured(execution) is not null && execution.ClaudeContext is { } observation &&
                observation.ObservedAt != default &&
                (latest is null || observation.ObservedAt > latest.ObservedAt))
                latest = observation;

            // A confirmed fresh-context turn is an explicit boundary, even
            // if the provider kept the same identity.
            if (execution.FreshContext) break;
        }
        return latest?.UsedTokens;
    }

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
