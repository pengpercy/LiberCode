using System.Net;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ConfiguredOpenCodeVersionRoutingTests
{
    private static readonly Uri Address = new("https://fixture-opencode.invalid/prefix/");
    private const string V2Info = """{"version":"2.0.18","pid":64}""";
    private const string V1Health = """{"healthy":true,"version":"1.18.32"}""";
    private const string EmptyCatalog = """{"connected":[],"all":[]}""";

    [Fact]
    public async Task V2MetadataDoesNotCallLegacyHealthOrCatalog()
    {
        using var responses = new Replay((HttpStatusCode.OK, "application/json", V2Info));
        using var client = new HttpClient(responses);
        var result = await ProviderSetup.ReadOpenCodeServerProbeAsync(Address, "", default, client);

        Assert.Equal(new[] { "/prefix/api/info" }, responses.Paths);
        Assert.Equal("2.0.18", result.Version);
        Assert.Equal(ProviderHealth.ModelCatalogUnavailable, result.Health);
        Assert.Empty(result.Models);
    }

    [Theory]
    [InlineData("text/html", "<html>legacy</html>")]
    [InlineData("application/json", "{not json}")]
    [InlineData("application/json", """{"version":"2.0.18"}""")]
    public async Task LegacyHealthAndCatalogRemainAvailableWhenInfoDoesNotIdentifyV2(string media, string body)
    {
        using var responses = new Replay((HttpStatusCode.OK, media, body),
            (HttpStatusCode.OK, "application/json", V1Health),
            (HttpStatusCode.OK, "application/json", EmptyCatalog));
        using var client = new HttpClient(responses);
        var result = await ProviderSetup.ReadOpenCodeServerProbeAsync(Address, "", default, client);

        Assert.Equal(new[] { "/prefix/api/info", "/prefix/global/health", "/prefix/provider" }, responses.Paths);
        Assert.Equal("1.18.32", result.Version);
        Assert.Equal(ProviderHealth.ModelCatalogUnavailable, result.Health);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task V2InfoAuthRejectionStopsAndDoesNotEchoBodyOrAddress(HttpStatusCode status)
    {
        using var responses = new Replay((status, "application/json", "fixture-only rejection body"));
        using var client = new HttpClient(responses);
        var result = await ProviderSetup.ReadOpenCodeServerProbeAsync(Address, "", default, client);

        Assert.Equal(new[] { "/prefix/api/info" }, responses.Paths);
        Assert.Equal(ProviderHealth.SignedOut, result.Health);
        Assert.Null(result.Version);
        Assert.Equal("OpenCode 服务器拒绝了身份验证。请检查服务器 URL 和密码。", result.Detail);
    }

    private sealed class Replay(params (HttpStatusCode Status, string Media, string Body)[] responses) : HttpMessageHandler
    {
        internal List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(Address.Host, request.RequestUri!.Host);
            Assert.Null(request.Headers.Authorization);
            var (status, media, body) = responses[Paths.Count];
            Paths.Add(request.RequestUri.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, media),
            });
        }
    }
}
