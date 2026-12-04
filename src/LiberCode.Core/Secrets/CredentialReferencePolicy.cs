namespace LiberCode.Core.Secrets;

/// <summary>An opaque identity supplied by a caller; never a credential value or token.</summary>
public readonly record struct CredentialReferenceId(Guid Value)
{
    public override string ToString() => "[opaque credential reference]";
}

public sealed record CredentialReferenceScope(string EnvironmentId, string ProjectId, string ProviderInstanceId);

public sealed record CredentialReferenceMetadata(CredentialReferenceId Id, CredentialReferenceScope Scope,
    DateTimeOffset NotBefore, DateTimeOffset ExpiresAt, bool Revoked = false)
{
    public override string ToString() => "[credential reference metadata]";
}

public enum CredentialReferenceDecision
{
    UnknownReference,
    InvalidRequest,
    InvalidMetadata,
    ScopeMismatch,
    Revoked,
    NotYetValid,
    Expired,
    Eligible,
}

/// <summary>Evaluates an opaque credential reference without reading or resolving a credential.</summary>
/// <remarks>
/// Inputs must come from the caller's trusted metadata, with current revocation and time.
/// A result of Eligible is only a local prerequisite and does not authorize a provider
/// call or authenticate the caller. The identifiers are exact, not patterns or aliases.
/// </remarks>
public static class CredentialReferencePolicy
{
    public static CredentialReferenceDecision Evaluate(CredentialReferenceId requestedId,
        CredentialReferenceScope? requestedScope, CredentialReferenceMetadata? knownReference, DateTimeOffset now)
    {
        if (requestedId.Value == Guid.Empty || !IsValidScope(requestedScope))
            return CredentialReferenceDecision.InvalidRequest;
        if (knownReference is null)
            return CredentialReferenceDecision.UnknownReference;
        if (knownReference.Id.Value == Guid.Empty || !IsValidScope(knownReference.Scope) ||
            knownReference.ExpiresAt <= knownReference.NotBefore)
            return CredentialReferenceDecision.InvalidMetadata;
        if (knownReference.Id != requestedId)
            return CredentialReferenceDecision.UnknownReference;

        // Record string equality is ordinal and never uses normalization or prefix matching.
        if (knownReference.Scope != requestedScope) return CredentialReferenceDecision.ScopeMismatch;
        if (knownReference.Revoked) return CredentialReferenceDecision.Revoked;
        if (now < knownReference.NotBefore) return CredentialReferenceDecision.NotYetValid;
        if (now >= knownReference.ExpiresAt) return CredentialReferenceDecision.Expired;
        return CredentialReferenceDecision.Eligible;
    }

    private static bool IsValidScope(CredentialReferenceScope? scope) =>
        scope is not null && IsIdentifier(scope.EnvironmentId) && IsIdentifier(scope.ProjectId) &&
        IsIdentifier(scope.ProviderInstanceId);

    private static bool IsIdentifier(string? id) => id is { Length: > 0 and <= 160 } && char.IsAsciiLetterOrDigit(id[0]) &&
        id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or ':');
}
