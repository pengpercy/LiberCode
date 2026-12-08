using System.Text.Json;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NotebookOutputTests
{
    [Theory]
    [InlineData("Processing…\r\u001b[2KDone", "Done")]
    [InlineData("Status: waiting\r\u001b[9G\u001b[Kdone", "Status: done")]
    public void SavedNotebookStreamReplaysHorizontalMovesAndErases(string input, string expected) =>
        Assert.Equal(expected, ParseStream([input]));

    [Fact]
    public void HugeCursorAddressesRemainBoundedAcrossAllFourHundredSavedRows()
    {
        var input = string.Concat(Enumerable.Repeat("\u001b[999999999C\u001b[Kb\n\u009b999999999G\u009bKc\n", 200));
        var output = ParseStream([input]);
        Assert.InRange(output.Length, 1, input.Length + 400);
        Assert.Equal(Enumerable.Range(0, 200).SelectMany(_ => new[] { "b", "c" }),
            output.Trim().Split('\n').Select(line => line.TrimStart()));
    }

    [Fact]
    public void SplitEscapesAndWideGlyphsCannotRewriteOtherSavedLines()
    {
        string[] chunks = ["previous\r\n😀old\r\u001b[", "2G\u001b[Knew\n\u001b[", "30A\u001b[2Kdone\n"];
        Assert.Equal("previous\n new\ndone\n", ParseStream(chunks));
    }

    private static string ParseStream(string[] chunks)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            nbformat = 4, cells = new[] { new { cell_type = "code", source = "never executed",
                outputs = new[] { new { output_type = "stream", name = "stdout", text = chunks } } } },
        });
        var saved = SavedNotebookPreview.Parse(bytes);
        return Assert.Single(Assert.Single(saved.Cells).Outputs).Text;
    }
}
