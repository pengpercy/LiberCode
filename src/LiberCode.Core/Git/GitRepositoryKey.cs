// Adapted from T3 Code packages/shared/src/git.ts at 15a3ce8; see license in GitNamingPolicy.cs.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Git;

public sealed record GitRemoteRepository(string Host, string Path);

/// <summary>Lossy display/grouping keys only. Never use these keys for transport, access checks, or ownership.</summary>
public static partial class GitRepositoryKey
{
    [GeneratedRegex(@"^([a-z][a-z0-9+.-]*)::([\s\S]*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Helper();

    [GeneratedRegex(@"^(?:[^-@/\\:\s][^/\\:\s]*@)?(\[[0-9a-f:.]+\]|[^@:/\\\s\[\]]+):/?((?:[^/\s]| )+(?:/+(?:[^/\s]| )+)+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Scp();

    [GeneratedRegex(@"^([a-z][a-z0-9+.-]*)://([^/]*)(/.*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NetworkShape();

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static string StripGitSuffix(string value) => value.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? value[..^4] : value;

    private static string? CanonicalPath(string value, bool decodeEscapes, bool allowLiteralPercent = false)
    {
        var segments = value.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = decodeEscapes ? DecodeSegment(segments[i], allowLiteralPercent) : segments[i];
            if (segment is null || segment is "." or ".." || segment.Any(c => c is '/' or '\\' || char.IsControl(c))) return null;
            segments[i] = Uri.EscapeDataString(segment.ToLowerInvariant())
                .Replace("%21", "!", StringComparison.Ordinal).Replace("%27", "'", StringComparison.Ordinal)
                .Replace("%28", "(", StringComparison.Ordinal).Replace("%29", ")", StringComparison.Ordinal)
                .Replace("%2A", "*", StringComparison.Ordinal).ToLowerInvariant();
        }
        return string.Join('/', segments);
    }

    private static string? DecodeSegment(string value, bool allowLiteralPercent)
    {
        if (!value.Contains('%')) return value;
        var text = new StringBuilder(value.Length);
        var bytes = new byte[value.Length / 3];
        for (var offset = 0; offset < value.Length;)
        {
            if (value[offset] != '%')
            {
                text.Append(value[offset++]);
                continue;
            }

            var count = 0;
            while (offset + 2 < value.Length && value[offset] == '%' &&
                   byte.TryParse(value.AsSpan(offset + 1, 2), NumberStyles.AllowHexSpecifier,
                       CultureInfo.InvariantCulture, out var piece))
            {
                bytes[count++] = piece;
                offset += 3;
            }
            if (count == 0)
            {
                if (!allowLiteralPercent) return null;
                text.Append(value[offset++]);
                continue;
            }
            try { text.Append(StrictUtf8.GetString(bytes.AsSpan(0, count))); }
            catch (DecoderFallbackException) { return null; }
        }
        return text.ToString();
    }

    private sealed record NetworkMetadata(string Scheme, string Authority, string Host, string Login, string Path, bool Ssh);

    private static NetworkMetadata? ReadNetworkMetadata(string value)
    {
        var match = NetworkShape().Match(value);
        if (!match.Success) return null;
        var scheme = match.Groups[1].Value.ToLowerInvariant();
        var rawAuthority = match.Groups[2].Value;
        // Git URL userinfo may contain @, #, or ?. Strip against the last
        // @ before the first slash, not a general-purpose URI's query parser.
        var at = rawAuthority.LastIndexOf('@');
        var authority = rawAuthority[(at + 1)..];
        if (authority.Length == 0 || authority.Any(c => c is '@' or '\\' or '?' or '#' || char.IsWhiteSpace(c)) ||
            !Uri.TryCreate("https://" + authority + "/", UriKind.Absolute, out var endpoint) ||
            endpoint.Host.Length == 0 || endpoint.AbsolutePath != "/" || endpoint.UserInfo.Length > 0)
            return null;

        var ssh = scheme is "ssh" or "git+ssh" or "ssh+git";
        var login = ssh && at >= 0 ? Uri.UnescapeDataString(rawAuthority[..at]).Split(':', 2)[0] : "";
        if (!login.All(c => char.IsAsciiLetterOrDigit(c) || c is '@' or '.' or '_' or '+' or '-')) login = "";
        var path = match.Groups[3].Value;
        // Unlike HTTP(S), Git treats # as part of a raw SSH repository path;
        // no query-like suffix belongs in a persisted display/grouping key.
        var suffix = ssh ? path.IndexOf('?') : path.IndexOfAny(['?', '#']);
        return new(scheme, authority, endpoint.Host.ToLowerInvariant(), login,
            (suffix < 0 ? path : path[..suffix]).TrimEnd('/'), ssh);
    }

    public static GitRemoteRepository? Parse(string value)
    {
        value = value.Trim().TrimEnd('/');
        if (value.Length > 8192 || value.Any(char.IsControl) || Helper().IsMatch(value)) return null;
        if (value.Contains("://", StringComparison.Ordinal))
        {
            if (ReadNetworkMetadata(value) is not { } address ||
                address.Scheme is not ("ssh" or "http" or "https" or "git") ||
                CanonicalPath(address.Path, decodeEscapes: true, allowLiteralPercent: address.Ssh) is not { } path ||
                !path.Contains('/')) return null;
            return new(address.Host, StripGitSuffix(path));
        }

        if (value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':') return null;
        var scp = Scp().Match(value);
        if (!scp.Success) return null;
        var host = scp.Groups[1].Value.ToLowerInvariant();
        if (host.StartsWith('['))
        {
            if (!Uri.TryCreate("ssh://" + host, UriKind.Absolute, out var uri) || uri.HostNameType != UriHostNameType.IPv6) return null;
            host = uri.Host;
        }
        // SCP paths are literal: "%20" in an SCP remote names a distinct
        // repository from an HTTP URI whose %20 decodes to a real space.
        var scpPath = scp.Groups[2].Value.Split('?', 2)[0];
        var canonical = CanonicalPath(scpPath, decodeEscapes: false);
        return canonical is not null && canonical.Contains('/') ? new(host, StripGitSuffix(canonical)) : null;
    }

    public static string? Normalize(string value) => Normalize(value, 0);

    private static string? Normalize(string value, int depth)
    {
        value = value.Trim().TrimEnd('/');
        if (value.Length is 0 or > 8192 || depth >= 8 || value.Any(char.IsControl)) return null;
        var helper = Helper().Match(value);
        if (helper.Success)
        {
            var body = helper.Groups[2].Value.Trim();
            // An opaque helper address may be a command or credentials rather than a repository.
            if (!NetworkShape().IsMatch(body) && Parse(body) is null && !Helper().IsMatch(body)) return null;
            var address = Normalize(body, depth + 1);
            return address is null ? null : helper.Groups[1].Value.ToLowerInvariant() + "::" + address;
        }
        if (Parse(value) is { } repository) return repository.Host + "/" + repository.Path;
        if (value.Contains("://", StringComparison.Ordinal))
        {
            if (ReadNetworkMetadata(value) is not { } address ||
                CanonicalPath(address.Path, decodeEscapes: true, allowLiteralPercent: address.Ssh) is null)
                return null;
            var login = address.Login.Length > 0 ? address.Login + "@" : "";
            return StripGitSuffix(address.Scheme + "://" + login + address.Authority + address.Path).ToLowerInvariant();
        }
        // Reject opaque, credential-looking values rather than handing them to UI.
        return value.Contains('@') ||
            (value.Contains(':') && !(value.Length > 2 && char.IsAsciiLetter(value[0]) && value[1] == ':'))
            ? null : StripGitSuffix(value).ToLowerInvariant();
    }

    internal static GitDisplayRepositoryIdentity? ForLocalRepositoryDisplay(string value)
    {
        const int displayLimit = 2048;
        if (value.Length is 0 or > displayLimit || value.Any(char.IsControl) ||
            Parse(value) is not { } canonical ||
            !canonical.Host.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')) return null;

        string path, address;
        if (value.Contains("://", StringComparison.Ordinal))
        {
            if (ReadNetworkMetadata(value) is not { Scheme: "http" or "https" or "ssh" or "git" } network)
                return null;
            path = network.Path.Trim('/');
            // Reconstruct from the parsed host and strict path below; do not include
            // account names, passwords, ports or query/fragment fields.
            address = network.Scheme + "://" + network.Host + "/" + path;
        }
        else
        {
            var scp = Scp().Match(value);
            if (!scp.Success) return null;
            path = scp.Groups[2].Value.Split('?', 2)[0].Trim('/');
            // Keep only a conventional Git account if it was expressly configured.
            // Any other username is removed from the display projection.
            address = (value.StartsWith("git@", StringComparison.Ordinal) ? "git@" : "") +
                      canonical.Host + ":" + path;
        }
        // Only unambiguous repository segments qualify for these local labels.
        // In particular do not expose percent-escaped/control or path-only metadata.
        var segments = path.Split('/');
        if (segments.Length < 2 || segments.Any(segment => segment.Length == 0 || segment is "." or ".." ||
                !segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))) return null;
        return new(canonical.Host + "/" + canonical.Path, StripGitSuffix(path), address);
    }

    /// <summary>Processes ordered NUL-separated output of git config --get-regexp, without reading includes itself.</summary>
    internal static string? SelectConfiguredRemote(string output)
    {
        const string prefix = "remote.", suffix = ".url";
        string? first = null;
        foreach (var row in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = row.IndexOf('\n');
            if (separator <= 0 || separator >= row.Length - 1) continue;
            var key = row[..separator];
            if (!key.StartsWith(prefix, StringComparison.Ordinal) || !key.EndsWith(suffix, StringComparison.Ordinal) ||
                key.Length <= prefix.Length + suffix.Length) continue;
            var url = row[(separator + 1)..];
            if (string.IsNullOrWhiteSpace(url)) continue;
            if (key == "remote.origin.url") return url;
            first ??= url;
        }
        return first;
    }
}
