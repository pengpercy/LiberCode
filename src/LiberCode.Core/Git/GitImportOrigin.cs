using System.Security.Cryptography;
using System.Text;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

public sealed record GitImportOrigin(string ExactKey, string Label);
public sealed record GitImportOriginObservation(GitImportOrigin? Origin, bool IsOtherFolder);

// A local import presentation receipt, never an endpoint or execution route.
public static class GitImportOriginReader
{
    public static bool IsSupported => ProjectContentSearch.IsSupported;

    public static async Task<GitImportOrigin?> ReadAsync(string root, CancellationToken token = default) =>
        (await ObserveAsync(root, token).ConfigureAwait(false))?.Origin;

    // null = unknown; Other is only confirmed by exact pinned absence of .git.
    public static async Task<GitImportOriginObservation?> ObserveAsync(string root, CancellationToken token = default)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var bytes = await ProjectContentSearch.ReadImportOriginConfigAsync(root, budget.Token).ConfigureAwait(false);
            if (bytes is null) return null;
            if (bytes.AsSpan().SequenceEqual("OTHER\n"u8)) return new(null, true);
            return Parse(bytes) is { } origin ? new(origin, false) : null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
    }

    // Recognize a deliberately narrow ordinary Git config syntax. No includes,
    // escaping, continuations, legacy dotted syntax or ambiguous origin keys.
    public static GitImportOrigin? Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is 0 or > 16 * 1024) return null;
        foreach (var value in bytes)
            if (value is < 32 and not (9 or 10 or 13) or >= 127) return null;
        var source = Encoding.ASCII.GetString(bytes);
        string? url = null;
        var haveSection = false;
        var inOrigin = false;
        var seenOrigin = false;
        foreach (var line in source.Split('\n'))
        {
            var text = line.Trim();
            if (text.Length == 0 || text[0] is '#' or ';') continue;
            if (text.Contains('\\') || text.Contains('\r')) return null;
            if (text[0] == '[')
            {
                if (text[^1] != ']') return null;
                var section = text[1..^1].Trim();
                var separator = section.IndexOf(' ');
                var name = separator < 0 ? section : section[..separator];
                if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ||
                    name.Equals("include", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("includeIf", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("url", StringComparison.OrdinalIgnoreCase)) return null;
                var subsection = separator < 0 ? "" : section[(separator + 1)..].Trim();
                if (separator >= 0 && (subsection.Length < 2 || subsection[0] != '"' || subsection[^1] != '"' ||
                    subsection[1..^1].Contains('"'))) return null;
                inOrigin = name.Equals("remote", StringComparison.OrdinalIgnoreCase) && subsection == "\"origin\"";
                // Ambiguous remote section spelling is not a local receipt.
                if (name.Equals("remote", StringComparison.OrdinalIgnoreCase) &&
                    subsection.Equals("\"origin\"", StringComparison.OrdinalIgnoreCase) && !inOrigin) return null;
                if (inOrigin && seenOrigin) return null;
                seenOrigin |= inOrigin;
                haveSection = true;
                continue;
            }
            var equals = text.IndexOf('=');
            if (!haveSection || equals <= 0) return null;
            var key = text[..equals].Trim();
            if (key.Length == 0 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return null;
            if (!inOrigin || !key.Equals("url", StringComparison.OrdinalIgnoreCase)) continue;
            if (url is not null) return null;
            url = text[(equals + 1)..].Trim();
        }
        if (url is null || url.Length > 2048 ||
            !url.StartsWith("https://", StringComparison.Ordinal) ||
            url.Any(c => char.IsWhiteSpace(c) || c is '@' or '?' or '#' or '%' or '"' or '\\') ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.HostNameType != UriHostNameType.Dns ||
            uri.UserInfo.Length != 0 || uri.AbsolutePath.EndsWith('/') ||
            GitRepositoryKey.ForLocalRepositoryDisplay(url) is not { } safe) return null;
        // Raw origin spelling is never retained or displayed. Exact distinct
        // byte strings (scheme/port/case/path) cannot be merged by a lossy label.
        return new(Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(url))), safe.CanonicalKey);
    }
}
