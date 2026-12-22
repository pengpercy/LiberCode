using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalWrappedCompilerLocationTests
{
    private const string Path = "./src/wrapped-owned-source.cs";
    private const string Source = Path + ":2:1";

    [Fact]
    public void SoftWrapCarriesOneCompleteCheckoutDiagnosticAcrossBothRows()
    {
        const int width = 20;
        var screen = new VtScreenBuffer(cols: width, rows: 4);
        screen.FeedText(Source + " trailing prose");
        var shot = screen.GetSourceLocationSnapshot(0);
        Assert.True(shot.RowWraps[1].IsContinuation);
        var first = Assert.IsType<TerminalCompilerLink>(TerminalCompilerLink.AtCell(shot, (0, 4), windows: false));
        var last = Assert.IsType<TerminalCompilerLink>(TerminalCompilerLink.AtCell(shot, (1, 2), windows: false));
        foreach (var link in new[] { first, last })
        {
            Assert.Equal(Path, link.Path);
            Assert.Equal(2, link.Line);
            Assert.Equal(1, link.Column);
            Assert.True(link.IsWrappedLocalDiagnostic);
            Assert.Equal(new TerminalLinkCell(0, 0), link.WrappedStart);
            Assert.Equal(new TerminalLinkCell(1, Source.Length - width - 1), link.WrappedEnd);
        }
        Assert.Equal(0, first.Start);
        Assert.Equal(width, first.End);
        Assert.Equal(0, last.Start);
        Assert.Equal(Source.Length - width, last.End);
        Assert.Null(TerminalCompilerLink.AtCell(shot, (1, Source.Length - width), windows: false));
    }

    [Theory]
    [InlineData("./src/wrapped-owned-source.cs:2:1", true)]
    [InlineData("./src/../wrapped-owned-source.cs:2:1", false)]
    [InlineData("https://site.test/src/wrapped-owned-source.cs:2:1", false)]
    [InlineData("/home/author/src/wrapped-owned-source.cs:2:1", false)]
    [InlineData("./src/wrapped-owned-source.cs:02:1", false)]
    public void OnlyTrueSoftWrapAndASafeExactRelativeTokenProduceTheNewTypedHit(string source, bool allowed)
    {
        const int width = 16;
        var soft = new VtScreenBuffer(cols: width, rows: 5);
        soft.FeedText(source + " ");
        Assert.Equal(allowed, TerminalCompilerLink.AtCell(soft.GetSourceLocationSnapshot(0), (0, 5), windows: false)
            is { IsWrappedLocalDiagnostic: true });

        var hard = new VtScreenBuffer(cols: width, rows: 5);
        hard.FeedText(source[..13] + "\r\n" + source[13..] + " ");
        Assert.False(TerminalCompilerLink.AtCell(hard.GetSourceLocationSnapshot(0), (0, 5), windows: false)
            is { IsWrappedLocalDiagnostic: true });
    }
}
