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

        var error = Assert.Single(events);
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
        Assert.Empty(received);
        Assert.False(File.Exists(Path.Combine(_root.FullName, "unexpected")));
    }

    private async Task<ProviderTurnRequest> RequestAsync(string script, bool fast = false)
    {
        var executable = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "claude-fixture"), script);
        return new(_root.FullName, "Do not send this until ready",
            new("fixture", ProviderDriverKind.Claude, "fixture-model", "default", ServiceTier: fast ? "fast" : null),
            RuntimeMode.ApprovalRequired, InteractionMode.Default, new(executable, [], new Dictionary<string, string>()));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
