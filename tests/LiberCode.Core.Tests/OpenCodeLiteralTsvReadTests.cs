using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class OpenCodeLiteralTsvReadTests
{
    private const string PathLabel = "/repo/colors.tsv";
    private const string Frozen = "1\tred\n2\tblue\n";

    private static ProviderStreamEvent Project(string text, string path = PathLabel, string status = "completed",
        string tool = "read", string id = "tsv-read")
    {
        var frame = JsonSerializer.SerializeToElement(new { id, type = "tool", tool,
            state = new { status, title = "read", input = new { filePath = path }, output = text } });
        var original = frame.GetRawText();
        var result = OpenCodeServerTurn.ProjectToolActivity(frame);
        Assert.Equal(original, frame.GetRawText());
        Assert.Null(result.ChangedFiles);
        Assert.Null(result.CommandExitCode);
        Assert.Null(result.SearchDisplay);
        return result;
    }

    [Theory]
    [InlineData(Frozen)]
    [InlineData("001\t red \n9\tblue:literal\n")]
    public void PreservesBothNumericCellsAndEveryTabAndLf(string text)
    {
        var result = Project(text);
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, result.Kind);
        Assert.Equal(text, result.Detail);
    }

    [Theory]
    [InlineData("opaque output")]
    [InlineData("1\tred\n")]
    [InlineData("1\tred\n2\tblue")]
    [InlineData("1\tred\n2\tblue\n3\tgreen\n")]
    [InlineData("1\tred\tother\n2\tblue\n")]
    [InlineData("1\tred\r\n2\tblue\r\n")]
    [InlineData("red\t1\n2\tblue\n")]
    [InlineData("1\tred\n2\t\n")]
    [InlineData("1\tred\n2\t   \n")]
    [InlineData("1\tred\n2\t\u202e\n")]
    [InlineData("1\tred\n2\t\u001b\n")]
    [InlineData("1\tred\n2\t青\n")]
    [InlineData("12345678901\tred\n2\tblue\n")]
    public void OtherShapesDoNotAcquireUnnumberedOutput(string text) => Assert.Null(Project(text).Detail);

    [Fact]
    public void WrongReceiptAndBoundsAreRefusedButNumberedReadStillWorks()
    {
        Assert.Null(Project(Frozen, "/repo/colors.csv").Detail);
        Assert.Null(Project(Frozen, "colors.tsv").Detail);
        Assert.Null(Project(Frozen, "/repo/../colors.tsv").Detail);
        Assert.Null(Project(Frozen, status: "running").Detail);
        Assert.Null(Project(Frozen, status: "error").Detail);
        Assert.Null(Project(Frozen, tool: "Read").Detail);
        Assert.Null(Project(Frozen, id: "").Detail);
        Assert.Null(Project("1\t" + new string('a', 257) + "\n2\tx\n").Detail);
        Assert.Equal("red\nblue", Project("1: red\n2: blue").Detail);
    }
}
