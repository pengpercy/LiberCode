using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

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
public static partial class PreviewAddressPolicy
{
    private const int MaxAddressLength = 4096;

    public static PreviewAddressResult Normalize(string? input)
    {
        // A parser may silently strip CR/LF and tabs at the edges, making a
        // pasted multi-line address appear to name something else.
        if (input?.Any(char.IsControl) == true) return Reject(PreviewAddressError.Malformed);
        var raw = input?.Trim() ?? "";
        if (raw.Length == 0) return Reject(PreviewAddressError.Empty);
        if (raw.Length > MaxAddressLength || raw.Any(ch => char.IsWhiteSpace(ch) || ch == '\\'))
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
        if (file && (authority.Length > 0 || HasNetworkFilePrefix(remainder)))
            return Reject(PreviewAddressError.NetworkFile);
        if (file && !remainder.StartsWith("/", StringComparison.Ordinal)) return Reject(PreviewAddressError.Malformed);
        if (!file && (authority.IsEmpty || authority.Contains('%') || HasInvisibleAuthorityCharacter(authority)))
            return Reject(PreviewAddressError.Malformed);
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString())
            return Reject(PreviewAddressError.Malformed);
        if (file)
        {
            // Existing explicit file links retain a label; no file reads are performed.
            if (uri.IsUnc || !uri.IsFile) return Reject(PreviewAddressError.NetworkFile);
            return new(uri.AbsoluteUri, PreviewAddressError.None);
        }
        if (uri.UserInfo.Length > 0) return Reject(PreviewAddressError.Credentials);
        return IsUnambiguousWebAuthority(authority, uri)
            ? new(uri.AbsoluteUri, PreviewAddressError.None) : Reject(PreviewAddressError.Malformed);
    }

    private static bool HasNetworkFilePrefix(ReadOnlySpan<char> path) => path.StartsWith("//", StringComparison.Ordinal) ||
        path.StartsWith("/%2f", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/%5c", StringComparison.OrdinalIgnoreCase);

    private static bool IsUnambiguousWebAuthority(ReadOnlySpan<char> authority, Uri uri)
    {
        if (uri.Host.Length == 0 || uri.Port is < 1 or > 65535) return false;

        if (authority[0] == '[')
        {
            var close = authority.IndexOf(']');
            return close > 0 && IsExplicitPortValid(authority[(close + 1)..]) &&
                IPAddress.TryParse(authority[1..close], out var ipv6) &&
                ipv6.AddressFamily == AddressFamily.InterNetworkV6 && ipv6.ScopeId == 0 &&
                uri.HostNameType == UriHostNameType.IPv6;
        }

        var colon = authority.IndexOf(':');
        var host = colon < 0 ? authority : authority[..colon];
        if ((colon >= 0 && !IsExplicitPortValid(authority[colon..])) || host.IsEmpty) return false;
        var bareHost = host[^1] == '.' ? host[..^1] : host;
        if (IPAddress.TryParse(bareHost, out var ipv4) && ipv4.AddressFamily == AddressFamily.InterNetwork)
            return uri.HostNameType == UriHostNameType.IPv4 && host.SequenceEqual(ipv4.ToString().AsSpan());

        // Web URL implementations try to parse a numeric final label as an
        // IPv4 address rather than treating it as an ordinary DNS name.
        if (bareHost.IsEmpty || bareHost[0] == '.' || bareHost[^1] == '.' ||
            bareHost.Contains("..", StringComparison.Ordinal) || bareHost.Contains('。') || bareHost.Contains('．') || bareHost.Contains('｡'))
            return false;
        var lastLabel = bareHost[(bareHost.LastIndexOf('.') + 1)..];
        return uri.HostNameType == UriHostNameType.Dns && !LooksLikeNumericHostPart(lastLabel);
    }

    private static bool LooksLikeNumericHostPart(ReadOnlySpan<char> value)
    {
        bool hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (hex) value = value[2..];
        foreach (var ch in value)
            if (!(hex ? char.IsAsciiHexDigit(ch) : char.IsAsciiDigit(ch))) return false;
        return true;
    }

    private static bool HasInvisibleAuthorityCharacter(ReadOnlySpan<char> authority)
    {
        foreach (var rune in authority.EnumerateRunes())
            if (rune == Rune.ReplacementChar || Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format)
                return true;
        return false;
    }

    private static bool IsExplicitPortValid(ReadOnlySpan<char> suffix)
    {
        if (suffix.IsEmpty) return true;
        if (suffix[0] != ':' || suffix.Length is < 2 or > 6) return false;
        var port = 0;
        foreach (var ch in suffix[1..])
        {
            if (!char.IsAsciiDigit(ch)) return false;
            port = port * 10 + ch - '0';
        }
        return port is >= 1 and <= 65535;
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
