using System.Net;
using System.Net.Sockets;
using System.Text;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class OpenCodeServerProxyTests
{
    [Theory]
    [InlineData("https://host.example:8443", "*.example:8443", true)]
    [InlineData("https://host.example:8443", "*.example:443", false)]
    [InlineData("http://notexample", "example", false)]
    [InlineData("http://[::1]:8080", "[::1]:8080", true)]
    [InlineData("http://127.0.0.1", "127.0.0.0/8", true)]
    [InlineData("http://127.0.0.1", "192.0.2.0/24", false)]
    public void BypassIsOriginSpecificAndRedirectsAreDisabled(string url, string bypass, bool expected)
    {
        var target = new Uri(url);
        using var handler = Assert.IsType<HttpClientHandler>(ProviderSetup.CreateOpenCodeServerHandler(
            new(Proxy: new(Http: "http://127.0.0.1:2222", Https: "http://127.0.0.1:3333", NoProxy: bypass)), target, "*"));
        Assert.False(handler.AllowAutoRedirect);
        Assert.Equal(!expected, handler.UseProxy);
        if (!expected)
        {
            var configuredProxy = Assert.IsAssignableFrom<IWebProxy>(handler.Proxy);
            Assert.Equal(target.Scheme == "https" ? 3333 : 2222, configuredProxy.GetProxy(target)!.Port);
            Assert.True(configuredProxy.IsBypassed(new Uri("https://unrelated.example")));
            Assert.Null(configuredProxy.Credentials);
        }
    }

    [Fact]
    public void ProxyCredentialsAreRejectedWithoutEchoingThem()
    {
        var configuration = new ProviderConfiguration(ServerUrl: "http://127.0.0.1",
            Proxy: new(Http: "http://user:fixture-secret@127.0.0.1:7777"));
        var result = ProviderSetup.Validate(ProviderDriverKind.OpenCode, configuration, "");
        Assert.DoesNotContain("fixture-secret", Assert.IsType<string>(result));
    }

    [Fact]
    public async Task StartupUsesScopedProxyAndDoesNotFollowCrossOriginRedirect()
    {
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        using var target = new TcpListener(IPAddress.Loopback, 0);
        using var redirect = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        target.Start();
        redirect.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var server = $"http://{target.LocalEndpoint}/root";
        var config = new ProviderConfiguration(ServerUrl: server,
            Proxy: new(Http: $"http://{proxy.LocalEndpoint}", NoProxy: "other.example"));
        var setup = new ProviderSetup(Path.GetTempPath());
        var instance = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.OpenCode);
        var pending = setup.DetectAsync(instance with { Configuration = config }, "fixture-password", timeout.Token);
        await RespondViaProxyAsync("/api/info", "HTTP/1.1 404 Not Found\r\n");
        await RespondViaProxyAsync("/global/health", $"HTTP/1.1 302 Found\r\nLocation: http://{redirect.LocalEndpoint}/capture\r\n");
        Assert.Equal(ProviderHealth.Unverified, (await pending).Health);
        Assert.False(target.Pending());
        Assert.False(redirect.Pending());
        Assert.False(proxy.Pending());

        async Task RespondViaProxyAsync(string path, string statusAndHeaders)
        {
            using var accepted = await proxy.AcceptTcpClientAsync(timeout.Token);
            using var connection = accepted.GetStream();
            using var reader = new StreamReader(connection, leaveOpen: true);
            Assert.Equal($"GET {server}{path} HTTP/1.1", await reader.ReadLineAsync(timeout.Token));
            var headers = new List<string>();
            while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 } line) headers.Add(line);
            Assert.Contains(headers, line => string.Equals(line, "Authorization: Basic b3BlbmNvZGU6Zml4dHVyZS1wYXNzd29yZA==",
                StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(headers, line => line.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase));
            await connection.WriteAsync(Encoding.ASCII.GetBytes(
                statusAndHeaders + "Content-Length: 0\r\nConnection: close\r\n\r\n"), timeout.Token);
        }
    }
}
