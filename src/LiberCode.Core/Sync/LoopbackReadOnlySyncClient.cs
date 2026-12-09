using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LiberCode.Contracts;

namespace LiberCode.Core.Sync;

public enum LoopbackSyncStatus { Snapshot, Replay, Denied, VersionUnavailable }

/// <summary>Authenticated pull client. Each call reauthenticates; the immutable cursor never crosses identity or endpoint.</summary>
public sealed class LoopbackReadOnlySyncClient
{
    private readonly LoopbackSyncEndpoint _endpoint;
    private readonly byte[] _pin;
    private readonly GuestThreadScope _scope;
    private readonly string _guestId;
    private readonly string _credential;
    private readonly int[] _versions;
    private readonly SemaphoreSlim _pull = new(1);
    private ReadOnlyProjection? _projection;
    public ReadOnlyProjection? Projection => Volatile.Read(ref _projection);

    public LoopbackReadOnlySyncClient(LoopbackSyncEndpoint endpoint, string guestId, GuestThreadScope scope,
        string credential, IEnumerable<int>? versions = null)
    {
        _pin = ReadPin(endpoint);
        ValidatePrincipal(guestId, scope, credential);
        _endpoint = endpoint;
        _scope = scope;
        _guestId = guestId;
        _credential = credential;
        _versions = versions?.Take(ReadOnlySyncVersionNegotiation.MaxOfferEntries + 1).ToArray() ?? [LoopbackReadOnlySyncFeed.Version];
        if (_versions.Length > ReadOnlySyncVersionNegotiation.MaxOfferEntries || _versions.Any(version => version <= 0))
            throw new ArgumentException("Invalid local sync version offer.", nameof(versions));
    }

    public static async Task<string?> RedeemAsync(LoopbackSyncEndpoint endpoint, string guestId, GuestThreadScope scope,
        string challenge, CancellationToken token = default)
    {
        ValidatePrincipal(guestId, scope, challenge);
        var pin = ReadPin(endpoint);
        var reply = await ExchangeAsync(endpoint, pin,
            new(guestId, scope, challenge, [LoopbackReadOnlySyncFeed.Version], null, null, "pair"), token).ConfigureAwait(false);
        if (reply.Status == "denied") return null;
        if (reply.Status != "paired" || reply.Version != LoopbackReadOnlySyncFeed.Version ||
            !LoopbackReadOnlySyncServer.ValidSecret(reply.Credential) || reply.Rows is not null || reply.Increments is not null ||
            reply.Epoch is not null || reply.Sequence is not null)
            throw new InvalidDataException("Invalid local sync pairing reply.");
        return reply.Credential;
    }

    public async Task<LoopbackSyncStatus> PullAsync(CancellationToken token = default)
    {
        await _pull.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var previous = Projection;
            var reply = await ExchangeAsync(_endpoint, _pin,
                new(_guestId, _scope, _credential, _versions, previous?.Stream, previous?.Sequence), token).ConfigureAwait(false);
            if (reply.Status == "denied")
            {
                Volatile.Write(ref _projection, null);
                return LoopbackSyncStatus.Denied;
            }
            if (reply.Status == "version") return LoopbackSyncStatus.VersionUnavailable;
            if (reply.Version is not { } version || version != LoopbackReadOnlySyncFeed.Version || !_versions.Contains(version)
                || reply.Epoch is not { } epoch || !Guid.TryParseExact(epoch, "N", out _) ||
                reply.Sequence is not { } sequence || sequence < 0 || reply.Credential is not null)
                throw new InvalidDataException("Invalid local sync response identity.");

            ReadOnlyProjection next;
            if (reply.Status == "snapshot" && reply.Rows is { } rows && reply.Increments is null)
            {
                if (previous?.Stream == epoch)
                {
                    var replaced = previous.ReplaceSnapshot(epoch, sequence, rows, version);
                    if (replaced.Disposition != ProjectionSnapshotDisposition.Replaced)
                        throw new InvalidDataException("Invalid local sync snapshot.");
                    next = replaced.Projection;
                }
                else next = ReadOnlyProjection.FromSnapshot(epoch, sequence, rows, LoopbackReadOnlySyncFeed.SelectVersion());
                Volatile.Write(ref _projection, next);
                return LoopbackSyncStatus.Snapshot;
            }
            if (reply.Status == "replay" && reply.Increments is { } increments && reply.Rows is null &&
                previous is not null && previous.Stream == epoch && previous.ProtocolVersion == version &&
                sequence >= previous.Sequence && increments.Length <= LoopbackReadOnlySyncFeed.ReplayCapacity)
            {
                var replay = previous.ReplayBatch(increments);
                if (replay.Disposition != ProjectionReplayDisposition.Complete || replay.Projection is not { } projected ||
                    projected.Sequence != sequence)
                    throw new InvalidDataException("Invalid local sync replay.");
                Volatile.Write(ref _projection, projected);
                return LoopbackSyncStatus.Replay;
            }
            throw new InvalidDataException("Invalid local sync response.");
        }
        finally { _pull.Release(); }
    }

    private static async Task<LoopbackSyncReply> ExchangeAsync(LoopbackSyncEndpoint endpoint, byte[] expectedPin,
        LoopbackSyncRequest request, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(LoopbackReadOnlySyncServer.RequestTimeout);
        using var socket = new TcpClient(AddressFamily.InterNetwork);
        await socket.ConnectAsync(IPAddress.Loopback, endpoint.Port, timeout.Token).ConfigureAwait(false);
        using var tls = new SslStream(socket.GetStream(), false, (_, certificate, _, _) =>
            certificate is not null && CryptographicOperations.FixedTimeEquals(expectedPin, certificate.GetCertHash(HashAlgorithmName.SHA256)));
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            EnabledSslProtocols = LoopbackReadOnlySyncServer.TlsVersions,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            AllowRenegotiation = false
        }, timeout.Token).ConfigureAwait(false);
        await LoopbackSyncWire.WriteAsync(tls, request, LoopbackSyncJson.Default.LoopbackSyncRequest,
            LoopbackSyncWire.MaxRequestBytes, timeout.Token).ConfigureAwait(false);
        return await LoopbackSyncWire.ReadAsync(tls, LoopbackSyncJson.Default.LoopbackSyncReply,
            LoopbackSyncWire.MaxReplyBytes, timeout.Token).ConfigureAwait(false);
    }

    private static byte[] ReadPin(LoopbackSyncEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (endpoint.Port is < 1 or > 65_535 || endpoint.CertificateSha256 is not { Length: 64 } hex || !hex.All(Uri.IsHexDigit))
            throw new ArgumentException("A valid local port and TLS certificate fingerprint are required.", nameof(endpoint));
        return Convert.FromHexString(hex);
    }

    private static void ValidatePrincipal(string guest, GuestThreadScope scope, string secret)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!LoopbackReadOnlySyncFeed.ValidId(guest) || !LoopbackReadOnlySyncFeed.ValidId(scope.EnvironmentId) ||
            !LoopbackReadOnlySyncFeed.ValidId(scope.ProjectId) || !LoopbackReadOnlySyncFeed.ValidId(scope.ThreadId) ||
            !LoopbackReadOnlySyncServer.ValidSecret(secret))
            throw new ArgumentException("An exact local sync identity, scope and credential are required.");
    }
}
