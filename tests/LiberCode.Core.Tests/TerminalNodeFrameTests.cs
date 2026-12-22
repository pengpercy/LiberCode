using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalNodeFrameTests
{
    // Frozen terminal-links.test.ts:96. A normalized target is never a replacement
    // for the physical cell offsets: even the optional version is a hit target.
    [Theory]
    [InlineData("file:///tmp/esm/boom.mjs:2:9", "/tmp/esm/boom.mjs", 2, 9)]
    [InlineData("file:///tmp/esm/boom.mjs#v1:2:9", "/tmp/esm/boom.mjs", 2, 9)]
    [InlineData("file:///tmp/my%20app/some%20file.mjs#v27:10:15", "/tmp/my app/some file.mjs", 10, 15)]
    public void UnixFramesKeepTheEncodedSpan(string location, string path, int line, int column)
    {
        const string prefix = "    at main (";
        var text = prefix + location + ")";
        var vt = new VtScreenBuffer(cols: 100, rows: 3);
        vt.FeedText(text);
        var screen = vt.GetSnapshot(0);
        Assert.Equal(text, vt.ExtractText(0, 0, 0, text.Length - 1, 0));
        for (var index = 0; index < screen.Columns; index++)
        {
            Assert.Null(TerminalCompilerLink.AtCell(screen, (0, index), windows: true));
            var link = TerminalCompilerLink.AtCell(screen, (0, index), windows: false);
            if (index < prefix.Length || index >= prefix.Length + location.Length) Assert.Null(link);
            else
            {
                Assert.NotNull(link);
                Assert.False(link.IsPythonTraceback);
                Assert.Equal((path, line, (int?)column, prefix.Length, prefix.Length + location.Length),
                    (link.Path, link.Line, link.Column, link.Start, link.End));
            }
        }
    }

    [Theory]
    [InlineData("file://host/tmp/a.mjs:2:9")]
    [InlineData("file://localhost/tmp/a.mjs:2:9")]
    [InlineData("file:////share/a.mjs:2:9")]
    [InlineData("file:///tmp//a.mjs:2:9")]
    [InlineData("file:///tmp/./a.mjs:2:9")]
    [InlineData("file:///tmp/../a.mjs:2:9")]
    [InlineData("file:///tmp/%2e%2e/a.mjs:2:9")]
    [InlineData("file:///tmp/%2Fa.mjs:2:9")]
    [InlineData("file:///tmp/%5ca.mjs:2:9")]
    [InlineData("file:///tmp/%00a.mjs:2:9")]
    [InlineData("file:///tmp/%2520a.mjs:2:9")]
    [InlineData("file:///tmp/a%2.mjs:2:9")]
    [InlineData("file:///tmp/a%ZZ.mjs:2:9")]
    [InlineData("file:///tmp/a b.mjs:2:9")]
    [InlineData("file:///tmp/a.mjs?raw:2:9")]
    [InlineData("file:///tmp/a.mjs#L2C9:2:9")]
    [InlineData("file:///tmp/a.mjs#v:2:9")]
    [InlineData("file:///tmp/a.mjs#v1#v2:2:9")]
    [InlineData("file:///tmp/a.mjs:2")]
    [InlineData("file:///tmp/a.mjs:0:9")]
    [InlineData("file:///tmp/a.mjs:2:0")]
    [InlineData("file:///tmp/a.mjs:1234567890:9")]
    [InlineData("file:///tmp/a.mjs:2:1234567890")]
    [InlineData(@"file:///tmp\foo.mjs:2:9")]
    public void ForeignOrMalformedUrisHaveNoFallback(string location) =>
        AssertInert($"    at main ({location})");

    [Theory]
    [InlineData("**file:///tmp/a.mjs:2:9**")]
    [InlineData("see at main (file:///some folder/a.mjs:2:9)")]
    [InlineData("at main (file:///tmp/a.mjs:2:9) extra")]
    [InlineData("at main (file:///tmp/a.mjs:2:9) other.mjs:1:2")]
    [InlineData("at main (file:///tmp/a.mjs:2:9")]
    [InlineData("at main file:///tmp/a.mjs:2:9")]
    [InlineData("at (file:///tmp/a.mjs:2:9)")]
    [InlineData("at main (file:///tmp/a.js:2:9)")]
    [InlineData("at main (FILE:///some folder/a.mjs:2:9)")]
    [InlineData("at main (https://example.invalid/a.mjs:2:9)")]
    public void OnlyCompleteUnixEsmFramesAreRecognized(string text) => AssertInert(text);

    [Fact]
    public void EncodedWindowsLocalDriveFrameNeverBecomesAUnixSourceLocation()
    {
        const string text = "    at main (file:///c%3A/my%20app/boom.mjs:10:15)";
        Assert.All(Enumerable.Range(0, text.Length), index =>
            Assert.Null(TerminalCompilerLink.At(text, index, windows: false)));
    }

    private static void AssertInert(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            Assert.Null(TerminalCompilerLink.At(text, index, windows: false));
            Assert.Null(TerminalCompilerLink.At(text, index, windows: true));
        }
    }

    [Fact]
    public void AFrameCannotBeAContinuationOrEndAtAnAmbiguousRightMargin()
    {
        const string frame = "    at main (file:///tmp/a.mjs:2:9)";
        const int width = 80;
        var vt = new VtScreenBuffer(cols: width, rows: 6);
        vt.FeedText(new string('x', width) + frame + "\r\n" + frame + "\r\n" +
            frame.PadLeft(width) + "not a stack");
        var screen = vt.GetSnapshot(0);
        Assert.Equal(frame, vt.ExtractText(1, 0, 1, frame.Length - 1, 0));
        Assert.Equal(frame, vt.ExtractText(2, 0, 2, frame.Length - 1, 0));
        Assert.Equal(')', screen.Lines[3][width - 1].Char);
        Assert.Equal('n', screen.Lines[4][0].Char);
        for (var index = 0; index < width; index++)
        {
            Assert.Null(TerminalCompilerLink.AtCell(screen, (1, index), windows: false));
            Assert.Null(TerminalCompilerLink.AtCell(screen, (3, index), windows: false));
        }
        Assert.NotNull(TerminalCompilerLink.AtCell(screen, (2, frame.IndexOf(':')), windows: false));
    }
}
