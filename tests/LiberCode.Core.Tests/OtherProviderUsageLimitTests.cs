using System.Net;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class OtherProviderUsageLimitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("""{"name":"APIError","data":{"statusCode":429,"message":"throttled"}}""", true)]
    [InlineData("""{"name":"APIError","data":{"statusCode":402,"message":"no balance"}}""", false)]
    [InlineData("""{"name":"APIError","data":{"statusCode":503,"message":"429 usage limit"}}""", false)]
    [InlineData("""{"type":"provider.quota","status":402,"message":"no balance"}""", false)]
    [InlineData("""{"type":"provider.quota","status":429,"message":"quota exhausted"}""", true)]
    [InlineData("""{"type":"provider.rate-limit","message":"please wait"}""", true)]
    public void OpenCodeUsesTerminalProviderEvidenceAndNeverInfersReset(string raw, bool quota)
    {
        using var doc = JsonDocument.Parse(raw);
        var error = OpenCodeServerTurn.OpenCodeTerminalFailure(doc.RootElement, Now);
        Assert.Equal(ProviderStreamEventKind.Error, error.Kind);
        Assert.Equal(quota, error.UsageLimit is not null);
        Assert.Null(error.UsageLimit?.ResetAt);
    }

    [Theory]
    [InlineData("""{"type":"provider.unknown","message":"You've hit your 5-hour limit. Resets at 2026-12-06T11:30:00Z."}""", 90)]
    [InlineData("""{"type":"provider.unknown","message":"You've hit your 5-hour limit. Resets at 2026-12-06T09:30:00Z."}""", null)]
    [InlineData("""{"type":"provider.unknown","message":"You've hit your 5-hour limit. Resets at 11:30."}""", null)]
    public void OpenCodeAllowsOnlyCanonicalFutureBridgeReset(string raw, int? minuteOffset)
    {
        using var doc = JsonDocument.Parse(raw);
        var limit = Assert.IsType<ProviderUsageLimit>(OpenCodeServerTurn.OpenCodeTerminalFailure(doc.RootElement, Now).UsageLimit);
        Assert.Equal(minuteOffset is { } minutes ? Now.AddMinutes(minutes) : (DateTimeOffset?)null, limit.ResetAt);
    }

    [Fact]
    public async Task OpenCodeEmitsPartialTextThenExactlyOneQuotaError()
    {
        using var handler = new OpenCodeQuotaHandler();
        using var client = new HttpClient(handler);
        var request = new ProviderTurnRequest(Path.GetTempPath(), "fixture", new("local", ProviderDriverKind.OpenCode, "default", ""),
            RuntimeMode.Auto, InteractionMode.Default, Configuration: new(ServerUrl: "https://opencode.example"));
        var frames = new List<ProviderStreamEvent>();
        await foreach (var frame in OpenCodeServerTurn.ExecuteAsync(request, default, client)) frames.Add(frame);
        Assert.Equal("partial", frames[^2].Text);
        var error = Assert.Single(frames, x => x.Kind is ProviderStreamEventKind.Error or ProviderStreamEventKind.Completed);
        Assert.Equal(ProviderStreamEventKind.Error, error.Kind);
        Assert.NotNull(error.UsageLimit);
        Assert.Null(error.UsageLimit.ResetAt);
        Assert.False(handler.Aborted);
    }

    [Fact]
    public void MuseUsesLatestExhaustedWindowNotUnspentOrOlderWindow()
    {
        using var body = JsonDocument.Parse($$$"""
            {"terminal":"failed","error":{"quota":{"resetsAtMs":{{{Now.AddMinutes(20).ToUnixTimeMilliseconds()}}} },"message":"usage exhausted"}}
            """);
        using var usage = JsonDocument.Parse($$$"""
            {"window":{"usedPercent":85,"resetsAtMs":{{{Now.AddDays(7).ToUnixTimeMilliseconds()}}} },"weekly":{"usedPercent":100,"resetsAtMs":{{{Now.AddMinutes(50).ToUnixTimeMilliseconds()}}} } }
            """);
        var limit = Assert.IsType<ProviderUsageLimit>(ProviderSetup.MuseTerminalOutcome(body.RootElement, usage.RootElement, Now).UsageLimit);
        Assert.Equal(Now.AddMinutes(50), limit.ResetAt);
    }

    [Theory]
    [InlineData("failed", "HTTP 429 usage limit; resets at 2026-12-06T19:30:00+08:00", true, 90)]
    [InlineData("failed", "HTTP 429 usage limit; resets at 2026-12-06T17:30:00+08:00", true, null)]
    [InlineData("failed", "HTTP 429 transient load", false, null)]
    [InlineData("failed", "HTTP 402 quota", false, null)]
    [InlineData("cancelled", "HTTP 429 usage limit", false, null)]
    [InlineData("completed", "HTTP 429 usage limit", false, null)]
    public void MuseDoesNotConfuseTransportOrNonFailuresWithQuota(string terminal, string message, bool quota, int? minuteOffset)
    {
        using var body = JsonDocument.Parse($$$"""{"terminal":"{{{terminal}}}","error":{"message":"{{{message}}}"}}""");
        var result = ProviderSetup.MuseTerminalOutcome(body.RootElement, default, Now);
        Assert.Equal(quota, result.UsageLimit is not null);
        Assert.Equal(minuteOffset is { } minutes ? Now.AddMinutes(minutes) : (DateTimeOffset?)null, result.UsageLimit?.ResetAt);
    }

    [Fact]
    public async Task MuseRpcUsesAccountWideUsageAndIgnoresAnUnrelatedTerminalTurn()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-muse-quota-fixture-");
        try
        {
            var now = DateTimeOffset.UtcNow;
            var windowReset = now.AddHours(1).ToUnixTimeMilliseconds();
            var weeklyReset = now.AddHours(2).ToUnixTimeMilliseconds();
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "muse"), $$$$"""
                #!/bin/sh
                IFS= read -r line || exit 2
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{}}'
                IFS= read -r line || exit 3
                IFS= read -r line || exit 4
                session=${line#*'"sessionId":"'}
                session=${session%%'"'*}
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"session":{"sessionId":"'"$session"'"}}}'
                IFS= read -r line || exit 5
                turn=${line#*'"commandId":"'}
                turn=${turn%%'"'*}
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"turnId":"'"$turn"'"}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"usage/changed","params":{"observedAtMs":{{{{now.ToUnixTimeMilliseconds()}}}},"window":{"usedPercent":100,"resetsAtMs":{{{{windowReset}}}} },"weekly":{"usedPercent":100,"resetsAtMs":{{{{weeklyReset}}}} } } }'
                printf '%s\n' '{"jsonrpc":"2.0","method":"turn/completed","params":{"sessionId":"'"$session"'","turnId":"other-turn","terminal":"completed"}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"turn/completed","params":{"sessionId":"'"$session"'","turnId":"'"$turn"'","terminal":"failed","error":{"message":"429 quota","quota":{"resetsAtMs":{{{{windowReset}}}} } } } }'
                """);
            var request = new ProviderTurnRequest(root.FullName, "fixture", new("local", ProviderDriverKind.Muse, "default", ""),
                RuntimeMode.Auto, InteractionMode.Default, new(cli, [], new Dictionary<string, string>()));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var frames = new List<ProviderStreamEvent>();
            var driver = Assert.IsAssignableFrom<IStreamingProviderDriver>(new ProviderRouter().Resolve(ProviderDriverKind.Muse));
            await foreach (var frame in driver.ExecuteTurnAsync(request, timeout.Token)) frames.Add(frame);
            var error = Assert.Single(frames, x => x.Kind is ProviderStreamEventKind.Error or ProviderStreamEventKind.Completed);
            Assert.Equal(ProviderStreamEventKind.Error, error.Kind);
            Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(weeklyReset), error.UsageLimit?.ResetAt);
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class OpenCodeQuotaHandler : HttpMessageHandler
    {
        public bool Aborted { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/abort", StringComparison.Ordinal)) Aborted = true;
            var (payload, mime) = path switch
            {
                "/session" => ("""{"id":"fixture"}""", "application/json"),
                "/event" => ("", "text/event-stream"),
                "/session/fixture/message" =>
                    ("""{"info":{"error":{"name":"APIError","data":{"statusCode":429,"message":"fixture quota"}}},"parts":[{"type":"text","text":"partial"}]}""",
                        "application/json"),
                _ => ("{}", "application/json")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, mime) });
        }
    }
}
