using System.Globalization;
using System.Net;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    internal static HttpClient? CreateOpenCodeServerClient(ProviderConfiguration? configuration, Uri server)
    {
        var handler = CreateOpenCodeServerHandler(configuration, server,
            Environment.GetEnvironmentVariable("no_proxy") ?? Environment.GetEnvironmentVariable("NO_PROXY"));
        return handler is null ? null : new HttpClient(handler);
    }

    internal static HttpClientHandler? CreateOpenCodeServerHandler(
        ProviderConfiguration? configuration, Uri server, string? inheritedNoProxy)
    {
        if (configuration is not { RemoteHost.Length: 0, Proxy: { } proxy }) return null;
        if (ValidateProxySettings(proxy) is { } invalid) throw new InvalidOperationException(invalid);

        var explicitBypass = !string.IsNullOrWhiteSpace(proxy.NoProxy);
        var endpoint = (server.Scheme == Uri.UriSchemeHttps ? new[] { proxy.Https, proxy.Http, proxy.All }
            : [proxy.Http, proxy.All]).FirstOrDefault(value => !string.IsNullOrEmpty(value));
        if (endpoint is null && !explicitBypass) return null;

        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        if (OpenCodeServerBypassesProxy(server, explicitBypass ? proxy.NoProxy : inheritedNoProxy))
            handler.UseProxy = false;
        else if (endpoint is not null)
        {
            var uri = new Uri(endpoint);
            if (uri.Scheme is "socks4" or "socks4a" or "socks5" or "socks5h")
                uri = new UriBuilder(uri)
                {
                    Scheme = uri.Scheme == "socks5h" ? "socks5" : uri.Scheme,
                    Port = uri.Port < 0 ? 1080 : uri.Port
                }.Uri;
            handler.Proxy = new OpenCodeOriginProxy(server, uri);
        }
        // A bypass-only profile leaves unrelated origins on the desktop proxy.
        return handler;
    }

    private sealed class OpenCodeOriginProxy(Uri server, Uri endpoint) : IWebProxy
    {
        public ICredentials? Credentials { get => null; set { } }

        public Uri GetProxy(Uri destination) => IsBypassed(destination) ? destination : endpoint;

        public bool IsBypassed(Uri destination) => destination.Scheme != server.Scheme ||
            destination.Port != server.Port || !destination.IdnHost.Equals(server.IdnHost, StringComparison.OrdinalIgnoreCase);
    }

    private static bool OpenCodeServerBypassesProxy(Uri server, string? entries)
    {
        var host = server.IdnHost.Trim('[', ']').TrimEnd('.');
        var isAddress = IPAddress.TryParse(host, out var address);
        foreach (var entry in (entries ?? "").Split([',', ' ', '\t'],
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry == "*") return true;
            if (isAddress && entry.Contains('/') && IPNetwork.TryParse(entry, out var network) &&
                network.Contains(address!)) return true;
            var token = entry;
            var colon = token.LastIndexOf(':');
            var bracket = token.IndexOf(']');
            if (colon >= 0 && (bracket >= 0 ? colon > bracket : token.IndexOf(':') == colon))
            {
                if (!int.TryParse(token.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
                    port != server.Port) continue;
                token = token[..colon];
            }
            token = token.Trim('[', ']').TrimEnd('.');
            if (IPAddress.TryParse(token, out var expected))
            {
                if (isAddress && expected.Equals(address)) return true;
                continue;
            }

            if (isAddress) continue;
            var subdomainsOnly = token.StartsWith("*.", StringComparison.Ordinal);
            if (subdomainsOnly) token = token[2..];
            else if (token.StartsWith('.')) token = token[1..];
            if (token.Length > 0 && ((!subdomainsOnly && host.Equals(token, StringComparison.OrdinalIgnoreCase)) ||
                host.EndsWith("." + token, StringComparison.OrdinalIgnoreCase))) return true;
        }
        return false;
    }
}
