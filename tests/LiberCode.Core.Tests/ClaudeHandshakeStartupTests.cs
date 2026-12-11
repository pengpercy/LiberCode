using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeHandshakeStartupTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-claude-handshake-");

    [Theory]
    [InlineData("timeout", "初始化超时")]
    [InlineData("rejected", "拒绝了初始化")]
    [InlineData("closed", "初始化时关闭了连接")]
    [InlineData("terminal", "初始化完成前结束了会话")]
    [InlineData("flags-timeout", "应用模型选项超时")]
    public async Task StartupFailureHasAReasonAndNeverSendsThePrompt(string failure, string expected)
    {
        if (OperatingSystem.IsWindows()) return;
        var prefix = """
            #!/bin/sh
            IFS= read -r initialize || exit 2
            printf '%s\n' "$initialize" > initialize
            printf '%s\n' 'PRIVATE-STDERR-FIXTURE' >&2
            """;
        var body = failure switch
        {
            "timeout" => """
                printf '%s\n' '{"type":"notification","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
                if IFS= read -r extra; then printf '%s\n' "$extra" > unexpected; fi
                """,
            "rejected" => """
                printf '%s\n' '{"type":"control_response","response":{"subtype":"error","request_id":"libercode-initialize","error":"PRIVATE-REPLY-FIXTURE"}}'
                if IFS= read -r extra; then printf '%s\n' "$extra" > unexpected; fi
                """,
            "terminal" => """
                printf '%s\n' '{"type":"result","is_error":true,"result":"PRIVATE-TERMINAL-FIXTURE"}'
                if IFS= read -r extra; then printf '%s\n' "$extra" > unexpected; fi
                """,
            "flags-timeout" => """
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
                IFS= read -r flags || exit 3
                printf '%s\n' "$flags" > flags
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"old-flags","response":{}}}'
                if IFS= read -r extra; then printf '%s\n' "$extra" > unexpected; fi
                """,
            _ => "exit 3"
        };
        var request = await RequestAsync(prefix + "\n" + body + "\n", failure == "flags-timeout");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var events = await ExecutableFixture.RunAsync(async () =>
        {
            var received = new List<ProviderStreamEvent>();
            await foreach (var item in new ClaudeCliDriver(TimeSpan.FromSeconds(1)).ExecuteTurnAsync(request, deadline.Token))
                received.Add(item);
            return received;
        });

        Assert.Equal("starting", Assert.Single(events, item => item.Kind == ProviderStreamEventKind.StartupPhase).Text);
        var error = Assert.Single(events, item => item.Kind != ProviderStreamEventKind.StartupPhase);
        Assert.Equal(ProviderStreamEventKind.Error, error.Kind);
        Assert.Contains(expected, error.Text);
        Assert.Contains("未发送消息", error.Text);
        Assert.DoesNotContain("PRIVATE-", error.Text);
        Assert.Contains("initialize", await File.ReadAllTextAsync(Path.Combine(_root.FullName, "initialize"), deadline.Token));
        if (failure == "flags-timeout")
            Assert.Contains("apply_flag_settings", await File.ReadAllTextAsync(Path.Combine(_root.FullName, "flags"), deadline.Token));
        Assert.False(File.Exists(Path.Combine(_root.FullName, "unexpected")));
    }

    [Fact]
    public async Task CallerCancellationIsNotConvertedToAStartupError()
    {
        if (OperatingSystem.IsWindows()) return;
        var request = await RequestAsync("""
            #!/bin/sh
            IFS= read -r initialize || exit 2
            printf '%s\n' "$initialize" > initialize
            IFS= read -r extra || exit 0
            printf '%s\n' "$extra" > unexpected
            """);
        using var caller = new CancellationTokenSource();
        var received = new List<ProviderStreamEvent>();
        var collect = ExecutableFixture.RunAsync(async () =>
        {
            await foreach (var item in new ClaudeCliDriver(TimeSpan.FromSeconds(10)).ExecuteTurnAsync(request, caller.Token))
                received.Add(item);
        });
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!File.Exists(Path.Combine(_root.FullName, "initialize")))
                await Task.Delay(20, wait.Token);
        }
        finally { caller.Cancel(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => collect.WaitAsync(TimeSpan.FromSeconds(5)));
        var phase = Assert.Single(received);
        Assert.Equal(ProviderStreamEventKind.StartupPhase, phase.Kind);
        Assert.False(File.Exists(Path.Combine(_root.FullName, "unexpected")));
    }

    [Fact]
    public async Task PreservesOnlyParentStartupIdentityAndWaitsForFlagsBeforeResumedPrompt()
    {
        if (OperatingSystem.IsWindows()) return;
        const string session = "70cd36ea-804c-4d12-aaa1-cee2312067e8";
        var request = await RequestAsync("""
            #!/bin/sh
            printf '%s\n' "$@" > argv
            IFS= read -r init || exit 2
            case "$init" in *libercode-initialize*) ;; *) exit 3 ;; esac
            printf '%s\n' '{"type":"system","subtype":"init","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8"}'
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
            IFS= read -r flags || exit 4
            case "$flags" in *apply_flag_settings*) ;; *) exit 5 ;; esac
            printf '%s\n' '{"type":"result","parent_tool_use_id":"child","result":"ignore"}'
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-model-settings","response":{}}}'
            IFS= read -r prompt || exit 6
            printf '%s\n' "$prompt" > prompt
            printf '%s\n' '{"type":"system","subtype":"init","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8"}'
            printf '%s\n' '{"type":"system","subtype":"init","parent_tool_use_id":"child","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e9"}'
            printf '%s\n' '{"type":"result","result":"fixture done","is_error":false}'
            """, fast: true);
        var events = await CollectAsync(request with { ResumeSessionId = session });

        Assert.Collection(events,
            item => { Assert.Equal(ProviderStreamEventKind.StartupPhase, item.Kind); Assert.Equal("resume", item.Text); },
            item => { Assert.Equal(ProviderStreamEventKind.SessionIdentity, item.Kind); Assert.Equal(session, item.Text); },
            item => { Assert.Equal(ProviderStreamEventKind.Completed, item.Kind); Assert.Equal("fixture done", item.Text); });
        var argv = await File.ReadAllLinesAsync(Path.Combine(_root.FullName, "argv"));
        Assert.Equal(session, argv[Array.IndexOf(argv, "--resume") + 1]);
        Assert.Contains("Do not send this until ready", await File.ReadAllTextAsync(Path.Combine(_root.FullName, "prompt")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExactMissingResumeGetsAFixedMessageBeforePromptWithoutLeakingDiagnostics(bool owned)
    {
        if (OperatingSystem.IsWindows()) return;
        const string session = "70cd36ea-804c-4d12-aaa1-cee2312067e8";
        var request = await RequestAsync("""
            #!/bin/sh
            IFS= read -r init || exit 2
            printf '%s\n' 'PRIVATE-STDERR-FIXTURE' >&2
            printf '%s\n' '{"type":"result","subtype":"error_during_execution","is_error":true,"session_id":"__CLAUDE_SESSION__","errors":["No conversation found with session ID: __CLAUDE_SESSION__","PRIVATE-PROTOCOL-FIXTURE"]}'
            if IFS= read -r unexpected; then printf '%s\n' "$unexpected" > unexpected; fi
            """.Replace("__CLAUDE_SESSION__", owned ? session : "70cd36ea-804c-4d12-aaa1-cee2312067e9", StringComparison.Ordinal));

        var events = await CollectAsync(request with { ResumeSessionId = session, RequireExactResume = true });
        Assert.Equal("resume", Assert.Single(events, item => item.Kind == ProviderStreamEventKind.StartupPhase).Text);
        var error = Assert.Single(events, item => item.Kind == ProviderStreamEventKind.Error);
        var expected = owned ? "找不到要恢复的会话" : "初始化完成前结束了会话";
        Assert.True(error.Text.Contains(expected, StringComparison.Ordinal),
            "A matching Claude missing-session result must be distinguished from a generic startup exit.");
        Assert.Contains("未发送消息", error.Text);
        Assert.DoesNotContain("PRIVATE-", error.Text);
        Assert.DoesNotContain("70cd36ea", error.Text);
        Assert.DoesNotContain(events, item => item.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.SessionIdentity);
        Assert.False(File.Exists(Path.Combine(_root.FullName, "unexpected")));
    }

    [Fact]
    public async Task BrokenFirstPromptPipeReturnsUncertainDeliveryRatherThanLeakingAnException()
    {
        if (OperatingSystem.IsWindows()) return;
        var request = await RequestAsync("""
            #!/bin/sh
            IFS= read -r init || exit 2
            exec 0<&-
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
            printf '%s\n' 'PRIVATE-STDERR-FIXTURE' >&2
            """);
        var events = await CollectAsync(request with { Prompt = new string('a', 128 * 1024) });
        Assert.Equal(ProviderStreamEventKind.StartupPhase, events[0].Kind);
        var error = Assert.Single(events.Skip(1));
        Assert.Equal(ProviderStreamEventKind.Error, error.Kind);
        Assert.Contains("无法确认是否收到", error.Text);
        Assert.DoesNotContain("PRIVATE-", error.Text);
    }

    private static Task<List<ProviderStreamEvent>> CollectAsync(ProviderTurnRequest request) =>
        ExecutableFixture.RunAsync(async () =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var received = new List<ProviderStreamEvent>();
            await foreach (var item in new ClaudeCliDriver().ExecuteTurnAsync(request, deadline.Token))
                received.Add(item);
            return received;
        });

    private async Task<ProviderTurnRequest> RequestAsync(string script, bool fast = false)
    {
        var executable = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "claude-fixture"), script);
        return new(_root.FullName, "Do not send this until ready",
            new("fixture", ProviderDriverKind.Claude, "fixture-model", "default", ServiceTier: fast ? "fast" : null),
            RuntimeMode.ApprovalRequired, InteractionMode.Default, new(executable, [], new Dictionary<string, string>()));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
