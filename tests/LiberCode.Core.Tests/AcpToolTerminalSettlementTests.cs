using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpToolTerminalSettlementTests
{
    [Theory]
    [InlineData(false, "none")]
    [InlineData(true, "none")]
    [InlineData(false, "before-failure")]
    [InlineData(true, "during-settlement")]
    public async Task FailingPromptSettlesOnlyStillOpenToolsBeforeReportingFailure(bool rpcError, string cancelAt)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-acp-tool-settlement-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fixture-agent"), """
                #!/bin/sh
                IFS= read -r initialize || exit 11
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
                IFS= read -r session || exit 12
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"root-session"}}'
                IFS= read -r prompt || exit 13
                cat <<'NDJSON'
                {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"root-session","update":{"sessionUpdate":"tool_call","toolCallId":"open","title":"Still working","kind":"execute","status":"in_progress"}}}
                {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"foreign-session","update":{"sessionUpdate":"tool_call","toolCallId":"foreign","title":"Unrelated tool","kind":"execute","status":"in_progress"}}}
                {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"root-session","update":{"sessionUpdate":"tool_call","toolCallId":"done","title":"Finished work","kind":"execute","status":"in_progress"}}}
                {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"root-session","update":{"sessionUpdate":"tool_call_update","toolCallId":"done","kind":"execute","status":"completed"}}}
                {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"root-session","update":{"sessionUpdate":"tool_call","toolCallId":"done","title":"Replayed finished work","kind":"execute","status":"in_progress"}}}
                {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"root-session","update":{"sessionUpdate":"tool_call","toolCallId":"second-open","title":"Another pending tool","kind":"execute","status":"in_progress"}}}
                NDJSON
                if [ "$FIXTURE_RPC_ERROR" = '1' ]; then
                  printf '%s\n' '{"jsonrpc":"2.0","id":3,"error":{"code":-32000,"message":"Fixture prompt failure."}}'
                fi
                exit 27
                """);
            var request = new ProviderTurnRequest(root.FullName, "Use synthetic tool events only.",
                new("fixture", ProviderDriverKind.AcpRegistry, "default", ""),
                RuntimeMode.Auto, InteractionMode.Default,
                new(executable, [], new Dictionary<string, string> { ["FIXTURE_RPC_ERROR"] = rpcError ? "1" : "0" }));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var events = new List<ProviderStreamEvent>();

            async Task ReadEvents()
            {
                await foreach (var evt in new AcpClientDriver(ProviderDriverKind.AcpRegistry)
                               .ExecuteTurnAsync(request, cancelled.Token))
                {
                    events.Add(evt);
                    if (cancelAt == "before-failure" && evt is { ActivityId: "open", Kind: ProviderStreamEventKind.ToolCallStarted } ||
                        cancelAt == "during-settlement" && evt is { ActivityId: "open", Kind: ProviderStreamEventKind.ToolCallCompleted })
                        cancelled.Cancel();
                }
            }

            if (cancelAt != "none")
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExecutableFixture.RunAsync(ReadEvents));
                Assert.True(cancelled.IsCancellationRequested && !timeout.IsCancellationRequested);
                Assert.DoesNotContain(events, evt => evt.Kind is ProviderStreamEventKind.Error or ProviderStreamEventKind.Completed);
                if (cancelAt == "before-failure")
                    Assert.DoesNotContain(events, evt => evt.Kind == ProviderStreamEventKind.ToolCallCompleted);
                else
                    Assert.Equal("open", Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.ToolCallCompleted && evt.ToolFailed).ActivityId);
                return;
            }

            await ExecutableFixture.RunAsync(ReadEvents);
            Assert.Equal(ProviderStreamEventKind.Error, events[^1].Kind);
            Assert.Contains(rpcError ? "Fixture prompt failure." : "27", events[^1].Text);
            var starts = events.Where(evt => evt.Kind == ProviderStreamEventKind.ToolCallStarted).ToArray();
            Assert.Equal(new[] { "open", "done", "done", "second-open" }, starts.Select(evt => evt.ActivityId));
            var completions = events.Where(evt => evt.Kind == ProviderStreamEventKind.ToolCallCompleted).ToArray();
            Assert.True(completions.Length == 3, "ACP must settle an open owned tool before reporting a failed prompt.");
            Assert.False(Assert.Single(completions, evt => evt.ActivityId == "done").ToolFailed);
            var open = Assert.Single(completions, evt => evt.ActivityId == "open");
            Assert.Equal("Still working", open.Text);
            Assert.Equal(ActivityKind.Command, open.Activity);
            Assert.True(open.ToolFailed);
            Assert.True(Assert.Single(completions, evt => evt.ActivityId == "second-open").ToolFailed);
        }
        finally { root.Delete(recursive: true); }
    }
}
