using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpStatusOnlyToolProgressTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmitsStatusOnlyToolUpdatesThroughCompletionWithOneNamedIdentity(bool includeUnownedOrLateFrames)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-acp-status-only-tool-");
        try
        {
            var fixture = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fixture-agent"), """
                #!/bin/sh
                IFS= read -r initialize || exit 11
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
                IFS= read -r session || exit 12
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"root-session"}}'
                IFS= read -r prompt || exit 13
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"root-session","update":{"sessionUpdate":"tool_call_update","toolCallId":"tool-call-generic-1","title":"Read File","kind":"read","status":"pending","rawInput":{}}}}'
                if [ "$FIXTURE_GUARDS" = '1' ]; then
                    cat <<'NDJSON'
                {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"foreign-child","update":{"sessionUpdate":"tool_call_update","toolCallId":"tool-call-generic-1","title":"Foreign tool name","kind":"execute","status":"pending"}}}
                {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"foreign-child","update":{"sessionUpdate":"tool_call_update","toolCallId":"tool-call-generic-1","status":"failed"}}}
                {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"root-session","update":{"sessionUpdate":"tool_call_update","toolCallId":"unowned","status":"in_progress"}}}
                NDJSON
                fi
                cat <<'NDJSON'
                {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"root-session","update":{"sessionUpdate":"tool_call_update","toolCallId":"tool-call-generic-1","status":"in_progress"}}}
                {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"root-session","update":{"sessionUpdate":"tool_call_update","toolCallId":"tool-call-generic-1","status":"completed","rawOutput":{"content":"package.json\n"}}}}
                NDJSON
                if [ "$FIXTURE_GUARDS" = '1' ]; then
                    cat <<'NDJSON'
                {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"root-session","update":{"sessionUpdate":"tool_call_update","toolCallId":"tool-call-generic-1","status":"in_progress"}}}
                {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"root-session","update":{"sessionUpdate":"tool_call_update","toolCallId":"tool-call-generic-1","status":"completed"}}}
                NDJSON
                fi
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
                """ + "\n");
            var request = new ProviderTurnRequest(root.FullName, "Synthetic events only.",
                new("fixture", ProviderDriverKind.AcpRegistry, "default", ""), RuntimeMode.Auto,
                InteractionMode.Default, new(fixture, [], new Dictionary<string, string>
                {
                    ["FIXTURE_GUARDS"] = includeUnownedOrLateFrames ? "1" : "0"
                }));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var observed = new List<ProviderStreamEvent>();
                await foreach (var item in new AcpClientDriver(ProviderDriverKind.AcpRegistry)
                    .ExecuteTurnAsync(request, timeout.Token))
                    observed.Add(item);
                return observed;
            });

            Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
            Assert.DoesNotContain(events, item => item.Kind == ProviderStreamEventKind.Error);
            var progress = events.Where(item => item.Kind is ProviderStreamEventKind.ToolCallStarted or
                ProviderStreamEventKind.ToolCallCompleted).ToArray();
            Assert.Equal([ProviderStreamEventKind.ToolCallStarted, ProviderStreamEventKind.ToolCallStarted,
                ProviderStreamEventKind.ToolCallCompleted], progress.Select(item => item.Kind));
            Assert.All(progress, item =>
            {
                Assert.Equal("tool-call-generic-1", item.ActivityId);
                Assert.Equal("Read file", item.Text);
                Assert.Equal(ActivityKind.ReadOrSearch, item.Activity);
                Assert.False(item.ToolFailed);
            });
            // Preserve source compatibility with the unmodified parent, where
            // the observable phases already fail above before typed status exists.
            var status = Assert.IsAssignableFrom<System.Reflection.PropertyInfo>(
                typeof(ProviderStreamEvent).GetProperty("AcpToolStatus"));
            Assert.Equal(["Pending", "InProgress", "Completed"],
                progress.Select(item => status.GetValue(item)?.ToString()));
        }
        finally { root.Delete(recursive: true); }
    }
}
