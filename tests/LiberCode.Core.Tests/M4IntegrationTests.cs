using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Terminal;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class M4IntegrationTests
{
    [Fact]
    public void AcpClientDriver_ParsesMessageThoughtAndToolUpdates()
    {
        var msgJson = """{"jsonrpc":"2.0","method":"session/update","params":{"update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Hello ACP"}}}}""";
        var msg = AcpClientDriver.ParseAcpNotificationLine(msgJson);
        Assert.NotNull(msg);
        Assert.Equal(ProviderStreamEventKind.TextDelta, msg!.Kind);
        Assert.Equal("Hello ACP", msg.Text);

        var thoughtJson = """{"jsonrpc":"2.0","method":"session/update","params":{"update":{"sessionUpdate":"agent_thought_chunk","content":{"type":"text","text":"Thinking..."}}}}""";
        var thought = AcpClientDriver.ParseAcpNotificationLine(thoughtJson);
        Assert.NotNull(thought);
        Assert.Equal(ProviderStreamEventKind.ReasoningDelta, thought!.Kind);

        var toolJson = """{"jsonrpc":"2.0","method":"session/update","params":{"update":{"sessionUpdate":"tool_call","title":"Read file"}}}""";
        var tool = AcpClientDriver.ParseAcpNotificationLine(toolJson);
        Assert.NotNull(tool);
        Assert.Equal(ProviderStreamEventKind.ToolCallStarted, tool!.Kind);
        Assert.Equal("Read file", tool.ToolName);
    }

    [Fact]
    public void ProviderRouter_ResolvesP0Drivers()
    {
        var router = new ProviderRouter();
        Assert.IsType<ClaudeCliDriver>(router.Resolve(ProviderDriverKind.Claude));
        Assert.IsType<CodexCliDriver>(router.Resolve(ProviderDriverKind.Codex));
        Assert.IsType<AcpClientDriver>(router.Resolve(ProviderDriverKind.Antigravity));
        Assert.IsType<AcpClientDriver>(router.Resolve(ProviderDriverKind.AcpRegistry));
    }

    [Fact]
    public void UnifiedDiffParser_ParsesHunkLineNumbersAndSigns()
    {
        const string sample = """
            diff --git a/App.cs b/App.cs
            --- a/App.cs
            +++ b/App.cs
            @@ -10,3 +10,4 @@
             var a = 1;
            -var b = 2;
            +var b = 3;
            +var c = 4;
            """;

        var lines = UnifiedDiffParser.Parse(sample);
        Assert.Equal(4, lines.Count);
        Assert.Equal(("10", " ", "var a = 1;"), (lines[0].LineNumber, lines[0].Prefix, lines[0].Content));
        Assert.Equal(("11", "-", "var b = 2;"), (lines[1].LineNumber, lines[1].Prefix, lines[1].Content));
        Assert.Equal(("11", "+", "var b = 3;"), (lines[2].LineNumber, lines[2].Prefix, lines[2].Content));
        Assert.Equal(("12", "+", "var c = 4;"), (lines[3].LineNumber, lines[3].Prefix, lines[3].Content));
    }

    [Fact]
    public async Task TerminalSession_ExecutesShellCommandAndStreamsOutput()
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = new TerminalSession("test-term", Path.GetTempPath());
        session.OutputReceived += line =>
        {
            if (line.Contains("LIBERCODE_TERM_OK", StringComparison.Ordinal))
                tcs.TrySetResult(line);
        };

        await session.WriteCommandAsync("echo LIBERCODE_TERM_OK");
        var completed = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(4)));
        Assert.Same(tcs.Task, completed);
        Assert.Contains("LIBERCODE_TERM_OK", await tcs.Task);
    }
}
