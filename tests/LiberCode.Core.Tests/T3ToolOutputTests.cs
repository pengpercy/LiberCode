using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ToolOutputTests
{
    // Frozen T3 packages/shared/src/toolOutput.test.ts:15–27, all five envelope shapes.
    [Fact]
    public void ExistingMcpThreadToolRetainsOnlyKnownIdsAcrossSupportedEnvelopes()
    {
        const string text = """{"threadId":"thread-1","messageId":"message-1","response":"Private response body"}""";
        using var raw = JsonDocument.Parse(text);
        var cases = new[]
        {
            raw.RootElement,
            JsonSerializer.SerializeToElement(new { structuredContent = raw.RootElement, content = "Ignored alternative body" }),
            JsonSerializer.SerializeToElement(new[] { new { type = "text", text } }),
            JsonSerializer.SerializeToElement(new { content = new[] { new { text = new { text } } }, isError = false }),
            JsonSerializer.SerializeToElement(text),
        };
        foreach (var result in cases)
        {
            Assert.Equal(new TimelineToolOutput.ThreadResultMetadata("thread-1", "message-1", false),
                TimelineToolOutput.CompactThreadResult(result));
            var projected = Mcp(result);
            Assert.Equal("threadId: thread-1\nmessageId: message-1", projected.Detail);
            Assert.False(projected.ToolFailed);
            Assert.Null(projected.Image);
        }
        // Tool name and namespace never let unrelated results impersonate this projection.
        Assert.Null(Mcp(raw.RootElement, server: "other").Detail);
        Assert.Null(Mcp(raw.RootElement, tool: "send_to_user").Detail);
        Assert.Null(Mcp(raw.RootElement, tool: "preview_recording_stop").Detail);
        Assert.Null(Mcp(raw.RootElement, method: "item/started").Detail);
    }

    // Frozen T3 :53–69; four explicit failure envelopes retain no private content.
    [Theory]
    [InlineData("\"isError\":true")]
    [InlineData("\"is_error\":true")]
    [InlineData("\"_tag\":\"OrchestratorMcpFailure\"")]
    [InlineData("\"error\":{\"message\":\"Private error\"}")]
    public void FailureMarkersAndTheOnlySafeIdReachTheTimeline(string flag)
    {
        using var payload = JsonDocument.Parse("{" + flag +
            ",\"structuredContent\":{\"threadId\":\"thread-1\",\"error\":\"Private details\"}}");
        var projected = Mcp(payload.RootElement);
        Assert.True(projected.ToolFailed);
        Assert.Equal("threadId: thread-1", projected.Detail);
        Assert.Null(Mcp(JsonSerializer.SerializeToElement("Private plain text")).Detail);
        Assert.Null(Mcp(JsonSerializer.SerializeToElement(new { result = new { body = "Private result" } })).Detail);
    }

    // Frozen T3 :71–84, includes actual UTF-8 > byte budget with fewer UTF-16 units.
    [Fact]
    public void ParsingBudgetsPreserveOuterFailureButNeverLeakInnerOrArbitraryText()
    {
        var emoji = string.Concat(Enumerable.Repeat("😄", 5000));
        var oversizedJson = "{\"threadId\":\"hidden\",\"body\":\"" + emoji + "\"}";
        var contents = new object[]
        {
            new string('x', 1_000_000), oversizedJson,
            Enumerable.Repeat(new { text = """{"threadId":"hidden"}""" }, 33).ToArray(),
            new { content = new { content = new { content = new { content = new { threadId = "too-deep" } } } } }
        };
        foreach (var content in contents)
        {
            var projected = Mcp(JsonSerializer.SerializeToElement(new { isError = true, content }));
            Assert.True(projected.ToolFailed);
            Assert.Null(projected.Detail);
        }
        var direct = Mcp(JsonSerializer.SerializeToElement(new { threadId = "known", body = new string('x', 1_000_000) }));
        Assert.Equal("threadId: known", direct.Detail);
        Assert.False(direct.ToolFailed);

        var injected = Mcp(JsonSerializer.SerializeToElement(new { threadId = "https://example.invalid/forbidden", messageId = "message\nforbidden" }));
        Assert.Null(injected.Detail);
    }

    // Frozen T3 :88, fourteen positive shell phrases.
    [Theory]
    [InlineData("FILE NOT FOUND")]
    [InlineData("No files found")]
    [InlineData("ENOENT")]
    [InlineData("No such file or directory")]
    [InlineData("CommandNotFoundException")]
    [InlineData("command not found")]
    [InlineData("Cannot find path 'a' because it does not exist")]
    [InlineData("The term 'example' is not recognized")]
    [InlineData("is not recognized as the name of a cmdlet")]
    [InlineData("A parameter cannot be found that matches parameter name")]
    [InlineData("<exited with exit code 2>")]
    [InlineData("Exited with exit code 1")]
    [InlineData("exit code: 127")]
    [InlineData("clean exit first, then ExIt CoDe: 3")]
    public void ShellFailurePhrasesMarkBothExistingCommandProjections(string text)
    {
        Assert.True(TimelineToolOutput.ToolOutputIndicatesFailure(text));
        Assert.True(AppCommand(text).ToolFailed);
        Assert.True(CliCommand(text).ToolFailed);
        Assert.False(AppCommand(text, exit: 0).ToolFailed);
    }

    // Frozen T3 :108, eight negative shell phrases.
    [Theory]
    [InlineData("Done")]
    [InlineData("exit code: 0")]
    [InlineData("Exited with exit code 0")]
    [InlineData("cannot find path")]
    [InlineData("is not recognized")]
    [InlineData("exit")]
    [InlineData("not found")]
    [InlineData("the path cannot be found")]
    public void SuccessfulOrIncompletePhrasesDoNotMarkACommandFailed(string text)
    {
        Assert.False(TimelineToolOutput.ToolOutputIndicatesFailure(text));
        Assert.False(AppCommand(text).ToolFailed);
        Assert.False(CliCommand(text).ToolFailed);
        Assert.True(CliCommand(text, exit: 2).ToolFailed);
    }

    // Frozen T3 :125–129: detect exit evidence before clipping the real persisted timeline projection.
    [Fact]
    public void LongOutputFindsTheTerminalFailureWithoutExpandingTheRetainedPayload()
    {
        var log = string.Concat(Enumerable.Repeat("compiling module\n", 4000));
        var failed = log + "<exited with exit code 1>";
        var success = log + "<exited with exit code 0>";
        foreach (var item in new[] { AppCommand(failed), CliCommand(failed) })
        {
            Assert.True(item.ToolFailed);
            var retained = Assert.IsType<string>(item.Detail);
            Assert.StartsWith(TimelineToolOutput.TruncationMarker, retained);
            Assert.EndsWith("<exited with exit code 1>", retained);
            Assert.True(retained.Length <= TimelineToolOutput.MaximumCharacters);
            Assert.Equal(TimelineToolOutput.MaximumLines, retained.Count(c => c == '\n') + 1);
        }
        Assert.False(AppCommand(success).ToolFailed);
        Assert.False(CliCommand(success).ToolFailed);
    }

    // Frozen T3 :158–166 negative safety intent through native surfaces.
    // Unlike T3, generic MCP images are not served or rendered by LiberCode.
    [Fact]
    public async Task NeitherUntrustedToolImageBlocksNorNonPngSnapshotsBecomeInlineImages()
    {
        using var blocks = JsonDocument.Parse("""
            {"content":[
              {"type":"image","data":"AAAA","mimeType":"image/svg+xml"},
              {"type":"image","data":"AAAA","mimeType":"text/html"},
              {"type":"image","source":{"type":"url","url":"https://example.invalid/a.png"}}
            ]}
            """);
        var item = Mcp(blocks.RootElement);
        Assert.Null(item.Image);
        Assert.Null(item.Detail);
        var fixture = Directory.CreateTempSubdirectory("libercode-tool-image-boundary-");
        try
        {
            const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg==";
            var safe = await GeneratedImageStore.SnapshotInlinePngAsync(png, fixture.FullName, default);
            Assert.Equal("image/png", safe?.MimeType);
            foreach (var unsupported in new[]
            {
                "<svg xmlns='http://www.w3.org/2000/svg'><rect width='1' height='1'/></svg>",
                "<html><body>synthetic tool output is not a raster</body></html>"
            })
                Assert.Null(await GeneratedImageStore.SnapshotInlinePngAsync(
                    Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(unsupported)), fixture.FullName, default));
            Assert.Null(await GeneratedImageStore.SnapshotInlinePngAsync("https://example.invalid/a.png", fixture.FullName, default));
        }
        finally { fixture.Delete(recursive: true); }
    }

    private static ProviderStreamEvent Mcp(JsonElement result, string server = "libercode",
        string tool = "t3_thread_send", string method = "item/completed") =>
        Assert.IsType<ProviderStreamEvent>(CodexCliDriver.ProjectNotification(method,
            JsonSerializer.SerializeToElement(new { item = new { type = "mcpToolCall", id = "synthetic", server, tool, result } }), []));

    private static ProviderStreamEvent AppCommand(string output, int? exit = null) =>
        Assert.IsType<ProviderStreamEvent>(CodexCliDriver.ProjectNotification("item/completed",
            JsonSerializer.SerializeToElement(new { item = new
            {
                type = "commandExecution", id = "synthetic", command = "fixture command", aggregatedOutput = output, exitCode = exit
            } }), []));

    private static ProviderStreamEvent CliCommand(string output, int? exit = null) =>
        Assert.IsType<ProviderStreamEvent>(CodexCliDriver.ParseCodexJsonlLine(JsonSerializer.Serialize(new
        {
            type = "item.completed", item = new
            {
                type = "command_execution", id = "synthetic", command = "fixture command", aggregated_output = output, exit_code = exit
            }
        })));
}
