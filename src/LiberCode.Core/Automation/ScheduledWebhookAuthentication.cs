using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Core.Automation;

public static class ScheduledWebhookAuthentication
{
    public const int MaximumBodyBytes = 256 * 1024;
    public const int MaximumDeliveryIdLength = 128;
    public const int MaximumClockSkewSeconds = 300;

    public const string EndpointBoundSignaturePrefix = "v2-sha256=";
    public const string EndpointBoundSigningDomain = "libercode.scheduled-webhook.v2";
    private const string LegacySignaturePrefix = "sha256=";

    // The original profile remains accepted on the existing loopback-only
    // listener for enrolled senders. A distinct profile commits to a single
    // route and protocol. Neither profile implies permission to host a relay.
    public static bool VerifyForEndpoint(string secret, string endpointId, string timestamp, string deliveryId,
        string signature, ReadOnlySpan<byte> body, DateTimeOffset now)
    {
        if (!IsEndpointId(endpointId)) return false;
        return signature is not null && signature.StartsWith(EndpointBoundSignaturePrefix, StringComparison.Ordinal)
            ? VerifyCore(secret, timestamp, deliveryId, signature, body, now, endpointId, EndpointBoundSignaturePrefix)
            : Verify(secret, timestamp, deliveryId, signature!, body, now);
    }

    public static bool Verify(string secret, string timestamp, string deliveryId, string signature,
        ReadOnlySpan<byte> body, DateTimeOffset now) =>
        VerifyCore(secret, timestamp, deliveryId, signature, body, now, null, LegacySignaturePrefix);

    public static bool IsEndpointId(string? text) =>
        text is { Length: 32 } && text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool VerifyCore(string secret, string timestamp, string deliveryId, string signature,
        ReadOnlySpan<byte> body, DateTimeOffset now, string? endpointId, string signaturePrefix)
    {
        if (secret is not { Length: > 0 and <= 128 } || secret.Any(c => c is < '!' or > '~') ||
            timestamp is not { Length: > 0 and <= 12 } || timestamp.Length > 1 && timestamp[0] == '0' ||
            timestamp.Any(c => c is < '0' or > '9') ||
            !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            Math.Abs(now.ToUnixTimeSeconds() - seconds) > MaximumClockSkewSeconds ||
            !IsValidDeliveryId(deliveryId) || body.Length > MaximumBodyBytes ||
            signature is null || signature.Length != signaturePrefix.Length + 64 ||
            !signature.StartsWith(signaturePrefix, StringComparison.Ordinal))
            return false;

        Span<byte> supplied = stackalloc byte[32];
        if (!ReadHex(signature.AsSpan(signaturePrefix.Length), supplied)) return false;

        Span<byte> key = stackalloc byte[secret.Length];
        // v2 input, with no normalization: ASCII domain "." endpoint "." timestamp
        // "." delivery "." followed by the original raw body bytes.
        var routeBytes = endpointId is null ? 0 : EndpointBoundSigningDomain.Length + endpointId.Length + 2;
        Span<byte> prefix = stackalloc byte[routeBytes + timestamp.Length + deliveryId.Length + 2];
        Encoding.ASCII.GetBytes(secret.AsSpan(), key);
        var next = 0;
        if (endpointId is not null)
        {
            next += Encoding.ASCII.GetBytes(EndpointBoundSigningDomain.AsSpan(), prefix);
            prefix[next++] = (byte)'.';
            next += Encoding.ASCII.GetBytes(endpointId.AsSpan(), prefix[next..]);
            prefix[next++] = (byte)'.';
        }
        next += Encoding.ASCII.GetBytes(timestamp.AsSpan(), prefix[next..]);
        prefix[next++] = (byte)'.';
        next += Encoding.ASCII.GetBytes(deliveryId.AsSpan(), prefix[next..]);
        prefix[next] = (byte)'.';

        try
        {
            using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
            hmac.AppendData(prefix);
            hmac.AppendData(body);
            Span<byte> expected = stackalloc byte[32];
            if (!hmac.TryGetHashAndReset(expected, out var size) || size != expected.Length) return false;
            return CryptographicOperations.FixedTimeEquals(expected, supplied);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static bool IsValidDeliveryId(string value) =>
        value is { Length: > 0 and <= MaximumDeliveryIdLength } &&
        value.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-');

    private static bool ReadHex(ReadOnlySpan<char> hex, Span<byte> output)
    {
        int Nibble(char value) => value switch
        {
            >= '0' and <= '9' => value - '0',
            >= 'a' and <= 'f' => value - 'a' + 10,
            >= 'A' and <= 'F' => value - 'A' + 10,
            _ => -1
        };
        for (var i = 0; i < output.Length; ++i)
        {
            var high = Nibble(hex[2 * i]);
            var low = Nibble(hex[2 * i + 1]);
            if ((high | low) < 0) return false;
            output[i] = (byte)((high << 4) | low);
        }
        return true;
    }
}
