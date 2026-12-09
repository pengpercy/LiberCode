using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Core.Sync;

public sealed record LoopbackSyncEndpoint(int Port, string CertificateSha256);
public delegate bool LoopbackSyncAuthorize(string guestId, GuestThreadScope scope, string credential);
public delegate string? LoopbackSyncRedeem(string guestId, GuestThreadScope scope, string challenge);

/// <summary>Opt-in, volatile TLS endpoint. Supports only in-scope read and optional grant redemption.</summary>
public sealed class LoopbackReadOnlySyncServer : IAsyncDisposable
{
    internal const SslProtocols TlsVersions = SslProtocols.Tls12 | SslProtocols.Tls13;
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private const int ConcurrentConnections = 4;
    private readonly TcpListener _listener;
    private readonly X509Certificate2 _certificate;
    private readonly LoopbackReadOnlySyncFeed _feed;
    private readonly LoopbackSyncAuthorize _authorize;
    private readonly LoopbackSyncRedeem? _redeem;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task[] _workers;
    private int _disposed;

    private LoopbackReadOnlySyncServer(TcpListener listener, X509Certificate2 certificate,
        LoopbackReadOnlySyncFeed feed, LoopbackSyncAuthorize authorize, LoopbackSyncRedeem? redeem)
    {
        _listener = listener;
        _certificate = certificate;
        _feed = feed;
        _authorize = authorize;
        _redeem = redeem;
        Endpoint = new(((IPEndPoint)_listener.LocalEndpoint).Port, _certificate.GetCertHashString(HashAlgorithmName.SHA256));
        _workers = Enumerable.Range(0, ConcurrentConnections).Select(_ => AcceptAsync(_stop.Token)).ToArray();
    }

    public LoopbackSyncEndpoint Endpoint { get; }

    public static LoopbackReadOnlySyncServer Start(LoopbackReadOnlySyncFeed feed, LoopbackSyncAuthorize authorize,
        bool enabled = false, LoopbackSyncRedeem? redeem = null)
    {
        // Deny before creating material, binding a port, or invoking caller services.
        if (!enabled) throw new InvalidOperationException("Local read-only sync is disabled.");
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(authorize);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        var now = DateTimeOffset.UtcNow;
        // The private key is never exported or saved. A restart generates a new pin.
        var certificate = request.CreateSelfSigned(now.AddMinutes(-1), now.AddDays(1));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start(backlog: ConcurrentConnections * 2);
            return new(listener, certificate, feed, authorize, redeem);
        }
        catch
        {
            listener.Stop();
            certificate.Dispose();
            throw;
        }
    }

    private async Task AcceptAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                TcpClient accepted;
                try
                {
                    accepted = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                }
                catch (InvalidOperationException) when (token.IsCancellationRequested)
                {
                    // Stop can race with an accept after the loop's cancellation check.
                    return;
                }

                using var connection = accepted;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(RequestTimeout);
                using var tls = new SslStream(connection.GetStream());
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _certificate,
                    EnabledSslProtocols = TlsVersions,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    AllowRenegotiation = false
                }, timeout.Token).ConfigureAwait(false);
                var request = await LoopbackSyncWire.ReadAsync(tls, LoopbackSyncJson.Default.LoopbackSyncRequest,
                    LoopbackSyncWire.MaxRequestBytes, timeout.Token).ConfigureAwait(false);
                var reply = Process(request);
                // Recheck a read after snapshot/replay preparation and never dispatch a remote operation.
                if (reply.Status is "snapshot" or "replay" &&
                    !ReadAllowed(request.GuestId!, request.Scope!, request.Credential!))
                    reply = new("denied");
                await LoopbackSyncWire.WriteAsync(tls, reply, LoopbackSyncJson.Default.LoopbackSyncReply,
                    LoopbackSyncWire.MaxReplyBytes, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or SocketException or JsonException or
                AuthenticationException or OperationCanceledException or ObjectDisposedException)
            {
                // Do not record frame, identity, credentials, address or exception details.
            }
        }
    }

    private LoopbackSyncReply Process(LoopbackSyncRequest request)
    {
        if (!LoopbackReadOnlySyncFeed.ValidId(request.GuestId) || request.Scope is not { } scope || scope != _feed.Scope ||
            !ValidSecret(request.Credential) || (request.Epoch is null) != (request.Sequence is null) ||
            request.Sequence < 0 || request.Epoch is { } epoch && !Guid.TryParseExact(epoch, "N", out _))
            return new("denied");

        var guest = request.GuestId!;
        var secret = request.Credential!;
        if (request.Purpose == "pair")
        {
            if (request.Epoch is not null || _redeem is null ||
                ReadOnlySyncVersionNegotiation.Negotiate(request.Versions.AsSpan(), [LoopbackReadOnlySyncFeed.Version]).Version is null)
                return new("denied");
            string? credential;
            try { credential = _redeem(guest, scope, secret); }
            catch (Exception) { return new("denied"); }
            return ValidSecret(credential) ? new("paired", LoopbackReadOnlySyncFeed.Version, Credential: credential) : new("denied");
        }

        if (request.Purpose != "read" || !ReadAllowed(guest, scope, secret)) return new("denied");
        var version = ReadOnlySyncVersionNegotiation.Negotiate(request.Versions.AsSpan(), [LoopbackReadOnlySyncFeed.Version]);
        return version.Disposition == ReadOnlySyncVersionDisposition.Selected
            ? _feed.Read(request.Epoch, request.Sequence) : new("version");
    }

    private bool ReadAllowed(string guestId, GuestThreadScope scope, string credential)
    {
        try { return _authorize(guestId, scope, credential); }
        catch (Exception) { return false; }
    }

    internal static bool ValidSecret(string? secret) =>
        secret is { Length: >= 24 and <= 512 } && secret.All(c => c is >= '!' and <= '~');

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        try { await Task.WhenAll(_workers).ConfigureAwait(false); }
        finally
        {
            _stop.Dispose();
            _certificate.Dispose();
        }
    }
}
