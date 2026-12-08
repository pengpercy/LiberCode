using System.Text.Json;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerContextRecordsBoundaryTests
{
    [Fact]
    public void NormalizedTerminalRecordIsAnImmutableValueSnapshotWithLiteralUnicode()
    {
        const string original = "  first line\nsecond 👩‍💻 e\u0301\u0302  ";
        var value = new[] { Terminal(original) };
        var capture = Assert.IsType<ComposerContextClipboard.Fragment>(ComposerContextClipboard.Decode(Encode(value)));
        value[0] = Terminal("replacement");

        Assert.Equal(original, capture.SingleLiteral);
        using var serialized = JsonDocument.Parse(capture.Json);
        var record = Assert.Single(serialized.RootElement.GetProperty("records").EnumerateArray());
        Assert.Equal("capture-1", record.GetProperty("contextId").GetString());
        Assert.Equal(original, record.GetProperty("text").GetString());
        Assert.Equal(14, record.GetProperty("lineStart").GetInt32());
        Assert.Equal(15, record.GetProperty("lineEnd").GetInt32());
        Assert.Equal(capture, ComposerContextClipboard.Decode(capture.Json));
    }

    [Theory]
    [InlineData(63_998, true)]
    [InlineData(63_999, false)]
    public void TerminalValueBoundaryAcceptsAnExactLimitAndRejectsOversizeRatherThanClipping(int ascii, bool accepted)
    {
        var text = new string('t', ascii) + "😀";
        var capture = Assert.IsType<ComposerContextClipboard.Fragment>(ComposerContextClipboard.Decode(Encode([Terminal(text)])));
        using var serialized = JsonDocument.Parse(capture.Json);
        var records = serialized.RootElement.GetProperty("records");
        Assert.Equal(accepted ? 1 : 0, records.GetArrayLength());
        Assert.Equal(accepted ? text : null, capture.SingleLiteral);
    }

    private static string Encode(object[] records) =>
        JsonSerializer.Serialize(new { version = 1, source = new { environmentId = "fixture", threadId = "thread" }, records });

    private static object Terminal(string text) => new
    {
        version = 1, contextId = "capture-1", kind = "terminal", label = "Terminal lines",
        terminalId = "terminal-1", terminalLabel = "Terminal", lineStart = 14, lineEnd = 15, text
    };
}
