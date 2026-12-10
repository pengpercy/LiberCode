using System.Text.RegularExpressions;

namespace LiberCode.Providers;

internal static partial class AcpStderrExcerpt
{
    internal static string Sanitize(string text, params string?[] homes)
    {
        const int maxCharacters = 4096;
        var result = text.Replace("\0", "", StringComparison.Ordinal);
        foreach (var home in homes.Where(home => home is { Length: > 1 }).Distinct().OrderByDescending(home => home!.Length))
            result = result.Replace(home!, "~", OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        result = PairingUrl().Replace(result, "[pairing-url]");
        result = SignInUrl().Replace(result, "[sign-in-url]");
        result = Bearer().Replace(result, "Bearer [redacted]");
        result = Basic().Replace(result, "Authorization: Basic [redacted]");
        result = ApiKeyHeader().Replace(result, "x-api-key: [redacted]");
        result = SecretToken().Replace(result, "[redacted]").Trim();
        // Truncate after redaction to avoid exposing the suffix of a clipped token.
        return result.Length > maxCharacters ? result[^maxCharacters..] : result;
    }

    [GeneratedRegex(@"https?://[^\s]*/pair#[^\s]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PairingUrl();

    [GeneratedRegex(@"https?://accounts\.google\.com[^\s]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SignInUrl();

    [GeneratedRegex(@"\bBearer\s+[A-Za-z0-9._+=/\-]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"\bAuthorization:\s*Basic\s+\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Basic();

    [GeneratedRegex(@"\bx-api-key:\s*\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ApiKeyHeader();

    [GeneratedRegex(@"\b(?:sk-[A-Za-z0-9][A-Za-z0-9_-]{7,}|ghp_[A-Za-z0-9]+|xox[A-Za-z]-[A-Za-z0-9-]+)", RegexOptions.CultureInvariant)]
    private static partial Regex SecretToken();
}
