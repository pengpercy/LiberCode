using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexUsageLimitWireTests
{
    [Theory]
    [InlineData("snapshot", 4133980800L, false)]
    [InlineData("account-read", 4133980900L, true)]
    [InlineData("scoped", 4133980900L, true)]
    [InlineData("push-wins", 4133981000L, true)]
    [InlineData("window-missing", null, true)]
    [InlineData("managed", null, false)]
    [InlineData("foreign", null, false)]
    [InlineData("retrying", null, false)]
    [InlineData("capacity", null, false)]
    [InlineData("retry-503", null, false)]
    [InlineData("overridden", null, false)]
    [InlineData("interrupted", null, false)]
    public async Task StreamsOnlyScopedTerminalQuota(string scenario, long? reset, bool readsAccount)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-codex-limit-");
        try
        {
            var path = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "codex-fixture"), Script);
            using var driver = new CodexCliDriver();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var request = new ProviderTurnRequest(root.FullName, "fixture", new("fixture", ProviderDriverKind.Codex, "fixture-model", ""),
                RuntimeMode.ApprovalRequired, InteractionMode.Default,
                new(path, [], new Dictionary<string, string> { ["CODEX_HOME"] = root.FullName, ["CASE"] = scenario, ["TZ"] = "Asia/Shanghai" }),
                scenario == "scoped" ? new(BinaryPath: path, HomePath: root.FullName) : null,
                Orchestrator: scenario == "scoped" ? new("/fixture/bridge", []) : null,
                ConversationOwnerId: scenario == "scoped" ? "scope-owner" : null,
                CodexThreadReuseScope: scenario == "scoped" ? "known-scope" : null);
            var events = new List<ProviderStreamEvent>();
            await foreach (var item in driver.ExecuteTurnAsync(request, timeout.Token)) events.Add(item);
            var error = Assert.Single(events, e => e.Kind == ProviderStreamEventKind.Error);
            if (scenario == "retry-503")
            {
                var retries = events.Where(e => e.Kind == ProviderStreamEventKind.ProviderRetryUpdated)
                    .Select(e => e.ProviderRetry!).ToArray();
                Assert.Equal(new[] { 1, 3, 3 }, retries.Select(item => item.Attempt));
                Assert.All(retries, item => Assert.Equal(5, item.MaxAttempts));
                Assert.Equal("stream disconnected: 503 Service Unavailable (Unable to connect)", retries[^1].Detail);
                Assert.Equal(ProviderStreamEventKind.Error, events[^1].Kind);
            }
            if (scenario is "capacity" or "foreign")
                Assert.DoesNotContain(events, e => e.Kind == ProviderStreamEventKind.ProviderRetryUpdated);
            Assert.Equal(readsAccount, File.Exists(Path.Combine(root.FullName, "account-read")));
            if (reset is not null || scenario is "managed" or "window-missing")
            {
                var limit = Assert.IsType<ProviderUsageLimit>(error.UsageLimit);
                Assert.NotNull(limit.ObservedAt);
                Assert.Equal(reset, limit.ResetAt?.ToUnixTimeSeconds());
                if (scenario == "managed") Assert.Contains("workspace", error.Text);
                else Assert.Equal("Asia/Shanghai", limit.TimeZoneId);
            }
            else Assert.Null(error.UsageLimit);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void CodexLocalClockFallbackRoundsPastTheMinuteAndAvoidsDSTOverlap()
    {
        var asia = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
        var at = new DateTimeOffset(2026, 12, 6, 13, 8, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 13, 11, 0, TimeSpan.Zero),
            CodexUsageLimit.MessageReset("Usage limit reached; Try again at 9:10 PM.", at, asia));
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 13, 11, 0, TimeSpan.Zero),
            CodexUsageLimit.MessageReset("Usage limit reached; try again at Dec 7th, 2026 9:10 PM.", at, asia));
        Assert.Null(CodexUsageLimit.MessageReset("Try again at 13:05 PM.", at, asia));
        Assert.Null(CodexUsageLimit.MessageReset("Try again at 9:07 PM.", at, asia));
        Assert.Null(CodexUsageLimit.MessageReset("Try again at 9:10 PM.", at, null));

        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var beforeOverlap = new DateTimeOffset(2026, 11, 1, 4, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 6, 31, 0, TimeSpan.Zero),
            CodexUsageLimit.MessageReset("Try again at 1:30 AM.", beforeOverlap, zone));
    }

    private const string Script = """
        #!/bin/sh
        if [ "$CASE" = scoped ] && [ "$#" -ne 1 ]; then exit 25; fi
        update() {
          printf '{"method":"account/rateLimits/updated","params":{"rateLimits":%s}}\n' "$1"
        }
        notification() {
          printf '{"method":"error","params":{"threadId":"native-fixture","turnId":"%s","willRetry":%s,"error":{"message":"Quota reached","codexErrorInfo":"usageLimitExceeded"}}}\n' "$1" "$2"
        }
        while IFS= read -r line; do
          id=${line#*\"id\":}; id=${id%%,*}
          case "$line" in
            *'"method":"initialize"'*) printf '{"id":%s,"result":{"userAgent":"fixture/0.156.1"}}\n' "$id" ;;
            *'"method":"initialized"'*) ;;
            *'"method":"thread/start"'*) printf '{"id":%s,"result":{"thread":{"id":"native-fixture"}}}\n' "$id" ;;
            *'"method":"turn/start"'*)
              printf '{"id":%s,"result":{"turn":{"id":"turn-fixture"}}}\n' "$id"
              error='{"message":"Quota reached","codexErrorInfo":"other"}'; status=failed
              case "$CASE" in
                snapshot)
                  update '{"limitId":"codex","primary":{"usedPercent":100,"resetsAt":4133980600}}'
                  update '{"limitId":"codex","secondary":{"usedPercent":100,"resetsAt":4133980800},"individualLimit":{"remainingPercent":1,"resetsAt":4133984200}}'
                  update '{"limitId":"premium","primary":{"usedPercent":100,"resetsAt":4133989999}}'
                  notification turn-fixture false ;;
                account-read|scoped|push-wins) error='{"message":"Quota reached","codexErrorInfo":{"responseTooManyFailedAttempts":{"httpStatusCode":429}}}' ;;
                window-missing)
                  update '{"limitId":"codex","primary":{"usedPercent":100,"resetsAt":4133980600},"secondary":{"usedPercent":100}}'
                  notification turn-fixture false ;;
                managed) error='{"message":"Quota reached","code":"subscription_sharing_workplace_individual_usage_limit_exceeded"}' ;;
                foreign) notification foreign-turn false ;;
                retrying) notification turn-fixture true ;;
                retry-503)
                  printf '%s\n' '{"method":"error","params":{"threadId":"foreign-thread","turnId":"turn-fixture","willRetry":true,"error":{"message":"Reconnecting... 8/8"}}}'
                  printf '%s\n' '{"method":"error","params":{"threadId":"native-fixture","turnId":"foreign-turn","willRetry":true,"error":{"message":"Reconnecting... 7/7"}}}'
                  printf '%s\n' '{"method":"error","params":{"threadId":"native-fixture","turnId":"turn-fixture","willRetry":true,"error":{"message":"Reconnecting... 1/5"}}}'
                  printf '%s\n' '{"method":"error","params":{"threadId":"native-fixture","turnId":"turn-fixture","willRetry":true,"error":{"message":"Reconnecting... 3/5"}}}'
                  printf '%s\n' '{"method":"error","params":{"threadId":"native-fixture","turnId":"turn-fixture","willRetry":false,"error":{"message":"provider failed","additionalDetails":"stream disconnected: 503 Service Unavailable (Unable to connect)"}}}'
                  error='{"message":"turn failed","codexErrorInfo":{"responseTooManyFailedAttempts":{"httpStatusCode":503}}}' ;;
                capacity) error='{"message":"Service overloaded","codexErrorInfo":{"responseTooManyFailedAttempts":{"httpStatusCode":503}}}' ;;
                overridden) notification turn-fixture false; error='{"message":"Quota reached","codexErrorInfo":"serverOverloaded"}' ;;
                interrupted) notification turn-fixture false; status=interrupted ;;
              esac
              printf '{"method":"turn/completed","params":{"threadId":"native-fixture","turn":{"id":"turn-fixture","status":"%s","error":%s}}}\n' "$status" "$error" ;;
            *'"method":"account/rateLimits/read"'*)
              : > "$CODEX_HOME/account-read"
              case "$CASE" in
                push-wins)
                  update '{"limitId":"codex","primary":{"usedPercent":100,"resetsAt":4133981000}}' ;;
                window-missing)
                  printf '{"id":%s,"error":{"code":-32601,"message":"Not supported"}}\n' "$id"; continue ;;
              esac
              printf '{"id":%s,"result":{"rateLimits":{"limitId":"premium","primary":{"usedPercent":100,"resetsAt":4133989999}},"rateLimitsByLimitId":{"codex":{"limitId":"codex","primary":{"usedPercent":100,"resetsAt":4133980900}}}}}\n' "$id" ;;
            *) exit 17 ;;
          esac
        done
        """;
}
