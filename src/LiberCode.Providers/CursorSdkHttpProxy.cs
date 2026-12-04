using System.Net;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private static readonly Uri CursorSdkApi = new("https://api.cursor.com");

    // Only the fixed Cursor API origin is evaluated here. No DNS, host or OS configuration is changed.
    internal static HttpClientHandler? CreateCursorSdkScopedHttpHandler(
        ProviderConfiguration? configuration, string? inheritedNoProxy)
    {
        if (configuration is not { RemoteHost.Length: 0, Proxy: { } proxy } ||
            ValidateProxySettings(proxy) is not null)
            return null;

        var explicitBypass = !string.IsNullOrWhiteSpace(proxy.NoProxy);
        var endpoint = new[] { proxy.Https, proxy.Http, proxy.All }.FirstOrDefault(value => !string.IsNullOrEmpty(value));
        if (endpoint is null && !explicitBypass) return null;
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        if (CursorApiBypassesProxy(explicitBypass ? proxy.NoProxy : inheritedNoProxy))
        {
            handler.UseProxy = false;
        }
        else if (endpoint is not null)
        {
            var uri = new Uri(endpoint);
            // SocketsHttpHandler's socks5 transport already resolves DNS at the proxy.
            if (uri.Scheme is "socks4" or "socks4a" or "socks5" or "socks5h")
                uri = new UriBuilder(uri)
                {
                    Scheme = uri.Scheme == "socks5h" ? "socks5" : uri.Scheme,
                    Port = uri.Port < 0 ? 1080 : uri.Port
                }.Uri;
            handler.Proxy = new WebProxy(uri);
        }
        return handler;
    }

    private static bool CursorApiBypassesProxy(string? entries)
    {
        var host = CursorSdkApi.IdnHost;
        foreach (var entry in (entries ?? "").Split([',', ' ', '\t'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry == "*") return true;
            var token = entry;
            var colon = token.IndexOf(':');
            if (colon >= 0)
            {
                if (!int.TryParse(token.AsSpan(colon + 1), out var port) || port != CursorSdkApi.Port)
                    continue;
                token = token[..colon];
            }
            token = token.TrimEnd('.');
            var subdomainsOnly = token.StartsWith("*.", StringComparison.Ordinal);
            if (subdomainsOnly) token = token[2..];
            else if (token.StartsWith('.')) token = token[1..];
            // Undici's environment proxy checks the apex and label-boundary subdomains.
            // An explicit "*." applies only to subdomains.
            if (token.Length > 0 && ((!subdomainsOnly && host.Equals(token, StringComparison.OrdinalIgnoreCase)) ||
                host.EndsWith("." + token, StringComparison.OrdinalIgnoreCase))) return true;
        }
        return false;
    }
}
