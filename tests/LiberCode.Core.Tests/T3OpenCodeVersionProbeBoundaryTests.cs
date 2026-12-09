using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeVersionProbeBoundaryTests
{
    [Fact] // T3 versionProbe.test.ts:77 — transport error detail only.
    public async Task SyntheticTransportFailureDoesNotExposeAddressOrRawDiagnostic()
    {
        var address = new Uri("https://opencode-synthetic.invalid/");
        using var http = new HttpClient(new RefusedTransport());
        var probe = await ProviderSetup.ReadOpenCodeServerProbeAsync(address, "", default, http);

        Assert.Equal(ProviderHealth.Unverified, probe.Health);
        Assert.Null(probe.Version);
        Assert.Empty(probe.Models);
        Assert.Equal("无法连接到配置的 OpenCode 服务器。", probe.Detail);
    }

    private sealed class RefusedTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/global/health", request.RequestUri!.AbsolutePath);
            return Task.FromException<HttpResponseMessage>(
                new HttpRequestException($"fixture-only transport detail: {request.RequestUri}"));
        }
    }
}
