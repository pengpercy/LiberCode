using System.Diagnostics;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeLiveQueryTests : IDisposable
{
    private const string NativeId = "70cd36ea-804c-4d12-aaa1-cee2312067e8";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-claude-live-");

    [Fact]
    public async Task ConcurrentTurnsCannotClaimAnotherActiveOwnerOrNativeSession()
    {
        using var cache = new ClaudeLiveQuerySlot(TimeSpan.FromSeconds(20));
        var first = cache.NewTurn("first");
        Assert.False(first.Blocked);
        Assert.True(cache.NewTurn("first").Blocked);
        Assert.True(await cache.TryClaimSessionAsync(first, NativeId));
        var second = cache.NewTurn("second");
        Assert.False(second.Blocked);
        Assert.False(await cache.TryClaimSessionAsync(second, NativeId));
        Assert.True(await cache.TryClaimSessionAsync(second, "e92221c4-f319-40dc-bd8c-b0bd02fdddb7"));
        cache.EndTurn(second);
        cache.EndTurn(first);
        var later = cache.NewTurn("second");
        Assert.True(await cache.TryClaimSessionAsync(later, NativeId));
        cache.EndTurn(later);
    }

    [Theory]
    [InlineData("warm", true)]
    [InlineData("interleaved", true)]
    [InlineData("old-cli", false)]
    [InlineData("background", false)]
    [InlineData("late", false)]
    [InlineData("owner", false)]
    [InlineData("credential", false)]
    [InlineData("policy", false)]
    public async Task SecondTurnReusesOnlyAProvenIdleMatchingProcess(string scenario, bool shouldReuse)
    {
        if (OperatingSystem.IsWindows()) return;
        var executable = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "claude"), """
            #!/bin/sh
            [ "$CLAUDE_CODE_SDK_READS_SESSION_STATE" = 1 ] || exit 15
            case " $* " in *" --libercode-live-query "*) exit 16;; esac
            printf '%s\n' "$$" >> launches
            IFS= read -r init || exit 2
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
            first=yes
            while IFS= read -r attach; do
                printf '%s\n' "$attach" >> attaches
                attach_id=$(printf '%s' "$attach" | sed -n 's/.*"request_id":"\([^"]*\)".*/\1/p')
                printf '{"type":"control_response","response":{"subtype":"success","request_id":"%s","response":{"added":["libercode"],"removed":[],"errors":{}}}}\n' "$attach_id"
                IFS= read -r prompt || exit 3
                printf '%s\n' "$prompt" >> prompts
                printf '%s\n' "$$" >> prompt-pids
                if [ "$FIXTURE_SCENARIO" != old-cli ]; then
                    printf '%s\n' '{"type":"system","subtype":"session_state_changed","state":"running"}'
                fi
                if [ "$first" = yes ]; then
                    printf '{"type":"system","subtype":"init","session_id":"%s"}\n' "${FIXTURE_SESSION:-70cd36ea-804c-4d12-aaa1-cee2312067e8}"
                    first=no
                fi
                if [ "$FIXTURE_SCENARIO" = background ]; then
                    printf '%s\n' '{"type":"system","subtype":"task_started","task_id":"worker-1"}'
                fi
                printf '%s\n' '{"type":"result","is_error":false,"result":"done"}'
                if [ "$FIXTURE_SCENARIO" != old-cli ]; then
                    printf '%s\n' '{"type":"system","subtype":"session_state_changed","state":"idle"}'
                fi
                IFS= read -r detach || exit 4
                printf '%s\n' "$detach" >> detaches
                detach_id=$(printf '%s' "$detach" | sed -n 's/.*"request_id":"\([^"]*\)".*/\1/p')
                printf '{"type":"control_response","response":{"subtype":"success","request_id":"%s","response":{"added":[],"removed":["libercode"],"errors":{}}}}\n' "$detach_id"
                if [ "$FIXTURE_SCENARIO" = late ] && [ ! -f wake ]; then
                    (while [ ! -f wake ]; do sleep 0.02; done
                     printf '%s\n' '{"type":"control_request","request_id":"stale","request":{"subtype":"can_use_tool","tool_name":"Write","input":{}}}' ) &
                fi
            done
            """);
        var launch = new ProviderLaunch(executable, [ClaudeCliDriver.LiveQueryArgument], new Dictionary<string, string>
        {
            ["ANTHROPIC_API_KEY"] = "fixture-key",
            ["ANTHROPIC_AUTH_TOKEN"] = "",
            ["FIXTURE_SCENARIO"] = scenario
        });
        var request = new ProviderTurnRequest(_root.FullName, "unique first message", new("fixture", ProviderDriverKind.Claude, "test", "default"),
            RuntimeMode.ApprovalRequired, InteractionMode.Default, launch, ConversationOwnerId: "thread-1",
            Orchestrator: new("/fixture/bridge", ["turn-one-only"]));
        using var driver = new ClaudeCliDriver(TimeSpan.FromSeconds(3));
        await ExecutableFixture.RunAsync(async () =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            await AssertTurnAsync(driver, request, "starting", deadline.Token);
            if (scenario == "late")
            {
                var previous = int.Parse(Assert.Single(await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "launches"), deadline.Token)));
                await File.WriteAllTextAsync(Path.Combine(_root.FullName, "wake"), "", deadline.Token);
                while (IsRunning(previous)) await Task.Delay(20, deadline.Token);
            }
            if (scenario == "interleaved")
            {
                const string otherSession = "e92221c4-f319-40dc-bd8c-b0bd02fdddb7";
                await AssertTurnAsync(driver, request with
                {
                    Prompt = "intervening thread prompt",
                    ConversationOwnerId = "another-thread",
                    Launch = launch with
                    {
                        Environment = new Dictionary<string, string>(launch.Environment) { ["FIXTURE_SESSION"] = otherSession }
                    },
                    Orchestrator = new("/fixture/bridge", ["different-owner-only"])
                }, "starting", deadline.Token, otherSession);
            }
            var next = request with
            {
                ResumeSessionId = NativeId,
                Prompt = "unique second message",
                ConversationOwnerId = scenario == "owner" ? "thread-2" : request.ConversationOwnerId,
                RuntimeMode = scenario == "policy" ? RuntimeMode.AutoAcceptEdits : request.RuntimeMode,
                Launch = scenario == "credential" ? launch with
                {
                    Environment = new Dictionary<string, string>(launch.Environment)
                    {
                        ["ANTHROPIC_API_KEY"] = "changed-key"
                    }
                } : launch,
                Orchestrator = new("/fixture/bridge", ["turn-two-only"])
            };
            await AssertTurnAsync(driver, next, shouldReuse ? "ready" : "resume", deadline.Token);
        });
        var launches = await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "launches"));
        var pids = await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "prompt-pids"));
        var prompts = await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "prompts"));
        var attaches = await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "attaches"));
        var detaches = await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "detaches"));
        Assert.Equal(shouldReuse && scenario != "interleaved" ? 1 : 2, launches.Length);
        var turnCount = scenario == "interleaved" ? 3 : 2;
        Assert.Equal(turnCount, pids.Length);
        Assert.Equal(shouldReuse, pids[0] == pids[^1]);
        if (scenario == "interleaved") Assert.NotEqual(pids[0], pids[1]);
        Assert.Equal(turnCount, prompts.Length);
        Assert.Contains("unique first message", prompts[0]);
        Assert.Contains("unique second message", prompts[^1]);
        Assert.DoesNotContain("unique first message", prompts[^1]);
        Assert.Equal(turnCount, attaches.Length);
        Assert.Contains("turn-one-only", attaches[0]);
        Assert.DoesNotContain("turn-one-only", attaches[^1]);
        Assert.Contains("turn-two-only", attaches[^1]);
        Assert.Equal(turnCount, detaches.Length);
        using var detach = JsonDocument.Parse(detaches[0]);
        Assert.Empty(detach.RootElement.GetProperty("request").GetProperty("servers").EnumerateObject());
    }

    [Theory]
    [InlineData("foreign-result")]
    [InlineData("foreign-approval")]
    [InlineData("reused-approval")]
    [InlineData("late-after-result")]
    public async Task ParkedQueryRejectsForeignFramesAndCannotGrantAnOldApproval(string scenario)
    {
        if (OperatingSystem.IsWindows()) return;
        var executable = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "claude"), """
            #!/bin/sh
            IFS= read -r init || exit 2
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
            turn=0
            while IFS= read -r attach; do
                attach_id=$(printf '%s' "$attach" | sed -n 's/.*"request_id":"\([^"]*\)".*/\1/p')
                printf '{"type":"control_response","response":{"subtype":"success","request_id":"%s","response":{"added":["libercode"],"removed":[],"errors":{}}}}\n' "$attach_id"
                IFS= read -r prompt || exit 3
                printf '%s\n' "$prompt" >> prompts
                turn=$((turn+1))
                printf '%s\n' '{"type":"system","subtype":"session_state_changed","state":"running"}'
                if [ "$turn" = 1 ]; then
                    printf '%s\n' '{"type":"system","subtype":"init","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8"}'
                    printf '%s\n' '{"type":"control_request","request_id":"replayed","request":{"subtype":"can_use_tool","tool_name":"Read","input":{"file_path":"fixture"}}}'
                    IFS= read -r approval || exit 6
                    printf '%s\n' "$approval" >> approvals
                else
                    case "$FIXTURE_SCENARIO" in
                      foreign-result)
                        printf '%s\n' '{"type":"result","session_id":"99999999-804c-4d12-aaa1-cee2312067e8","is_error":false,"result":"foreign"}';;
                      foreign-approval)
                        printf '%s\n' '{"type":"control_request","session_id":"99999999-804c-4d12-aaa1-cee2312067e8","request_id":"wrong-owner","request":{"subtype":"can_use_tool","tool_name":"Write","input":{}}}';;
                      reused-approval)
                        printf '%s\n' '{"type":"control_request","request_id":"replayed","request":{"subtype":"can_use_tool","tool_name":"Write","input":{}}}';;
                      late-after-result)
                        printf '%s\n' '{"type":"result","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","is_error":false,"result":"own result"}'
                        printf '%s\n' '{"type":"result","session_id":"99999999-804c-4d12-aaa1-cee2312067e8","is_error":false,"result":"foreign"}';;
                    esac
                    if IFS= read -r unexpected; then
                        case "$unexpected" in *'"type":"control_response"'*) printf '%s\n' "$unexpected" >> approvals;; esac
                    fi
                    exit 7
                fi
                printf '%s\n' '{"type":"result","is_error":false,"result":"done"}'
                printf '%s\n' '{"type":"system","subtype":"session_state_changed","state":"idle"}'
                IFS= read -r detach || exit 4
                detach_id=$(printf '%s' "$detach" | sed -n 's/.*"request_id":"\([^"]*\)".*/\1/p')
                printf '{"type":"control_response","response":{"subtype":"success","request_id":"%s","response":{"added":[],"removed":["libercode"],"errors":{}}}}\n' "$detach_id"
            done
            """);
        var launch = new ProviderLaunch(executable, [ClaudeCliDriver.LiveQueryArgument], new Dictionary<string, string>
        {
            ["ANTHROPIC_API_KEY"] = "fixture-key",
            ["ANTHROPIC_AUTH_TOKEN"] = "",
            ["FIXTURE_SCENARIO"] = scenario
        });
        var request = new ProviderTurnRequest(_root.FullName, "first prompt", new("fixture", ProviderDriverKind.Claude, "test", "default"),
            RuntimeMode.ApprovalRequired, InteractionMode.Default, launch, ConversationOwnerId: "thread",
            Orchestrator: new("/fixture/bridge", ["turn-one-only"]));
        using var driver = new ClaudeCliDriver(TimeSpan.FromSeconds(3));
        await ExecutableFixture.RunAsync(async () =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var first = new List<ProviderStreamEvent>();
            await foreach (var evt in driver.ExecuteTurnAsync(request, deadline.Token))
            {
                first.Add(evt);
                if (evt.Approval is { } approval && evt.Kind == ProviderStreamEventKind.ApprovalRequired)
                    Assert.True(approval.TryDecide(ProviderApprovalDecision.AllowOnce));
            }
            Assert.Equal("done", Assert.Single(first, evt => evt.Kind == ProviderStreamEventKind.Completed).Text);
            var second = new List<ProviderStreamEvent>();
            await foreach (var evt in driver.ExecuteTurnAsync(request with { Prompt = "second prompt", ResumeSessionId = NativeId },
                deadline.Token))
                second.Add(evt);
            Assert.Equal("ready", Assert.Single(second, evt => evt.Kind == ProviderStreamEventKind.StartupPhase).Text);
            Assert.DoesNotContain(second, evt => evt.Kind == ProviderStreamEventKind.ApprovalRequired);
            if (scenario == "late-after-result")
            {
                Assert.Equal("own result", Assert.Single(second, evt => evt.Kind == ProviderStreamEventKind.Completed).Text);
                Assert.DoesNotContain(second, evt => evt.Kind == ProviderStreamEventKind.Error);
            }
            else
            {
                Assert.Single(second, evt => evt.Kind == ProviderStreamEventKind.Error);
                Assert.DoesNotContain(second, evt => evt.Kind == ProviderStreamEventKind.Completed);
            }
        });
        Assert.Equal(2, (await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "prompts"))).Length);
        Assert.Single(await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "approvals")));
    }

    private static async Task AssertTurnAsync(ClaudeCliDriver driver, ProviderTurnRequest request, string? phase, CancellationToken ct,
        string nativeId = NativeId)
    {
        var events = new List<ProviderStreamEvent>();
        await foreach (var evt in driver.ExecuteTurnAsync(request, ct)) events.Add(evt);
        if (phase is null) Assert.DoesNotContain(events, evt => evt.Kind == ProviderStreamEventKind.StartupPhase);
        else
        {
            Assert.Equal(ProviderStreamEventKind.StartupPhase, events[0].Kind);
            Assert.Equal(phase, Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.StartupPhase).Text);
        }
        Assert.DoesNotContain(events, evt => evt.Kind is ProviderStreamEventKind.Error or ProviderStreamEventKind.ApprovalRequired);
        Assert.Equal(nativeId, Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.SessionIdentity).Text);
        Assert.Equal("done", Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.Completed).Text);
    }

    private static bool IsRunning(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
