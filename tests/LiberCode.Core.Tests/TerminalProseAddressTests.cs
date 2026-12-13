using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalProseAddressTests
{
    [Theory]
    [InlineData("see README.md, Node.js v22 on 127.0.0.1:3000")]
    [InlineData("0.0.0.0:1")]
    [InlineData("255.255.255.255:65535")]
    [InlineData("127.0.0.1:8080: listening")]
    public void BareAddressesHaveNoClickableCells(string text)
    {
        var vt = new VtScreenBuffer(cols: 80, rows: 3);
        vt.FeedText(text);
        var screen = vt.GetSnapshot(0);
        foreach (var windows in new[] { false, true })
            for (var index = 0; index < text.Length; index++)
                Assert.Null(TerminalCompilerLink.AtCell(screen, (0, index), windows));
    }

    [Theory]
    [InlineData("./127.0.0.1:3000", "./127.0.0.1", 3000, null)]
    [InlineData("src/127.0.0.1:3000", "src/127.0.0.1", 3000, null)]
    [InlineData("127.0.0.1:3000:7", "127.0.0.1", 3000, 7)]
    [InlineData("127.0.0.1:65536", "127.0.0.1", 65536, null)]
    [InlineData("256.0.0.1:3000", "256.0.0.1", 3000, null)]
    [InlineData("127.0.0.1.cs:12", "127.0.0.1.cs", 12, null)]
    [InlineData("main.go:10:5", "main.go", 10, 5)]
    public void ExplicitPathsAndSourceLocationsStillHaveExactSpans(string text, string path, int line, int? column)
    {
        var expected = new TerminalCompilerLink(path, line, column, 0, text.Length);
        foreach (var windows in new[] { false, true })
            for (var index = 0; index < text.Length; index++)
                Assert.Equal(expected, TerminalCompilerLink.At(text, index, windows));
    }
}
