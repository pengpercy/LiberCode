using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class OpenCodeReadExcerptBoundaryTests
{
    private const string Label = "/repo/src/main.ts";
    private const string Valid = "Read file " + Label + ", lines 21-23\n21:   const rows = [\n22:\n23: \t];";

    private static ProviderStreamEvent Project(string excerpt, string path = Label,
        string status = "completed", string tool = "read", string id = "read-fixture")
    {
        var part = JsonSerializer.SerializeToElement(new { id, type = "tool", tool,
            state = new { status, title = "read", input = new { filePath = path }, output = excerpt } });
        var raw = part.GetRawText();
        var evt = OpenCodeServerTurn.ProjectToolActivity(part);
        Assert.Equal(raw, part.GetRawText());
        Assert.Null(evt.ChangedFiles);
        Assert.Null(evt.CommandExitCode);
        Assert.Null(evt.SearchDisplay);
        return evt;
    }

    [Fact]
    public void LiteralPositiveRangePreservesWhitespaceAndUnicodeWithoutChangingAuthority()
    {
        var text = "Read file /repo/src/a b.ts, lines 2147483647-2147483647\r\n2147483647:  😀 \t ";
        var evt = Project(text, "/repo/src/a b.ts");
        Assert.Equal(text.Replace("\r\n", "\n", StringComparison.Ordinal), evt.Detail);
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, evt.Kind);
        Assert.Equal("read-fixture", evt.ActivityId);
        Assert.False(evt.ToolFailed);
        Assert.Equal(evt.Detail, TimelineToolOutput.RetainTail(evt.Detail));
    }

    [Theory]
    [InlineData("Read file /repo/src/other.ts, lines 21-23\n21: x\n22:\n23: y")]
    [InlineData("Read file /repo/src/main.ts, lines 021-23\n21: x\n22:\n23: y")]
    [InlineData("Read file /repo/src/main.ts, lines 0-2\n0: x\n1:\n2: y")]
    [InlineData("Read file /repo/src/main.ts, lines 21-23\n21: x\n23:\n23: y")]
    [InlineData("Read file /repo/src/main.ts, lines 21-23\n21: x\n22:\n23: y\n")]
    [InlineData("Read file /repo/src/main.ts, lines 21-23\n21:x\n22:\n23: y")]
    [InlineData("Read file /repo/src/main.ts, lines 21-23\n21: x\r22:\n23: y")]
    [InlineData("Read file /repo/src/main.ts, lines 21-23\n21: x\n22:\n23: \u202e")]
    [InlineData("Read file /repo/src/main.ts, lines 21-23\n21: x\n22:\n23: \U000e0001")]
    [InlineData("Read file /repo/src/main.ts, lines 21-23\n21: x\n22:\n23: \u001b")]
    [InlineData("Read file /repo/src/main.ts, lines 21-23\n21: x\n22:\n23: \u2028")]
    [InlineData("Read file /repo/src/main.ts, lines 21-23\n21: x\n22:\n23: \ufffd")]
    [InlineData("Read file /repo/src/main.ts, lines 2147483648-2147483648\n2147483648: x")]
    [InlineData("Read file /repo/src/main.ts, lines 23-21\n23: x")]
    [InlineData("opaque output")]
    public void InvalidExcerptLeavesExistingPassiveFallback(string excerpt) => Assert.Null(Project(excerpt).Detail);

    [Theory]
    [InlineData("running", "read", "id", Label)]
    [InlineData("error", "read", "id", Label)]
    [InlineData("completed", "Read", "id", Label)]
    [InlineData("completed", "glob", "id", Label)]
    [InlineData("completed", "read", "", Label)]
    [InlineData("completed", "read", "bad\u202e", Label)]
    [InlineData("completed", "read", "id", "/repo/../repo/src/main.ts")]
    [InlineData("completed", "read", "id", "repo/src/main.ts")]
    [InlineData("completed", "read", "id", "/repo//src/main.ts")]
    [InlineData("completed", "read", "id", "/repo/a\tfile.ts")]
    public void OnlyExactOrdinaryCompletedReadIdentityCanDisplay(string status, string tool, string id, string path)
    {
        var text = Valid.Replace(Label, path, StringComparison.Ordinal);
        Assert.Null(Project(text, path, status, tool, id).Detail);
    }

    [Fact]
    public void SizeAndLineCountAreCompleteOrRefusedNotTailGuessed()
    {
        var large = "Read file " + Label + ", lines 1-1\n1: " + new string('a', TimelineToolOutput.MaximumCharacters);
        Assert.Null(Project(large).Detail);
        var lines = string.Join('\n', Enumerable.Range(1, TimelineToolOutput.MaximumLines).Select(i => $"{i}: x"));
        Assert.Null(Project($"Read file {Label}, lines 1-{TimelineToolOutput.MaximumLines}\n{lines}").Detail);
        var bounded = "Read file " + Label + ", lines 1-1\n1: ";
        bounded += new string('a', TimelineToolOutput.MaximumCharacters - bounded.Length);
        Assert.Equal(bounded, Project(bounded).Detail);
    }

    [Theory]
    [InlineData("""{"id":"read-fixture","type":"tool","tool":"read","state":{"status":"completed","input":{"filePath":"/repo/src/main.ts"},"output":"\uD800"}}""")]
    [InlineData("""{"id":"read-fixture","type":"\uD800","tool":"read","state":{"status":"completed","input":{"filePath":"/repo/src/main.ts"},"output":"Read file /repo/src/main.ts, lines 1-1\n1: x"}}""")]
    [InlineData("""{"id":"read-fixture","type":"tool","tool":"read","state":{"status":"completed","input":{"filePath":"\uD800"},"output":"Read file /repo/src/main.ts, lines 1-1\n1: x"}}""")]
    public void MalformedEscapedSurrogateDoesNotBreakTheExistingToolProjection(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        var evt = OpenCodeServerTurn.ProjectToolActivity(doc.RootElement);
        Assert.Null(evt.Detail);
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, evt.Kind);
    }

    [Theory]
    [InlineData("\"id\":\"duplicate\",")]
    [InlineData("\"unknown\":true,")]
    [InlineData("\"tool\":\"read\",")]
    public void DuplicateOrUnknownPartFieldsAreRefused(string extra)
    {
        var raw = "{\"id\":\"read-fixture\",\"type\":\"tool\",\"tool\":\"read\"," + extra +
            "\"state\":{\"status\":\"completed\",\"input\":{\"filePath\":" + JsonSerializer.Serialize(Label) +
            "},\"output\":" + JsonSerializer.Serialize(Valid) + "}}";
        using var doc = JsonDocument.Parse(raw);
        Assert.Null(OpenCodeServerTurn.ProjectToolActivity(doc.RootElement).Detail);
    }

    [Theory]
    [InlineData("\"status\":\"completed\",", "")]
    [InlineData("\"output\":\"duplicate\",", "")]
    [InlineData("\"unexpected\":true,", "")]
    [InlineData("", "\"filePath\":\"/other\",")]
    [InlineData("", "\"offset\":-1,")]
    [InlineData("", "\"offset\":21,")]
    [InlineData("", "\"limit\":3,")]
    [InlineData("", "\"limit\":\"1\",")]
    [InlineData("", "\"unknown\":true,")]
    [InlineData("", "\"\\uD800\":true,")]
    public void DuplicateUnknownOrMalformedRelevantStateAndInputAreRefused(string extraState, string extraInput)
    {
        var raw = "{\"id\":\"read-fixture\",\"type\":\"tool\",\"tool\":\"read\",\"state\":{" + extraState +
            "\"status\":\"completed\",\"input\":{" + extraInput + "\"filePath\":" + JsonSerializer.Serialize(Label) +
            "},\"output\":" + JsonSerializer.Serialize(Valid) + "}}";
        using var doc = JsonDocument.Parse(raw);
        Assert.Null(OpenCodeServerTurn.ProjectToolActivity(doc.RootElement).Detail);
    }
}
