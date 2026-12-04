using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public class AcpPreviewStartupTests
{
    private const string V2 = """{"protocolVersion":2,"capabilities":{},"info":{"name":"fixture","version":"1"}}""";

    [Fact]
    public async Task OptInNegotiatesAndStartsFreshSessionWithoutPermissionsAuthOrPrompt()
    {
        var cwd = Path.GetFullPath("fixture with spaces");
        var methods = new List<string>();
        var result = await AcpClientDriver.StartPreviewSessionAsync(cwd, (body, cancellationToken) =>
        {
            var request = Parse("{" + body + "}");
            var method = request.GetProperty("method").GetString()!;
            methods.Add(method);
            var args = request.GetProperty("params");
            if (method == "initialize")
            {
                Assert.Equal(2, args.GetProperty("protocolVersion").GetInt32());
                Assert.Empty(args.GetProperty("capabilities").EnumerateObject());
                Assert.Equal("LiberCode", args.GetProperty("info").GetProperty("name").GetString());
                Assert.False(args.TryGetProperty("clientCapabilities", out _));
                return Task.FromResult(Parse(V2));
            }
            Assert.Equal(cwd, args.GetProperty("cwd").GetString());
            Assert.Empty(args.GetProperty("mcpServers").EnumerateArray());
            Assert.False(args.TryGetProperty("additionalDirectories", out _));
            return Task.FromResult(Parse("""{"sessionId":"new","configOptions":[],"availableCommands":[]}"""));
        }, CancellationToken.None);
        Assert.Equal(AcpInitializeContract.V2, result.Contract);
        Assert.Equal("new", result.Session.GetProperty("sessionId").GetString());
        Assert.Equal(new[] { "initialize", "session/new" }, methods);
    }

    [Fact]
    public async Task ExplicitV1DowngradeUsesExistingV1SessionShape()
    {
        var requests = 0;
        var result = await AcpClientDriver.StartPreviewSessionAsync(Path.GetFullPath("fixture"), (_, _) =>
            Task.FromResult(Parse(++requests == 1
                ? """{"protocolVersion":1,"agentCapabilities":{}}"""
                : """{"sessionId":"legacy","configOptions":null}""")), CancellationToken.None);
        Assert.Equal(2, requests);
        Assert.Equal(AcpInitializeContract.V1, result.Contract);
        Assert.Equal("legacy", result.Session.GetProperty("sessionId").GetString());
    }

    [Theory]
    [InlineData("""{"protocolVersion":2}""")]
    [InlineData("""{"protocolVersion":2,"capabilities":{},"info":{"name":"fixture"}}""")]
    [InlineData("""{"capabilities":{}}""")]
    [InlineData("""{"protocolVersion":"2"}""")]
    [InlineData("""{"protocolVersion":10}""")]
    public async Task InvalidVersionDoesNotSendSessionRequest(string initialized)
    {
        var requests = 0;
        var result = await AcpClientDriver.StartPreviewSessionAsync(Path.GetFullPath("fixture"), (_, _) =>
        {
            requests++;
            return Task.FromResult(Parse(initialized));
        }, CancellationToken.None);
        Assert.Equal(1, requests);
        Assert.Equal(JsonValueKind.Undefined, result.Session.ValueKind);
    }

    [Theory]
    [InlineData("""{"sessionId":" "}""")]
    [InlineData("""{"sessionId":"id","configOptions":null}""")]
    [InlineData("""{"sessionId":"id","availableCommands":{}}""")]
    public async Task OptInRejectsMalformedV2Setup(string session)
    {
        var requests = 0;
        var result = await AcpClientDriver.StartPreviewSessionAsync(Path.GetFullPath("fixture"), (_, _) =>
            Task.FromResult(Parse(++requests == 1 ? V2 : session)), CancellationToken.None);
        Assert.Equal(2, requests);
        Assert.Equal(AcpInitializeContract.V2, result.Contract);
        Assert.Equal(JsonValueKind.Undefined, result.Session.ValueKind);
    }

    [Fact]
    public async Task CancellationAfterInitializeDoesNotCreateSession()
    {
        using var cancellation = new CancellationTokenSource();
        var requests = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AcpClientDriver.StartPreviewSessionAsync(Path.GetFullPath("fixture"), (_, token) =>
            {
                Assert.Equal(cancellation.Token, token);
                requests++;
                cancellation.Cancel();
                return Task.FromResult(Parse(V2));
            }, cancellation.Token));
        Assert.Equal(1, requests);
    }

    [Fact]
    public void LiveV1ContractStillRejectsUnrequestedV2()
    {
        Assert.False(AcpClientDriver.SupportsInitializeResponse(Parse(V2)));
        Assert.Equal(AcpInitializeContract.UnsupportedVersion, AcpClientDriver.ReadInitializeContract(Parse(V2)));
        Assert.Throws<ArgumentOutOfRangeException>(() => AcpClientDriver.BuildInitializeBody(2, terminalAuth: true));
        Assert.Throws<ArgumentException>(() => AcpClientDriver.BuildSessionNewBody("relative", AcpInitializeContract.V2));
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
