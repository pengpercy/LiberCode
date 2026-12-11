using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpPreviewResumeOutcomeTests
{
    [Theory]
    [InlineData("rejected", "智能体拒绝恢复原会话")]
    [InlineData("busy", "未确认原会话空闲可用")]
    public async Task FailedResumeExplainsTheObservedOutcomeWithoutSendingOrReplacingThePrompt(string mode, string reason)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-acp-preview-resume-outcome-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fixture-agent"), """
                #!/bin/sh
                IFS= read -r initialize || exit 11
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":2,"info":{"name":"fixture","version":"1"},"capabilities":{"session":{}}}}'
                IFS= read -r resume || exit 12
                printf '%s\n' "$resume" > resume.json
                case "$FIXTURE_MODE" in
                  rejected)
                    printf '%s\n' '{"jsonrpc":"2.0","id":2,"error":{"code":-32000,"message":"PRIVATE-FOREGROUND-DIAGNOSTIC","data":{"path":"PRIVATE-DATA"}}}'
                    ;;
                  busy)
                    printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"lost-session","update":{"sessionUpdate":"state_update","state":"running"}}}'
                    printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"lost-session"}}'
                    ;;
                esac
                if IFS= read -r next; then printf '%s\n' "$next" > unexpected.json; fi
                """);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var request = new ProviderTurnRequest(root.FullName, "Do not dispatch this fixture.",
                new("fixture", ProviderDriverKind.AcpRegistry, "default", ""),
                RuntimeMode.FullAccess, InteractionMode.Default,
                new(executable, [], new Dictionary<string, string> { ["FIXTURE_MODE"] = mode }), new(AcpV2Preview: true),
                ResumeSessionId: "lost-session");
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var list = new List<ProviderStreamEvent>();
                await foreach (var evt in new AcpClientDriver(ProviderDriverKind.AcpRegistry).ExecuteTurnAsync(request, timeout.Token))
                    list.Add(evt);
                return list;
            });
            var fault = Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.Error);
            Assert.True(fault.Text.Contains(reason, StringComparison.Ordinal),
                "An explicit ACP resume rejection must not be presented as an idle-state confirmation failure.");
            Assert.Contains("未开启新会话", fault.Text);
            Assert.DoesNotContain("PRIVATE-", fault.Text);
            Assert.DoesNotContain(events, evt => evt.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.SessionIdentity);
            using var observed = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root.FullName, "resume.json")));
            Assert.Equal("session/resume", observed.RootElement.GetProperty("method").GetString());
            Assert.Equal("lost-session", observed.RootElement.GetProperty("params").GetProperty("sessionId").GetString());
            Assert.False(File.Exists(Path.Combine(root.FullName, "unexpected.json")));
        }
        finally { root.Delete(recursive: true); }
    }
}
