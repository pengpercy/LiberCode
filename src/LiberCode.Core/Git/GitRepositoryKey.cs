// Adapted from T3 Code packages/shared/src/git.ts at 15a3ce8; see license in GitNamingPolicy.cs.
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

    [GeneratedRegex(@"^([a-z][a-z0-9+.-]*):\/\/(?:([^/?#]*)@)?([^?#]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlWithoutTail();

    private static string StripGitSuffix(string value) => value.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? value[..^4] : value;
    private static string CanonicalPath(string value) =>
        string.Join('/', value.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(segment =>
            Uri.EscapeDataString(Uri.UnescapeDataString(segment).ToLowerInvariant())
                .Replace("%21", "!", StringComparison.Ordinal).Replace("%27", "'", StringComparison.Ordinal)
                .Replace("%28", "(", StringComparison.Ordinal).Replace("%29", ")", StringComparison.Ordinal)
                .Replace("%2A", "*", StringComparison.Ordinal).ToLowerInvariant()));

    public static GitRemoteRepository? Parse(string value)
    {
        value = value.Trim().TrimEnd('/');
        if (value.Length > 8192 || value.Any(char.IsControl) || Helper().IsMatch(value)) return null;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "ssh" or "https" or "http" or "git")
        {
            var path = CanonicalPath(uri.AbsolutePath);
            if (uri.Host.Length > 0 && path.Contains('/')) return new(uri.Host.ToLowerInvariant(), StripGitSuffix(path));
            return null;
        }
        if (value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':') return null;
        var scp = Scp().Match(value);
        if (!scp.Success) return null;
        var host = scp.Groups[1].Value.ToLowerInvariant();
        if (host.StartsWith('['))
        {
            if (!Uri.TryCreate("ssh://" + host, UriKind.Absolute, out uri) || uri.HostNameType != UriHostNameType.IPv6) return null;
            host = uri.Host;
        }
        return new(host, StripGitSuffix(CanonicalPath(scp.Groups[2].Value)));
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
            if (!UrlWithoutTail().IsMatch(body) && Parse(body) is null && !Helper().IsMatch(body)) return null;
            var address = Normalize(body, depth + 1);
            return address is null ? null : helper.Groups[1].Value.ToLowerInvariant() + "::" + address;
        }
        if (Parse(value) is { } repository) return repository.Host + "/" + repository.Path;
        var match = UrlWithoutTail().Match(value);
        if (!match.Success)
        {
            // Unknown remote-shaped strings might contain a login or secret. Retain local
            // paths, but never turn an unparsed credential-looking string into a grouping key.
            return value.Contains('@') || value.Contains("://", StringComparison.Ordinal) ||
                (value.Contains(':') && !(value.Length > 2 && char.IsAsciiLetter(value[0]) && value[1] == ':'))
                ? null : StripGitSuffix(value).ToLowerInvariant();
        }
        var scheme = match.Groups[1].Value.ToLowerInvariant();
        var user = Uri.UnescapeDataString(match.Groups[2].Value).Split(':', 2)[0];
        var tail = match.Groups[3].Value.TrimEnd('/');
        var authority = tail.Split('/', 2)[0];
        // The regex fallback supports SSH userinfo tolerated by Git but not System.Uri.
        // Validate the credential-free authority independently before keeping any path.
        if (authority.Length == 0 || authority.Contains('@') || authority.Contains('\\') ||
            !Uri.TryCreate("https://" + authority + "/", UriKind.Absolute, out var endpoint) || endpoint.Host.Length == 0)
            return null;
        var login = scheme == "ssh" && user.Length > 0 &&
            user.All(c => char.IsAsciiLetterOrDigit(c) || c is '@' or '.' or '_' or '+' or '-')
            ? user + "@" : "";
        return StripGitSuffix(scheme + "://" + login + tail).ToLowerInvariant();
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
