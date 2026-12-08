namespace LiberCode.Core.Orchestration;

public enum AppLinkKind { Invalid, BrowserWeb, BrowserInternal, ExternalAppCandidate }

/// <summary>Lexical classification only. No category authorizes routing, opening, or fetching a URL.</summary>
public static class AppLinkClassifier
{
    internal const int MaximumUrlLength = 8192;

    public static AppLinkKind Classify(string text) => Classify(text, out _);

    internal static AppLinkKind Classify(string text, out Uri? uri)
    {
        uri = null;
        if (text.Length is 0 or > MaximumUrlLength ||
            text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\')) return AppLinkKind.Invalid;
        var separator = text.IndexOf(':');
        // An absolute URI needs an explicit scheme; native drive paths and
        // relative text cannot be reinterpreted as a dispatcher destination.
        if (separator <= 0 || !Uri.CheckSchemeName(text[..separator]) ||
            !Uri.TryCreate(text, UriKind.Absolute, out var parsed) ||
            !text.AsSpan(0, separator).Equals(parsed.Scheme, StringComparison.OrdinalIgnoreCase))
            return AppLinkKind.Invalid;
        uri = parsed;
        return parsed.Scheme switch
        {
            "http" or "https" => AppLinkKind.BrowserWeb,
            "about" or "blob" or "chrome" or "data" or "devtools" or "file" or "filesystem" or
                "javascript" or "view-source" => AppLinkKind.BrowserInternal,
            _ => AppLinkKind.ExternalAppCandidate
        };
    }
}
