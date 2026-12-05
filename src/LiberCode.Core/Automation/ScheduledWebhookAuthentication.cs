using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Core.Automation;

public static class ScheduledWebhookAuthentication
{
    public const int MaximumBodyBytes = 256 * 1024;
    public const int MaximumDeliveryIdLength = 128;
    public const int MaximumClockSkewSeconds = 300;

    public static bool Verify(string secret, string timestamp, string deliveryId, string signature,
        ReadOnlySpan<byte> body, DateTimeOffset now)
    {
        if (secret is not { Length: > 0 and <= 128 } || secret.Any(c => c is < '!' or > '~') ||
            timestamp is not { Length: > 0 and <= 12 } || timestamp.Length > 1 && timestamp[0] == '0' ||
            timestamp.Any(c => c is < '0' or > '9') ||
            !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            Math.Abs(now.ToUnixTimeSeconds() - seconds) > MaximumClockSkewSeconds ||
            !IsValidDeliveryId(deliveryId) || body.Length > MaximumBodyBytes ||
            signature is not { Length: 71 } || !signature.StartsWith("sha256=", StringComparison.Ordinal))
            return false;

        Span<byte> supplied = stackalloc byte[32];
        if (!ReadHex(signature.AsSpan(7), supplied)) return false;

        Span<byte> key = stackalloc byte[secret.Length];
        Span<byte> prefix = stackalloc byte[timestamp.Length + deliveryId.Length + 2];
        Encoding.ASCII.GetBytes(secret.AsSpan(), key);
        var next = Encoding.ASCII.GetBytes(timestamp.AsSpan(), prefix);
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
