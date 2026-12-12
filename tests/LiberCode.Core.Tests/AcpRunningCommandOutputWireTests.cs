using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpRunningCommandOutputWireTests
{
    [Fact]
    public async Task OwnedV1CommandShowsFirstAndEleventhTypedSnapshotsOnItsOneIdentity()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-acp-v1-running-output-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fixture-agent"), """
                #!/bin/sh
                IFS= read -r init || exit 11
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
                IFS= read -r setup || exit 12
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session"}}'
                IFS= read -r prompt || exit 13
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"tool_call","toolCallId":"tool-1","kind":"execute","title":"ls","status":"in_progress"}}}'
                frame() {
                    printf '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"%s","update":{"sessionUpdate":"tool_call_update","toolCallId":"%s","kind":"execute","status":"%s","content":[{"type":"content","content":{"type":"text","text":"%s"}}]}}}\n' "$1" "$2" "$3" "$4"
                }
                output=''
                i=1
                while [ "$i" -le 12 ]; do
                    output=${output}x
                    frame fixture-session tool-1 in_progress "$output"
                    # Duplicate display payloads must not consume the coalescing budget.
                    frame fixture-session tool-1 in_progress "$output"
                    if [ "$i" -eq 4 ]; then
                        frame foreign-session tool-1 in_progress foreign-output
                        frame fixture-session unknown-tool in_progress unknown-output
                    fi
                    i=$((i + 1))
                done
                frame fixture-session tool-1 completed "$output"
                frame fixture-session tool-1 in_progress late-output
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
                """ + "\n");
            var request = new ProviderTurnRequest(root.FullName, "Synthetic notation only.",
                new("fixture", ProviderDriverKind.AcpRegistry, "default", ""), RuntimeMode.Auto,
                InteractionMode.Default, new(executable, [], new Dictionary<string, string>()));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var events = new List<ProviderStreamEvent>();
            await ExecutableFixture.RunAsync(async () =>
            {
                await foreach (var evt in new AcpClientDriver(ProviderDriverKind.AcpRegistry)
                    .ExecuteTurnAsync(request, timeout.Token)) events.Add(evt);
            });

            Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
            Assert.DoesNotContain(events, evt => evt.Kind == ProviderStreamEventKind.Error);
            var commands = events.Where(evt => evt.Kind is ProviderStreamEventKind.ToolCallStarted or
                ProviderStreamEventKind.ToolCallCompleted).ToArray();
            var snapshots = commands.Where(evt => evt.Kind == ProviderStreamEventKind.ToolCallStarted && evt.Detail is not null).ToArray();
            Assert.True(snapshots.Select(evt => evt.Detail).SequenceEqual(["x", new string('x', 11)]),
                "the real v1 stream emits running typed command snapshots on updates one and eleven");
            Assert.All(commands, evt =>
            {
                Assert.Equal("tool-1", evt.ActivityId);
                Assert.Equal(ActivityKind.Command, evt.Activity);
            });
            Assert.All(snapshots, evt => Assert.Equal("ls", evt.Text));
            var completed = Assert.Single(commands, evt => evt.Kind == ProviderStreamEventKind.ToolCallCompleted);
            Assert.Equal(new string('x', 12), completed.Detail);
            Assert.False(completed.ToolFailed);
            Assert.Equal(4, commands.Length); // Bare start, two snapshots, terminal.
        }
        finally { root.Delete(recursive: true); }
    }
}
