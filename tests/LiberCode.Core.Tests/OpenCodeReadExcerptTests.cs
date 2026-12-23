using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class OpenCodeReadExcerptTests(ITestOutputHelper output)
{
    private const string PathLabel = "/repo/src/main.ts";
    // Frozen itemDetail.test.ts:88, third numbered text variant. The
    // native OpenCode completed tool part carries this already-received text
    // in state.output and the literal path in its filePath input. No tool
    // invocation, provider call, or file inspection is performed.
    private const string Wire = "Read file " + PathLabel + ", lines 21-23\r\n21:   const rows = [\r\n22:\r\n23: \t];";
    private const string Expected = "Read file " + PathLabel + ", lines 21-23\n21:   const rows = [\n22:\n23: \t];";

    [Fact]
    public void CompletedReadRetainsExactBoundedNumberedExcerpt()
    {
        var value = JsonSerializer.SerializeToElement(new
        {
            id = "offline-read-fixture", type = "tool", tool = "read",
            state = new { status = "completed", title = "read", input = new { filePath = PathLabel }, output = Wire }
        });
        var raw = value.GetRawText();
        var state = value.GetProperty("state");
        Assert.Equal(Wire, state.GetProperty("output").GetString());
        Assert.Equal(PathLabel, state.GetProperty("input").GetProperty("filePath").GetString());
        var evt = OpenCodeServerTurn.ProjectToolActivity(value);
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, evt.Kind);
        Assert.Equal("offline-read-fixture", evt.ActivityId);
        Assert.Equal("read", evt.ToolName);
        Assert.Equal("read", evt.Text);
        Assert.Equal(ActivityKind.ReadOrSearch, evt.Activity ?? ToolActivityProjection.Classify(evt.ToolName));
        Assert.False(evt.ToolFailed);
        Assert.Null(evt.ChangedFiles);
        Assert.Null(evt.CommandExitCode);
        Assert.Null(evt.SearchDisplay);
        Assert.Equal(raw, value.GetRawText());
        output.WriteLine("native OpenCode read preflight: exact completed synthetic read identity, path and CRLF/blank/indentation payload preserved; no execution or file access");
        if (evt.Detail is null)
            output.WriteLine("native OpenCode read old outcome: completed read drops the exact already-received numbered excerpt");
        Assert.True(evt.Detail == Expected,
            "native OpenCode read red: completed native read must retain the exact bounded numbered excerpt in inert work-log output");
        output.WriteLine("native OpenCode read accepted: exact inert numbered excerpt, original indentation blank line and tab preserved");
    }
}
