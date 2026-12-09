using System.Net;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3CursorPassiveStatusTests
{
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task MissingConfiguredKeyDoesNotReadCatalog(string key)
    {
        using var handler = new OfflineStatus(HttpStatusCode.OK);
        using var client = new HttpClient(handler, disposeHandler: false);
        var result = await ProviderSetup.ReadCursorSdkProbeAsync(client, key, false, TimeSpan.FromSeconds(1), default);

        Assert.Equal(ProviderHealth.SignedOut, result.Health);
        Assert.Empty(result.Models);
        Assert.Contains("CURSOR_API_KEY", result.Detail);
        Assert.Empty(handler.Paths);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ProviderHealth.SignedOut, "CURSOR_API_KEY")]
    [InlineData(HttpStatusCode.ServiceUnavailable, ProviderHealth.Unverified, "请求失败")]
    public async Task AccountFailureDoesNotRequestModelsOrEchoBody(HttpStatusCode status, ProviderHealth health, string caption)
    {
        using var handler = new OfflineStatus(status);
        using var client = new HttpClient(handler, disposeHandler: false);
        var result = await ProviderSetup.ReadCursorSdkProbeAsync(client, "synthetic-input", false, TimeSpan.FromSeconds(1), default);

        Assert.Equal(health, result.Health);
        Assert.Empty(result.Models);
        Assert.Contains(caption, result.Detail);
        Assert.DoesNotContain("fixture-body-must-not-be-shown", result.Detail);
        Assert.Equal(new[] { "/v1/me" }, handler.Paths);
    }

    private sealed class OfflineStatus(HttpStatusCode status) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent("""{"error":{"code":"fixture","message":"fixture-body-must-not-be-shown"}}""")
            });
        }
    }
}
