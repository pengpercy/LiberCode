using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3TerminalCompilerLinkTests
{
    [Fact]
    public void TheGoDiagnosticExcludesItsFinalColonAndMessage()
    {
        const string terminal = "./main.go:10:5: undefined: x";
        const string clickable = "./main.go:10:5";
        var expected = new TerminalCompilerLink("./main.go", 10, 5, 0, clickable.Length);
        Assert.All(Enumerable.Range(0, clickable.Length), index =>
            Assert.Equal(expected, TerminalCompilerLink.At(terminal, index)));
        Assert.All(Enumerable.Range(clickable.Length, terminal.Length - clickable.Length), index =>
            Assert.Null(TerminalCompilerLink.At(terminal, index)));
    }

    [Theory]
    [InlineData("../outside.go:8:2: error")]
    [InlineData("/tmp/outside.go:8:2: error")]
    [InlineData("https://example.invalid/f.go:8:2")]
    [InlineData("./main.go:0:2: error")]
    public void OutsideAndInvalidCandidatesDoNotAdvertiseACompilerSpan(string text)
    {
        Assert.All(Enumerable.Range(0, text.Length), index => Assert.Null(TerminalCompilerLink.At(text, index)));
    }
}
