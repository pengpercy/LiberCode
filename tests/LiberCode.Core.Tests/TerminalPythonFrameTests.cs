using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalPythonFrameTests
{
    [Theory]
    [InlineData("  File \"/home/dev/app/x.py\", line 12, in f", "/home/dev/app/x.py", 12, false)]
    [InlineData("  File \"./local app/run.py\", line 4", "./local app/run.py", 4, false)]
    [InlineData("  File \"C:\\local app\\x.py\", line 12, in <module>", "C:\\local app\\x.py", 12, true)]
    [InlineData("File \"x.py\", line 7, in g     ", "x.py", 7, true)]
    public void PythonPathOnlyCarriesItsFollowingLineNumber(string frame, string path, int line, bool windows)
    {
        var start = frame.IndexOf(path, StringComparison.Ordinal);
        var end = start + path.Length;
        for (var at = 0; at < frame.Length; at++)
        {
            var link = TerminalCompilerLink.At(frame, at, windows);
            if (at < start || at >= end) Assert.Null(link);
            else
            {
                Assert.NotNull(link);
                Assert.True(link.IsPythonTraceback);
                Assert.Equal((path, line, (int?)null, start, end), (link.Path, link.Line, link.Column, link.Start, link.End));
            }
        }
    }

    [Theory]
    [InlineData("File \"../foreign.py\", line 1", false)]
    [InlineData("File \"/tmp/../outside.py\", line 3", false)]
    [InlineData("File \"//example/share.py\", line 2", false)]
    [InlineData("File \"C:\\app\\file.py\", line 2", false)]
    [InlineData("File \"/tmp/file.py\", line 2", true)]
    [InlineData("File \"C:\\app\\NUL.py\", line 2", true)]
    [InlineData("File \"C:app.py\", line 2", true)]
    [InlineData("File \"file:///example.py\", line 1", false)]
    [InlineData("File \"x.py\", line 0", false)]
    [InlineData("File \"x.py\", line 1234567890", false)]
    [InlineData("not a File \"x.py\", line 1", false)]
    [InlineData("File \"x.py\", line 12 extra", false)]
    [InlineData("File \"x.py\", line x, in main.py:1:1", false)]
    [InlineData("File \"<stdin>\", line 12", false)]
    public void InvalidAndForeignFrameShapesStayInert(string frame, bool windows) =>
        Assert.All(Enumerable.Range(0, frame.Length), at => Assert.Null(TerminalCompilerLink.At(frame, at, windows)));
}
