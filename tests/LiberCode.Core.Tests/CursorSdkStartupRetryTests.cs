using System.Net;
using System.Globalization;
using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CursorSdkStartupRetryTests
{
    private const string User = """{"apiKeyName":"Fixture","createdAt":"2026-01-01"}""";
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
                : User);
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

    [Fact]
    public async Task CursorTimeoutCarriesItsDurationFromProbeIntoTheSettingsDetection()
    {
        var calls = 0;
        using var client = new HttpClient(new Fixture(async (_, ct) =>
        {
            ++calls;
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Response(HttpStatusCode.OK, "{}");
        }));
        var probe = await ProviderSetup.ReadCursorSdkProbeAsync(client, "fake-test-key", false,
            TimeSpan.FromMilliseconds(40), CancellationToken.None);
        Assert.Equal(2, calls);
        Assert.Equal(ProviderHealth.Unverified, probe.Health);

        var instance = new ProviderInstanceInfo("fixture", ProviderDriverKind.Cursor, "Fixture", "", true, false, []);
        var diagnostic = new ProviderDetection(instance, probe.Health);
        var apply = typeof(ProviderSetup).GetMethod("ApplyCursorSdkProbeDiagnostic", BindingFlags.NonPublic | BindingFlags.Static);
        var projected = apply?.Invoke(null, [diagnostic, probe]) as ProviderDetection
            ?? (diagnostic with { Detail = probe.Detail }); // Previous settings handoff omitted format arguments.

        Assert.True(projected.DetailValues is ["40"],
            "Cursor timeout duration must survive the handoff into settings feedback.");
        var rendered = string.Format(CultureInfo.InvariantCulture, projected.Detail!, projected.DetailValues!.Cast<object>().ToArray());
        Assert.Contains("40", rendered);
        Assert.DoesNotContain("{0}", rendered);
        Assert.Equal(ProviderHealth.Unverified, projected.Health);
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
                : Response(HttpStatusCode.OK, User));
        }));

        var (health, models) = await ProviderSetup.ReadCursorSdkStatusAsync(
            client, "fake-test-key", TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.Equal(expected, health);
        Assert.Empty(models);
        Assert.Equal(path == "/v1/me" ? 1 : 2, calls.Count);
        Assert.Equal(path, calls[^1]);
    }

    [Fact]
    public async Task EnterpriseAccountMayDenyAccountLabelsWithoutBlockingModels()
    {
        using var client = new HttpClient(new Fixture((path, _) => Task.FromResult(path == "/v1/me"
            ? Response(HttpStatusCode.Forbidden, """{"error":{"code":"policy","message":"not for logs"}}""")
            : Response(HttpStatusCode.OK, """{"items":[{"id":" m ","displayName":" Model ","aliases":[" alias ",""]},{"id":"m","displayName":"Duplicate"},{"id":"skip","displayName":" "}]}"""))));
        var probe = await ProviderSetup.ReadCursorSdkProbeAsync(client, "fake-test-key", true, TimeSpan.FromSeconds(1), default);
        Assert.Equal(ProviderHealth.Ready, probe.Health);
        var model = Assert.Single(probe.Models);
        Assert.Equal("m", model.Id);
        Assert.Equal("Model", model.Label);
        Assert.Equal("alias", Assert.Single(model.Aliases!));
        Assert.Null(probe.Detail);
    }

    [Theory]
    [InlineData("""{"error":{"code":"plan_required"}}""", true)]
    [InlineData("""{"code":"plan_required"}""", false)]
    public async Task PaidPlanIsNotReportedAsSignOut(string body, bool browser)
    {
        using var client = new HttpClient(new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.Forbidden, body))));
        var probe = await ProviderSetup.ReadCursorSdkProbeAsync(client, "fake-test-key", browser, TimeSpan.FromSeconds(1), default);
        Assert.Equal(ProviderHealth.Unverified, probe.Health);
        Assert.Contains("付费套餐", probe.Detail);
        Assert.Equal(!browser, probe.Detail!.Contains("CURSOR_API_KEY", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{}", ProviderHealth.Unverified)]
    [InlineData("""{"items":[]}""", ProviderHealth.Ready)]
    public async Task RecognizesAnExplicitEmptyCatalogButNotAResponseWithoutItems(string body, ProviderHealth expected)
    {
        using var client = new HttpClient(new Fixture((path, _) => Task.FromResult(Response(HttpStatusCode.OK, path == "/v1/me" ? User : body))));
        var probe = await ProviderSetup.ReadCursorSdkProbeAsync(client, "fake-test-key", false, TimeSpan.FromSeconds(1), default);
        Assert.Equal(expected, probe.Health);
        Assert.Empty(probe.Models);
        Assert.Contains(expected == ProviderHealth.Ready ? "未返回" : "请求失败", probe.Detail);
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
