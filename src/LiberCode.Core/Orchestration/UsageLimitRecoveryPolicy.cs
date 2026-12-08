using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public sealed record UsageLimitRecoveryCandidate(string ThreadId, string SourceTurnId, ModelSelection Selection,
    UsageLimitResumeAnchor? Anchor, DateTimeOffset ResetAt);

/// <summary>Projects only the latest actionable native failure; an ordinary error never arms recovery.</summary>
public static class UsageLimitRecoveryPolicy
{
    public const string ContinuationPrompt = "Continue where you left off.";
    public static readonly TimeSpan MaximumOverdue = TimeSpan.FromHours(24);

    public static UsageLimitRecoveryCandidate? GetCandidate(ThreadRecord thread, DateTimeOffset now)
    {
        if (thread.IsSettled || thread.Status != ThreadStatus.Failed ||
            thread.Turns.LastOrDefault() is not
            {
                TurnId: { Length: > 0 } turnId,
                Execution:
                {
                    Started: true, Status: ThreadStatus.Failed, IsAgentWake: false, DeliveryRunId: null,
                    Selection: { } selection, UsageLimit: { ResetAt: { } reset } limit,
                    UsageLimitAnchor: var anchor, NativeSessionConfirmed: var confirmed,
                    SessionId: var settledNativeId, SessionScope: var settledScope
                }
            } || selection != thread.Selection || (limit.ObservedAt ?? anchor?.FailedAt) is not { } failedAt ||
            failedAt > now || reset <= failedAt || reset < now - MaximumOverdue)
            return null;
        if (anchor is not null && (!confirmed || !ProviderSessionCheckpoint.IsNativeSessionId(anchor.SessionId) ||
            string.IsNullOrEmpty(anchor.SessionScope) || settledNativeId != anchor.SessionId ||
            settledScope != anchor.SessionScope || anchor.FailedAt != failedAt ||
            anchor.CredentialProof is not { Length: 64 } proof || !proof.All(char.IsAsciiHexDigit)))
            anchor = null;
        return new(thread.ThreadId, turnId, selection, anchor, reset);
    }

    public static bool MatchesRoute(UsageLimitRecoveryCandidate candidate, string sessionScope,
        ModelSelection selection, string? credentialProof) =>
        candidate.Selection == selection && candidate.Anchor is { CredentialProof: not null } anchor &&
        credentialProof == anchor.CredentialProof &&
        string.Equals(anchor.SessionScope, sessionScope, StringComparison.Ordinal);
}
