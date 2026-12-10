using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpSessionOwnershipWireTests
{
    [Fact]
    public async Task ForeignSessionDoesNotSplitOrPolluteRootReply()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-acp-session-owner-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fixture-agent"), """
                #!/bin/sh
                IFS= read -r init || exit 11
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
                IFS= read -r setup || exit 12
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"root-session"}}'
                IFS= read -r prompt || exit 13
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"root-session","update":{"sessionUpdate":"agent_message_chunk","messageId":"root-item","content":{"type":"text","text":"root before child "}}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"child-session","update":{"sessionUpdate":"agent_message_chunk","messageId":"other-item","content":{"type":"text","text":"child noise"}}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"child-session","update":{"sessionUpdate":"tool_call","toolCallId":"child-tool","title":"Child fixture tool"}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"child-session","update":{"sessionUpdate":"tool_call_update","toolCallId":"child-tool","status":"completed"}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"root-session","update":{"sessionUpdate":"agent_message_chunk","messageId":"root-item","content":{"type":"text","text":"root after child"}}}}'
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
                """ + "\n");
            var request = new ProviderTurnRequest(root.FullName, "Say hello.",
                new("fixture", ProviderDriverKind.AcpRegistry, "default", ""), RuntimeMode.Auto,
                InteractionMode.Default, new(executable, [], new Dictionary<string, string>()));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var events = new List<ProviderStreamEvent>();
            await foreach (var item in new AcpClientDriver(ProviderDriverKind.AcpRegistry)
                .ExecuteTurnAsync(request, timeout.Token)) events.Add(item);

            var text = events.Where(item => item.Kind == ProviderStreamEventKind.TextDelta).ToArray();
            Assert.Equal(new[] { "root before child ", "root after child" }, text.Select(item => item.Text));
            Assert.All(text, item => Assert.Equal("root-item", item.MessageId));
            Assert.Single(events, item => item.Kind == ProviderStreamEventKind.Completed);
            Assert.DoesNotContain(events, item => item.Kind is ProviderStreamEventKind.Error or
                ProviderStreamEventKind.ToolCallStarted or ProviderStreamEventKind.ToolCallCompleted);
        }
        finally { root.Delete(recursive: true); }
    }
}
