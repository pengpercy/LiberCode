using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpOpenCodeStartupTests
{
    [Theory]
    [InlineData("{}", true)]
    [InlineData("{\"protocolVersion\":1}", true)]
    [InlineData("{\"protocolVersion\":2}", false)]
    [InlineData("{\"protocolVersion\":\"1\"}", false)]
    [InlineData("{\"protocolVersion\":null}", false)]
    [InlineData("[]", false)]
    public void AcpAcceptsV1OrLegacyOmissionButNotExplicitMismatch(string json, bool expected)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected, AcpClientDriver.SupportsInitializeResponse(document.RootElement));
    }

    [Fact]
    public async Task AcpVersionMismatchStopsAtFirstHandshake()
    {
        if (OperatingSystem.IsWindows()) return;
        var temp = Directory.CreateTempSubdirectory("libercode-acp-handshake-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(temp.FullName, "agent"), """
                #!/bin/sh
                IFS= read -r line || exit 2
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":2}}'
                if IFS= read -r line; then printf '%s' "$line" > unexpected; fi
                """);
            var driver = new AcpClientDriver(ProviderDriverKind.AcpRegistry, "fixture", executable, []);
            var launch = new ProviderLaunch(executable, [], new Dictionary<string, string>());
            var request = new ProviderTurnRequest(temp.FullName, "test", new("fixture", ProviderDriverKind.AcpRegistry, "model", ""),
                RuntimeMode.FullAccess, InteractionMode.Default, launch);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var events = new List<ProviderStreamEvent>();
            await ExecutableFixture.RunAsync(async () =>
            {
                await foreach (var item in driver.ExecuteTurnAsync(request, timeout.Token)) events.Add(item);
            });
            var error = Assert.Single(events);
            Assert.Equal(ProviderStreamEventKind.Error, error.Kind);
            Assert.Contains("协议版本", error.Text);
            Assert.False(File.Exists(Path.Combine(temp.FullName, "unexpected")));
        }
        finally { temp.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "{}", ProviderHealth.SignedOut)]
    [InlineData(HttpStatusCode.Forbidden, "{}", ProviderHealth.SignedOut)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{}", ProviderHealth.Unverified)]
    [InlineData(HttpStatusCode.OK, "{}", ProviderHealth.Unverified)]
    [InlineData(HttpStatusCode.OK, "{\"connected\":[1]}", ProviderHealth.Unverified)]
    [InlineData(HttpStatusCode.OK, "{\"connected\":[]}", ProviderHealth.Unverified)]
    [InlineData(HttpStatusCode.OK, "{\"connected\":[],\"all\":[]}", ProviderHealth.SignedOut)]
    [InlineData(HttpStatusCode.OK, "{\"connected\":[\"fixture\"]}", ProviderHealth.Unverified)]
    [InlineData(HttpStatusCode.OK, "{\"connected\":[\"fixture\"],\"all\":[{\"id\":\"fixture\",\"models\":{}}]}", ProviderHealth.ModelCatalogUnavailable)]
    [InlineData(HttpStatusCode.OK, "{\"connected\":[\"fixture\"],\"all\":[{\"id\":\"fixture\",\"models\":{\"one\":{\"name\":\"One\"}}}]}", ProviderHealth.Ready)]
    public async Task OpenCodeReadinessRequiresMoreThanHttp200(HttpStatusCode status, string json, ProviderHealth expected)
    {
        using var handler = new CatalogHandler(status, json);
        using var client = new HttpClient(handler);

        var (health, models) = await ProviderSetup.ReadOpenCodeServerAsync(new Uri("https://offline.invalid/root"), "fixture-pass", default, client);

        Assert.Equal(expected, health);
        if (expected == ProviderHealth.Ready) Assert.Equal("fixture/one", Assert.Single(models).Id);
        else Assert.Empty(models);
    }

    private sealed class CatalogHandler(HttpStatusCode status, string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://offline.invalid/root/provider", request.RequestUri!.AbsoluteUri);
            Assert.Equal(new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:fixture-pass"))),
                request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
