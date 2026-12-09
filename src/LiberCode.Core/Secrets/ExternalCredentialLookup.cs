namespace LiberCode.Core.Secrets;

public sealed record ExternalCredentialRequest(CredentialReferenceId ReferenceId, CredentialReferenceScope Scope,
    string OwnerId, string BackendId, string AccountId)
{
    public override string ToString() => "[credential request]";
}

public sealed record ExternalCredentialBinding(CredentialReferenceMetadata Metadata, string OwnerId,
    string BackendId, string AccountId)
{
    public override string ToString() => "[credential binding]";
}

/// <summary>Trusted host state, never data supplied by the vault or a provider prompt.</summary>
public interface IExternalCredentialOwnerAuthority
{
    ExternalCredentialBinding? FindCurrent(CredentialReferenceId referenceId);
    // Authenticate the local owner and atomically consume that owner's explicit,
    // short-lived approval for the whole request. Never use labels/prefixes.
    bool TryConsumeLocalApproval(ExternalCredentialRequest request, DateTimeOffset now);
}

/// <summary>Opt-in adapter for one account, with no account discovery or external transport.</summary>
public interface IExternalCredentialVault
{
    string BackendId { get; }
    string AccountId { get; }
    ValueTask<ExternalCredentialLookupResult?> LookupAsync(ExternalCredentialRequest request, CancellationToken cancellationToken);
}

public sealed record ExternalCredentialLookupResult(ExternalCredentialRequest Request,
    EphemeralSecretDelivery.MemoryValue Value) : IDisposable
{
    public void Dispose() => Value.Dispose();
    public override string ToString() => "[credential lookup result]";
}

public enum ExternalCredentialDelivery { Denied, Unavailable, Delivered }

/// <summary>Resolves an exactly scoped opaque request and passes the bytes once to trusted local code.</summary>
public sealed class ExternalCredentialLookup(string localEnvironmentId, IExternalCredentialOwnerAuthority owner,
    IExternalCredentialVault? enabledVault = null, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async ValueTask<ExternalCredentialDelivery> TryDeliverAsync(ExternalCredentialRequest request,
        EphemeralSecretDelivery.MemoryConsumer consume, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(consume);
        cancellationToken.ThrowIfCancellationRequested();
        if (enabledVault is not { } vault || request?.Scope is not { } scope ||
            !Valid(localEnvironmentId) || scope.EnvironmentId != localEnvironmentId ||
            !Valid(request.OwnerId) || !Valid(request.BackendId) || !Valid(request.AccountId))
            return ExternalCredentialDelivery.Denied;

        try
        {
            var now = _clock.GetUtcNow();
            if (request.BackendId != vault.BackendId || request.AccountId != vault.AccountId ||
                !Eligible(request, owner.FindCurrent(request.ReferenceId), now) || !owner.TryConsumeLocalApproval(request, now))
                return ExternalCredentialDelivery.Denied;
            cancellationToken.ThrowIfCancellationRequested();
            using var result = await vault.LookupAsync(request, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (result is null) return ExternalCredentialDelivery.Unavailable;
            // Re-read authoritative metadata after lookup; the adapter cannot
            // substitute another account, reference or project.
            if (result.Request != request || request.BackendId != vault.BackendId || request.AccountId != vault.AccountId ||
                !Eligible(request, owner.FindCurrent(request.ReferenceId), _clock.GetUtcNow()))
                return ExternalCredentialDelivery.Denied;
            cancellationToken.ThrowIfCancellationRequested();
            result.Value.Deliver(consume);
            return ExternalCredentialDelivery.Delivered;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Do not propagate a vendor exception that might include the value.
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Never retain or report raw provider/consumer exceptions.
            return ExternalCredentialDelivery.Unavailable;
        }
    }

    private static bool Eligible(ExternalCredentialRequest request, ExternalCredentialBinding? binding, DateTimeOffset now) =>
        binding is not null && binding.OwnerId == request.OwnerId && binding.BackendId == request.BackendId &&
        binding.AccountId == request.AccountId && CredentialReferencePolicy.Evaluate(request.ReferenceId, request.Scope,
            binding.Metadata, now) == CredentialReferenceDecision.Eligible;

    private static bool Valid(string? id) => id is { Length: > 0 and <= 160 } && char.IsAsciiLetterOrDigit(id[0]) &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');
}
