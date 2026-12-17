using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalGrepFallbackTests
{
    [Fact]
    public void FrozenGrepOutputKeepsTheWholeTokenAndASeparateHalfOpenFallback()
    {
        const string prefix = "./src/a.js:1";
        const string token = prefix + ":function";
        const string row = token + " inner() {";
        var term = new VtScreenBuffer(80, 4);
        term.FeedText(row);
        var screen = term.GetSnapshot(0);
        for (var cell = 0; cell < row.Length; cell++)
        {
            var hit = TerminalCompilerLink.At(row, cell, windows: false);
            Assert.Equal(hit, TerminalCompilerLink.AtCell(screen, (0, cell), windows: false));
            if (cell >= token.Length)
            {
                Assert.Null(hit);
                continue;
            }

            Assert.NotNull(hit);
            Assert.True(hit.IsGrepToken);
            Assert.Equal(token, hit.Path);
            Assert.Null(hit.Line);
            Assert.Null(hit.Column);
            Assert.Equal((0, token.Length), (hit.Start, hit.End));
            if (cell < prefix.Length)
            {
                var fallback = Assert.IsType<TerminalCompilerLink>(hit.Fallback);
                Assert.Equal("./src/a.js", fallback.Path);
                Assert.Equal(1, fallback.Line);
                Assert.Null(fallback.Column);
                Assert.Equal((0, prefix.Length), (fallback.Start, fallback.End));
            }
            else Assert.Null(hit.Fallback);
        }
    }

    [Theory]
    [InlineData("./../a.js:1:function")]
    [InlineData("./src/./a.js:1:function")]
    [InlineData("./src/a.js:0:function")]
    [InlineData("https://example.invalid/./src/a.js:1:function")]
    [InlineData("./src/a.js:1:function.more")]
    public void MalformedGrepTokensCannotRescanTheirInnerPath(string text)
    {
        for (var i = 0; i < text.Length; ++i)
            Assert.Null(TerminalCompilerLink.At(text, i, windows: false));
    }

    [Fact]
    public void APhysicalWrapCannotPromoteAnIncompleteLiteralToAValidLink()
    {
        const string token = "./src/a.js:1:function";
        var term = new VtScreenBuffer(token.Length, 4);
        term.FeedText(token + "Suffix inner() {");
        var screen = term.GetSnapshot(0);
        Assert.True(TerminalLogicalLink.IsSoftWrapped(screen, 0));
        for (var i = 0; i < token.Length; ++i)
            Assert.Null(TerminalCompilerLink.AtCell(screen, (0, i), windows: false));
    }
}
