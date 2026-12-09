using System.Net;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeStatusCatalogBoundaryTests
{
    [Fact] // T3 status.test.ts:408,633; current native legacy catalog subset.
    public async Task EmptyLegacyCatalogCanBeReadAgainAndExplicitDeprecationIsRetained()
    {
        using var handler = new CatalogReplay();
        using var http = new HttpClient(handler);
        var syntheticOrigin = new Uri("https://opencode-catalog-synthetic.invalid/");
        var empty = await ProviderSetup.ReadOpenCodeServerProbeAsync(syntheticOrigin, "", default, http);
        Assert.Equal(ProviderHealth.ModelCatalogUnavailable, empty.Health);
        Assert.Empty(empty.Models);
        Assert.Equal("1.18.32", empty.Version);

        handler.Models = """
            "old":{"id":"old","name":"Old","status":"active","family":"fixture-line","release_date":"2026-01-01"},
            "new":{"id":"new","name":"New","status":"active","family":"fixture-line","release_date":"2026-02-01"},
            "deprecated":{"id":"deprecated","name":"Deprecated","status":"deprecated","family":"fixture-line"}
            """;
        var ready = await ProviderSetup.ReadOpenCodeServerProbeAsync(syntheticOrigin, "", default, http);
        Assert.Equal(ProviderHealth.Ready, ready.Health);
        Assert.Equal("1.18.32", ready.Version);
        Assert.Equal(3, ready.Models.Count);
        Assert.Equal("fixture/deprecated", Assert.Single(ready.Models, model => model.IsLegacy).Id);
        Assert.Equal(2, handler.CatalogReads);
    }

    private sealed class CatalogReplay : HttpMessageHandler
    {
        internal string Models { get; set; } = "";
        internal int CatalogReads { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = path switch
            {
                "/api/info" => "<html>legacy</html>",
                "/global/health" => """{"healthy":true,"version":"1.18.32"}""",
                "/provider" => """{"connected":["fixture"],"all":[{"id":"fixture","models":{""" +
                    Models + """}}]}""",
                _ => throw new InvalidOperationException("Unexpected fixture endpoint."),
            };
            if (path == "/provider") CatalogReads++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8,
                    path == "/api/info" ? "text/html" : "application/json"),
            });
        }
    }
}
