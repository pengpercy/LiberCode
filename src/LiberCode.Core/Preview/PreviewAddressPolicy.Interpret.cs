namespace LiberCode.Core.Preview;

/// <summary>Result for the address field only; never used as authorization to load an address.</summary>
public readonly record struct PreviewAddressInterpretation(PreviewAddressResult Result, int InputLength, string? Protocol);

public static partial class PreviewAddressPolicy
{
    private static readonly HashSet<string> DisplayProtocols = new(StringComparer.OrdinalIgnoreCase)
    {
        "http", "https", "about", "blob", "chrome", "data", "file", "ftp", "javascript", "mailto", "sms", "ssh", "tel",
        "view-source", "ws", "wss"
    };

    public static PreviewAddressInterpretation Interpret(string? input)
    {
        var strict = Normalize(input);
        var size = input?.Length ?? 0;
        var text = size > MaxAddressLength ? "" : input?.Trim() ?? "";
        string? protocol = null;
        PreviewAddressInterpretation Finish(PreviewAddressResult result) => new(result, size, protocol);
        if (!strict.IsAccepted && (text.Length == 0 || input?.Any(char.IsControl) == true || text.Contains('\\')))
            return Finish(strict);

        var relative = text.StartsWith("//", StringComparison.Ordinal);
        var explicitWeb = text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        var delimiter = text.IndexOf(':');
        if (delimiter > 0 && delimiter <= 11 && DisplayProtocols.Contains(text[..delimiter]))
            protocol = text[..delimiter].ToLowerInvariant() + ":";

        if (strict.IsAccepted || strict.Error is PreviewAddressError.Credentials or PreviewAddressError.NetworkFile)
            return Finish(strict);
        if (protocol is not null and not ("http:" or "https:"))
            return Finish(Reject(PreviewAddressError.UnsupportedScheme));

        var body = relative ? text[2..] : explicitWeb ? text[(delimiter + 3)..] : text;
        var end = body.AsSpan().IndexOfAny('/', '?', '#');
        var authority = end < 0 ? body : body[..end];
        var tail = end < 0 ? "" : body[end..];
        if (authority.Length == 0 || authority.Any(char.IsWhiteSpace)) return Finish(Reject(PreviewAddressError.Malformed));
        if (authority.Contains('@')) return Finish(Reject(PreviewAddressError.Credentials));
        if (!explicitWeb)
        {
            var host = authority;
            var colon = host.StartsWith('[') ? host.IndexOf(']') + 1 : host.IndexOf(':');
            var hostLength = colon > 0 ? colon : host.Length;
            host = host[..hostLength];
            var port = authority.AsSpan(hostLength);
            if (!IsExplicitPortValid(port)) return Finish(strict);
            if (port.IsEmpty && !host.Contains('.') && !host.StartsWith('[') &&
                !host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                return Finish(Reject(PreviewAddressError.Malformed));
            // Text with embedded spaces is not a request to search. Only an
            // explicit web address, or a local numeric-port path, can escape spaces.
            if (tail.Any(char.IsWhiteSpace) && (port.IsEmpty || !IsDisplayHttpHost(host) || !tail.StartsWith('/')))
                return Finish(Reject(PreviewAddressError.Malformed));
            protocol = IsDisplayHttpHost(host) ? "http:" : "https:";
        }

        // Escape only ASCII spaces in the resource portion, never the authority.
        // The strict authority validator still rejects browser-equivalent numeric
        // hosts, credentials, scope IDs, UNC paths, and invisible characters.
        if (tail.Any(ch => char.IsWhiteSpace(ch) && ch != ' ')) return Finish(Reject(PreviewAddressError.Malformed));
        var candidate = protocol + "//" + authority + tail.Replace(" ", "%20", StringComparison.Ordinal);
        return Finish(Normalize(candidate));
    }

    private static bool IsDisplayHttpHost(string host)
    {
        var hostname = host.EndsWith('.') ? host[..^1] : host;
        return hostname == "0.0.0.0" || IsLoopbackShorthand(hostname);
    }

    /// <summary>Current status/live-region display excludes resource paths, query, fragments and any embedded secrets.</summary>
    public static string RedactedDisplayLabel(string normalized)
    {
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var address)) return "";
        return address.Scheme is "http" or "https" && address.UserInfo.Length == 0
            ? address.GetLeftPart(UriPartial.Authority) : address.IsFile ? "file://" : "";
    }
}
