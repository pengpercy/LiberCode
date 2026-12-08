namespace LiberCode.Core.Sync;

public enum GuestOperation
{
    Unknown,
    ReadSharedThread,
    ListThreads,
    SubmitMessage,
    WriteThread,
    ManageSharing,
}

public enum GuestReadDecision
{
    Disabled,
    InvalidRequest,
    OperationDenied,
    MissingGrant,
    InvalidGrant,
    ScopeMismatch,
    Revoked,
    NotYetValid,
    Expired,
    Allowed,
}

public sealed record GuestThreadScope(string EnvironmentId, string ProjectId, string ThreadId);
public sealed record GuestReadRequest(string GuestId, GuestThreadScope Scope, GuestOperation Operation);
public sealed record GuestReadGrant(string GuestId, GuestThreadScope Scope,
    DateTimeOffset NotBefore, DateTimeOffset ExpiresAt, bool Revoked = false);

/// <summary>Offline policy for reading one explicitly granted thread. It is disabled by default.</summary>
/// <remarks>
/// Pass already verified principal, target and grant metadata. These are identifiers,
/// not credentials, and matching them does not authenticate a guest. Read authority
/// is exact and cannot authorize writes, enumeration or transfer to another scope.
/// Re-evaluate with current revocation state and time; do not expose detailed denials to guests.
/// </remarks>
public static class ReadOnlyGuestPolicy
{
    public static GuestReadDecision Evaluate(GuestReadRequest? request, GuestReadGrant? grant,
        DateTimeOffset now, bool guestReadsEnabled = false)
    {
        if (!guestReadsEnabled) return GuestReadDecision.Disabled;
        if (request is null || !IsIdentifier(request.GuestId) || !IsValidScope(request.Scope))
            return GuestReadDecision.InvalidRequest;
        if (request.Operation != GuestOperation.ReadSharedThread) return GuestReadDecision.OperationDenied;
        if (grant is null) return GuestReadDecision.MissingGrant;
        if (!IsIdentifier(grant.GuestId) || !IsValidScope(grant.Scope) || grant.ExpiresAt <= grant.NotBefore)
            return GuestReadDecision.InvalidGrant;

        // Scope identifiers are opaque and case-sensitive, with no prefix or wildcard grants.
        if (!string.Equals(request.GuestId, grant.GuestId, StringComparison.Ordinal) || request.Scope != grant.Scope)
            return GuestReadDecision.ScopeMismatch;
        if (grant.Revoked) return GuestReadDecision.Revoked;
        if (now < grant.NotBefore) return GuestReadDecision.NotYetValid;
        if (now >= grant.ExpiresAt) return GuestReadDecision.Expired;
        return GuestReadDecision.Allowed;
    }

    internal static bool IsValidScope(GuestThreadScope? scope) =>
        scope is not null && IsIdentifier(scope.EnvironmentId) && IsIdentifier(scope.ProjectId) && IsIdentifier(scope.ThreadId);

    internal static bool IsIdentifier(string? id) => id is { Length: > 0 and <= 160 } && char.IsAsciiLetterOrDigit(id[0]) &&
        id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or ':');
}
