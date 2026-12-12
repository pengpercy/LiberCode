using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpPreviewOwnedTerminalOutputTests
{
    [Fact]
    public async Task ShowsOnlyConfirmedNativeTerminalBytesAndExitOnOnePassiveRow()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-acp-v2-owned-terminal-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fixture-agent"), """
                #!/bin/sh
                IFS= read -r init || exit 11
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":2,"info":{"name":"fixture","version":"1"},"capabilities":{"session":{}}}}'
                IFS= read -r setup || exit 12
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session"}}'
                IFS= read -r prompt || exit 13
                printf '%s\n' \
                  '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"user_message","messageId":"owned-user"}}}' \
                  '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"state_update","state":"running"}}}' \
                  '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"terminal_update","terminalId":"pre-ack","command":"discard before acknowledgement","output":{"data":"b2xkIGJlZm9yZSBhY2tub3dsZWRnZW1lbnQ="}}}}' \
                  '{"jsonrpc":"2.0","id":3,"result":{"messageId":"owned-user"}}' \
                  '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"terminal_output_chunk","terminalId":"pre-ack","data":"bGF0ZQ=="}}}' \
                  '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"terminal_update","terminalId":"terminal-1","command":"pnpm test","cwd":"/workspace","output":{"data":"Zmlyc3QgbGluZQo="}}}}' \
                  '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"foreign-session","update":{"sessionUpdate":"terminal_output_chunk","terminalId":"terminal-1","data":"Zm9yZWlnbg=="}}}' \
                  '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"terminal_output_chunk","terminalId":"stray","data":"Zm9yZWlnbg=="}}}' \
                  '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"terminal_output_chunk","terminalId":"terminal-1","data":"c2Vjb25kIGxpbmUg"}}}' \
                  '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"terminal_output_chunk","terminalId":"terminal-1","data":"ww=="}}}' \
                  '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"terminal_output_chunk","terminalId":"terminal-1","data":"qQo="}}}' \
                  '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"terminal_update","terminalId":"terminal-1","exitStatus":{"exitCode":0}}}}' \
                  '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"terminal_output_chunk","terminalId":"terminal-1","data":"bGF0ZQ=="}}}' \
                  '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"state_update","state":"idle","stopReason":"end_turn"}}}'
                """ + "\n");
            var request = new ProviderTurnRequest(root.FullName, "Synthetic notation only.",
                new("fixture", ProviderDriverKind.AcpRegistry, "default", ""), RuntimeMode.FullAccess,
                InteractionMode.Default, new(executable, [], new Dictionary<string, string>()), new(AcpV2Preview: true));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var events = new List<ProviderStreamEvent>();
            await ExecutableFixture.RunAsync(async () =>
            {
                await foreach (var evt in new AcpClientDriver(ProviderDriverKind.AcpRegistry)
                    .ExecuteTurnAsync(request, timeout.Token)) events.Add(evt);
            });

            Assert.True(events.Count > 0 && events[^1].Kind == ProviderStreamEventKind.Completed,
                "the inert ACP v2 fixture must settle normally before checking terminal detail: " +
                string.Join(" | ", events.Select(evt => $"{evt.Kind}:{evt.Text}")));
            var actions = events.Where(evt => evt.Kind is ProviderStreamEventKind.ToolCallStarted or
                ProviderStreamEventKind.ToolCallCompleted).ToArray();
            Assert.True(actions.Length == 4, $"Expected four owned-terminal projections, got {actions.Length}.");
            Assert.All(actions, evt =>
            {
                Assert.Equal("acp-terminal:terminal-1", evt.ActivityId);
                Assert.Equal(ActivityKind.Command, evt.Activity);
                Assert.Equal("pnpm test", evt.Text);
            });
            Assert.Equal(["first line\n", "first line\nsecond line ", "first line\nsecond line é\n", "first line\nsecond line é\n"],
                actions.Select(evt => (evt.Detail ?? "")).ToArray());
            Assert.All(actions[..^1], evt => Assert.Equal(ProviderStreamEventKind.ToolCallStarted, evt.Kind));
            Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, actions[^1].Kind);
            Assert.Equal(0, actions[^1].CommandExitCode);
            Assert.False(actions[^1].ToolFailed);
        }
        finally { root.Delete(recursive: true); }
    }
}
