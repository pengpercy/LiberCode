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

    [Theory]
    [InlineData(@"C:\checkout with space\src\Program.cs(12,7): error CS1001", @"C:\checkout with space\src\Program.cs(12,7)", @"C:\checkout with space\src\Program.cs", 12, 7)]
    [InlineData(@"  2>  src\Program.cs(18, 6): warning", @"src\Program.cs(18, 6)", @"src\Program.cs", 18, 6)]
    [InlineData(@"src\Program.cs:21:4: error", @"src\Program.cs:21:4", @"src\Program.cs", 21, 4)]
    [InlineData(@"./src/Program.cs(8): warning", @"./src/Program.cs(8)", @"./src/Program.cs", 8, null)]
    public void WindowsCompilerDiagnosticsKeepOnlyTheExactLocationClickable(string text, string clickable,
        string path, int line, int? column)
    {
        var start = text.IndexOf(clickable, StringComparison.Ordinal);
        var end = start + clickable.Length;
        var expected = new TerminalCompilerLink(path, line, column, start, end);
        Assert.All(Enumerable.Range(0, text.Length), i =>
            Assert.Equal(i >= start && i < end ? expected : null, AtWindows(text, i)));
    }

    [Theory]
    [InlineData(@"C:relative\Program.cs(1,1): error")]
    [InlineData(@"\relative\Program.cs(1,1): error")]
    [InlineData(@"\\server\Share Dir\Program.cs:1:1: error")]
    [InlineData(@"\\?\C:\source\Program.cs(1,1): error")]
    [InlineData(@"src\..\Program.cs(1,1): error")]
    [InlineData(@"src\NUL.cs(1,1): error")]
    [InlineData(@"src\NUL .cs(1,1): error")]
    [InlineData(@"src\COM¹.cs(1,1): error")]
    [InlineData(@"src\Program.cs(0,1): error")]
    [InlineData(@"src\Program.cs(1,0): error")]
    public void WindowsCompilerLocationsNeverReinterpretForeignPathsOrDeviceNames(string text)
    {
        Assert.All(Enumerable.Range(0, text.Length), index => Assert.Null(AtWindows(text, index)));
    }

    private static TerminalCompilerLink? AtWindows(string text, int index)
    {
        var overload = typeof(TerminalCompilerLink).GetMethod(nameof(TerminalCompilerLink.At),
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic, null,
            [typeof(string), typeof(int), typeof(bool)], null);
        return overload is null ? TerminalCompilerLink.At(text, index)
            : overload.Invoke(null, [text, index, true]) as TerminalCompilerLink;
    }
}
