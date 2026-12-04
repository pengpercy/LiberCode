using System.Net;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CursorSdkStartupRetryTests
{
    [Theory]
    [InlineData("/v1/me")]
    [InlineData("/v1/models")]
    public async Task RetriesOnlyTheTimedOutRequest(string path)
    {
        var calls = new List<string>();
        using var client = new HttpClient(new Fixture(async (request, ct) =>
        {
            calls.Add(request);
            if (request == path && calls.Count(item => item == path) == 1)
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Response(HttpStatusCode.OK, request == "/v1/models"
                ? """{"items":[{"id":"model-1","displayName":"Model One"}]}"""
                : "{}");
        }));

        var (health, models) = await ProviderSetup.ReadCursorSdkStatusAsync(
            client, "fake-test-key", TimeSpan.FromMilliseconds(100), CancellationToken.None);

        Assert.Equal(ProviderHealth.Ready, health);
        Assert.Equal("model-1", Assert.Single(models).Id);
        Assert.Equal(2, calls.Count(item => item == path));
        Assert.Equal(3, calls.Count);
    }

    [Fact]
    public async Task SecondTimeoutIsUnverifiedWithoutAThirdRequest()
    {
        var calls = 0;
        using var client = new HttpClient(new Fixture(async (_, ct) =>
        {
            calls++;
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Response(HttpStatusCode.OK, "{}");
        }));

        var (health, models) = await ProviderSetup.ReadCursorSdkStatusAsync(
            client, "fake-test-key", TimeSpan.FromMilliseconds(100), CancellationToken.None);

        Assert.Equal(ProviderHealth.Unverified, health);
        Assert.Empty(models);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("/v1/me", HttpStatusCode.Unauthorized, ProviderHealth.SignedOut)]
    [InlineData("/v1/models", HttpStatusCode.Unauthorized, ProviderHealth.SignedOut)]
    [InlineData("/v1/me", HttpStatusCode.Forbidden, ProviderHealth.Unverified)]
    [InlineData("/v1/models", HttpStatusCode.PaymentRequired, ProviderHealth.Unverified)]
    [InlineData("/v1/models", HttpStatusCode.BadGateway, ProviderHealth.Unverified)]
    public async Task DoesNotRetryHttpFailures(string path, HttpStatusCode status, ProviderHealth expected)
    {
        var calls = new List<string>();
        using var client = new HttpClient(new Fixture((request, _) =>
        {
            calls.Add(request);
            return Task.FromResult(request == path
                ? Response(status, """{"error":{"code":"plan_required"}}""")
                : Response(HttpStatusCode.OK, "{}"));
        }));

        var (health, models) = await ProviderSetup.ReadCursorSdkStatusAsync(
            client, "fake-test-key", TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.Equal(expected, health);
        Assert.Empty(models);
        Assert.Equal(path == "/v1/me" ? 1 : 2, calls.Count);
        Assert.Equal(path, calls[^1]);
    }

    [Fact]
    public async Task DoesNotRetryWhenTheCallerCancels()
    {
        using var caller = new CancellationTokenSource();
        var calls = 0;
        using var client = new HttpClient(new Fixture((_, ct) =>
        {
            calls++;
            caller.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Response(HttpStatusCode.OK, "{}"));
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProviderSetup.ReadCursorSdkStatusAsync(
            client, "fake-test-key", TimeSpan.FromSeconds(10), caller.Token));

        Assert.Equal(1, calls);
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    private sealed class Fixture(Func<string, CancellationToken, Task<HttpResponseMessage>> read) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("api.cursor.com", request.RequestUri!.Host);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("fake-test-key", request.Headers.Authorization?.Parameter);
            return read(request.RequestUri.AbsolutePath, cancellationToken);
        }
    }
}
