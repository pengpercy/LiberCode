namespace LiberCode.Contracts;

/// <summary>A confirmed terminal provider quota failure. An unknown reset allows a warning only.</summary>
public sealed record ProviderUsageLimit(DateTimeOffset? ResetAt, string? TimeZoneId = null, DateTimeOffset? ObservedAt = null);

/// <summary>The exact native session and permission ceilings observed during a top-level failed turn.</summary>
public sealed record UsageLimitResumeAnchor(string SessionId, string SessionScope, DateTimeOffset FailedAt,
    RuntimeMode RuntimeMode, InteractionMode InteractionMode, string? CredentialProof = null);
