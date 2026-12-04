using System.Net;
using System.Net.Sockets;

namespace LiberCode.Core.Preview;

public enum PreviewAddressError
{
    None,
    Empty,
    Malformed,
    UnsupportedScheme,
    Credentials,
    NetworkFile
}

public readonly record struct PreviewAddressResult(string? Address, PreviewAddressError Error)
{
    public bool IsAccepted => Address is not null && Error == PreviewAddressError.None;
}

/// <summary>Canonicalizes addresses for display only; never resolves DNS, opens files, or navigates.</summary>
public static class PreviewAddressPolicy
{
    private const int MaxAddressLength = 4096;

    public static PreviewAddressResult Normalize(string? input)
    {
        var raw = input?.Trim() ?? "";
        if (raw.Length == 0) return Reject(PreviewAddressError.Empty);
        if (raw.Length > MaxAddressLength || raw.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch) || ch == '\\'))
            return Reject(PreviewAddressError.Malformed);

        var web = raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        var file = raw.StartsWith("file://", StringComparison.OrdinalIgnoreCase);
        if (!web && !file)
        {
            if (IsLoopbackShorthand(raw)) raw = "http://" + raw;
            else if (raw.Contains("://", StringComparison.Ordinal) ||
                     Uri.TryCreate(raw, UriKind.Absolute, out var explicitAddress) && !explicitAddress.IsFile)
                return Reject(PreviewAddressError.UnsupportedScheme);
            else return Reject(PreviewAddressError.Malformed);
        }

        var authorityStart = raw.IndexOf("://", StringComparison.Ordinal) + 3;
        var remainder = raw.AsSpan(authorityStart);
        var authorityEnd = remainder.IndexOfAny('/', '?', '#');
        var authority = authorityEnd < 0 ? remainder : remainder[..authorityEnd];
        if (authority.Contains('@')) return Reject(PreviewAddressError.Credentials);
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString())
            return Reject(PreviewAddressError.Malformed);
        if (file)
        {
            // Existing explicit file links retain a label; no file reads are performed.
            if (authority.Length > 0 || uri.IsUnc || !uri.IsFile) return Reject(PreviewAddressError.NetworkFile);
            return new(uri.AbsoluteUri, PreviewAddressError.None);
        }
        if (uri.Host.Length == 0 || uri.Port is < 1 or > 65535) return Reject(PreviewAddressError.Malformed);
        if (uri.UserInfo.Length > 0) return Reject(PreviewAddressError.Credentials);
        return new(uri.AbsoluteUri, PreviewAddressError.None);
    }

    private static PreviewAddressResult Reject(PreviewAddressError reason) => new(null, reason);

    private static bool IsLoopbackShorthand(string value)
    {
        var endpoint = value.Split('/', '?', '#')[0];
        if (endpoint.StartsWith('['))
        {
            var close = endpoint.IndexOf(']');
            return close > 0 && (close == endpoint.Length - 1 || endpoint[close + 1] == ':') &&
                IPAddress.TryParse(endpoint[1..close], out var ipv6) && ipv6.AddressFamily == AddressFamily.InterNetworkV6 &&
                ipv6.ScopeId == 0 && IPAddress.IsLoopback(ipv6);
        }
        var colon = endpoint.IndexOf(':');
        var host = colon < 0 ? endpoint : endpoint[..colon];
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        // Numeric URI hosts can accept alternate integer forms. Only dotted
        // decimal loopback is a shorthand; all other destinations require a scheme.
        var octets = host.Split('.');
        return octets.Length == 4 && octets[0] == "127" && octets.All(part =>
            part.Length is > 0 and <= 3 && (part.Length == 1 || part[0] != '0') &&
            part.All(char.IsAsciiDigit) && byte.TryParse(part, out _));
    }
}
