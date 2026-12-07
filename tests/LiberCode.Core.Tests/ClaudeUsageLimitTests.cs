using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeUsageLimitTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
    private const string Failed = """{"type":"result","subtype":"success","is_error":true,"terminal_reason":"api_error","result":"PRIVATE-FIXTURE"}""";
    private const string FiveHour = """{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","rateLimitType":"five_hour","resetsAt":1800003600}}""";

    [Fact]
    public void IndependentBlockingWindowsRequireTheLatestKnownReset()
    {
        var state = new ClaudeUsageLimit();
        state.Observe(ProviderWire.Parse(FiveHour));
        state.Observe(ProviderWire.Parse("""{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","rateLimitType":"seven_day","resetsAt":1800007200}}"""));
        var terminal = Assert.IsType<ProviderStreamEvent>(state.Terminal(ProviderWire.Parse(Failed), Now));
        Assert.Equal(ProviderStreamEventKind.Error, terminal.Kind);
        Assert.Equal(Now.AddHours(2), terminal.UsageLimit!.ResetAt);
        Assert.DoesNotContain("PRIVATE-FIXTURE", terminal.Text);

        state.Observe(ProviderWire.Parse("""{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","rateLimitType":"seven_day"}}"""));
        Assert.Null(state.Terminal(ProviderWire.Parse(Failed), Now)!.UsageLimit!.ResetAt);
        state.Observe(ProviderWire.Parse("""{"type":"rate_limit_event","rate_limit_info":{"status":"allowed_warning","rateLimitType":"seven_day"}}"""));
        Assert.Equal(Now.AddHours(1), state.Terminal(ProviderWire.Parse(Failed), Now)!.UsageLimit!.ResetAt);
    }

    [Theory]
    [InlineData("""{"type":"assistant","error":"rate_limit","api_error_params":{"rate_limit_info":{"status":"rejected","rateLimitType":"five_hour","resetsAt":1800003600}}}""", true)]
    [InlineData("""{"type":"assistant","error":"rate_limit","api_error_params":{"rate_limit_info":{"status":"rejected","rateLimitType":"five_hour","resetsAt":1800003600,"overageInUse":true}}}""", false)]
    [InlineData("""{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","rateLimitType":"five_hour","resetsAt":1800003600,"overageStatus":"allowed_warning"}}""", false)]
    [InlineData("""{"type":"system","subtype":"api_retry","error_status":429}""", false)]
    public void AssistantFallbackIsTypedWithoutTreatingOverageOrInternalRetriesAsBlocked(string frame, bool blocked)
    {
        var state = new ClaudeUsageLimit();
        state.Observe(ProviderWire.Parse(frame));
        Assert.Equal(blocked, state.Terminal(ProviderWire.Parse(Failed), Now) is not null);
    }

    [Theory]
    [InlineData(429, "api_error", true, true)]
    [InlineData(401, "api_error", true, false)]
    [InlineData(402, "api_error", true, false)]
    [InlineData(403, "api_error", true, false)]
    [InlineData(529, "api_error", true, false)]
    [InlineData(503, "api_error", true, false)]
    [InlineData(0, "success", false, false)]
    [InlineData(0, "interrupt", true, false)]
    public void TerminalClassExcludesAccountAndTransportErrors(int status, string reason, bool isError, bool blocked)
    {
        var state = new ClaudeUsageLimit();
        state.Observe(ProviderWire.Parse(FiveHour));
        var frame = $$"""{"type":"result","subtype":"success","api_error_status":{{status}},"terminal_reason":"{{reason}}","is_error":{{(isError ? "true" : "false")}}}""";
        Assert.Equal(blocked, state.Terminal(ProviderWire.Parse(frame), Now) is not null);
    }

    [Theory]
    [InlineData(429, "API Error: Request rejected (429) · All credentials for model claude-opus are cooling down (reset after 1h) (last error: nested (reset after 2h))", 3600)]
    [InlineData(429, "API Error: Request rejected (429) · All credentials for model claude-opus are cooling down (last error: nested (reset after 2h))", 0)]
    [InlineData(503, "API Error: 503 [claude/opus] [429]: {\"type\":\"error\",\"error\":{\"type\":\"rate_limit_error\",\"message\":\"Please try again later.\"}} (reset after 1m2s).", 62)]
    public void RecognizesOnlyTheGatewayCooldownNotNestedVendorText(int status, string diagnostic, int seconds)
    {
        var state = new ClaudeUsageLimit();
        var frame = JsonSerializer.Serialize(new { type = "result", subtype = "success", terminal_reason = "api_error",
            is_error = true, api_error_status = status, result = diagnostic });
        var limit = state.Terminal(ProviderWire.Parse(frame), Now)?.UsageLimit;
        Assert.NotNull(limit);
        Assert.Equal(seconds == 0 ? (DateTimeOffset?)null : Now.AddSeconds(seconds), limit.ResetAt);
    }

    [Theory]
    [InlineData("same", true, true)]
    [InlineData("different", true, false)]
    [InlineData("absent", true, false)]
    [InlineData("different", false, false)]
    [InlineData("absent", false, true)]
    public async Task ExactContinuationRequiresNativeIdentityBeforeWritingThePrompt(
        string reportedIdentity, bool strict, bool shouldSend)
    {
        if (OperatingSystem.IsWindows()) return;
        const string originalSession = "70cd36ea-804c-4d12-aaa1-cee2312067e8";
        const string foreignSession = "70cd36ea-804c-4d12-aaa1-cee2312067e9";
        var root = Directory.CreateTempSubdirectory("libercode-claude-exact-");
        try
        {
            var report = reportedIdentity == "absent" ? ":" :
                "printf '%s\n' '" + JsonSerializer.Serialize(new
                {
                    type = "system", subtype = "init",
                    session_id = reportedIdentity == "same" ? originalSession : foreignSession
                }) + "'";
            var fixture = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "claude-fixture"), $$$$"""
                #!/bin/sh
                IFS= read -r init || exit 2
                {{{{report}}}}
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
                if IFS= read -r prompt; then printf '%s\n' "$prompt" > sent; else exit 0; fi
                printf '%s\n' '{"type":"result","subtype":"success","is_error":false,"result":"done"}'
                """);
            var request = new ProviderTurnRequest(root.FullName, "Continue where you left off.",
                new("fixture", ProviderDriverKind.Claude, "test", "default"), RuntimeMode.ApprovalRequired,
                InteractionMode.Default, new(fixture, [], new Dictionary<string, string>()),
                ResumeSessionId: originalSession, RequireExactResume: strict);
            using var driver = new ClaudeCliDriver();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var received = await ExecutableFixture.RunAsync(async () =>
            {
                var events = new List<ProviderStreamEvent>();
                await foreach (var item in driver.ExecuteTurnAsync(request, timeout.Token)) events.Add(item);
                return events;
            });
            Assert.Equal(shouldSend, File.Exists(Path.Combine(root.FullName, "sent")));
            var terminal = Assert.Single(received, e => e.Kind is ProviderStreamEventKind.Error or ProviderStreamEventKind.Completed);
            Assert.Equal(shouldSend ? ProviderStreamEventKind.Completed : ProviderStreamEventKind.Error, terminal.Kind);
            if (!shouldSend) Assert.Contains("未发送继续消息", terminal.Text);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("root", true)]
    [InlineData("child", false)]
    [InlineData("other-session", false)]
    [InlineData("authentication", false)]
    [InlineData("successful", false)]
    [InlineData("disconnect", false)]
    public async Task DriverOnlyEmitsTypedLimitForAFailedRootTurn(string scenario, bool expected)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-claude-limit-");
        try
        {
            var resetSeconds = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
            var rate = JsonSerializer.Serialize(new
            {
                type = "rate_limit_event",
                parent_tool_use_id = scenario == "child" ? "child" : null,
                session_id = scenario == "other-session" ? "70cd36ea-804c-4d12-aaa1-cee2312067e9" : null,
                rate_limit_info = new { status = "rejected", rateLimitType = "five_hour", resetsAt = resetSeconds }
            });
            var result = scenario switch
            {
                "authentication" => """printf '%s\n' '{"type":"assistant","error":"authentication_failed"}' '""" + Failed + "'",
                "successful" => """printf '%s\n' '{"type":"result","subtype":"success","is_error":false,"result":"done"}'""",
                "disconnect" => "exit 1",
                _ => """printf '%s\n' '""" + Failed + "'"
            };
            var fixture = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "claude-fixture"), $$$$"""
                #!/bin/sh
                IFS= read -r init || exit 2
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
                IFS= read -r prompt || exit 3
                printf '%s\n' '{"type":"system","subtype":"init","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8"}'
                printf '%s\n' '{{{{rate}}}}'
                {{{{result}}}}
                """);
            var request = new ProviderTurnRequest(root.FullName, "fixture prompt",
                new("fixture", ProviderDriverKind.Claude, "test", "default"), RuntimeMode.ApprovalRequired,
                InteractionMode.Default, new(fixture, [], new Dictionary<string, string>()));
            using var driver = new ClaudeCliDriver();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var received = new List<ProviderStreamEvent>();
                await foreach (var item in driver.ExecuteTurnAsync(request, timeout.Token)) received.Add(item);
                return received;
            });

            var terminal = Assert.Single(events, e => e.Kind is ProviderStreamEventKind.Error or ProviderStreamEventKind.Completed);
            Assert.Equal(expected, terminal.UsageLimit is not null);
            if (expected) Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(resetSeconds), terminal.UsageLimit!.ResetAt);
            if (scenario == "successful") Assert.Equal(ProviderStreamEventKind.Completed, terminal.Kind);
        }
        finally { root.Delete(recursive: true); }
    }
}
