using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3WindowsProsePathBoundariesTests
{
    // Adjacent coverage for the frozen markdownWindowsPaths.test.ts:22 prose case.
    // Nothing here resolves, verifies, or opens a destination.
    [Theory]
    [InlineData(@"C:\x\_main.py", @"C:\x\_main.py")]
    [InlineData(@"C\:\x\\\_main.py", @"C:\x\_main.py")]
    [InlineData(@"D:/root/.t3\shot.png", @"D:/root/.t3\shot.png")]
    public void ADriveWordPreservesLiteralSpellingWithoutChangingAdjacentMarkdown(string source, string visible)
    {
        const string leading = "🐱 ";
        const string ending = @" and \*this\* and ~~then~~";
        string authored = leading + source + ending;
        Assert.True(TranscriptMarkdown.TryReadWindowsProsePath(authored, leading.Length, out var projected, out var end));
        Assert.Equal(visible, projected);
        Assert.Equal(leading.Length + source.Length, end);
        Assert.Equal(leading + visible + " and *this* and then", ThreadFind.VisibleMarkdown(authored));
        Assert.Equal([leading.Length], ThreadFind.Occurrences(ThreadFind.VisibleMarkdown(authored), visible));
    }

    [Theory]
    [InlineData(@"XC:\src\main.py", 1)]
    [InlineData(@"_C:\src\main.py", 1)]
    [InlineData(@"C:src\main.py", 0)]
    [InlineData(@"C\:src\main.py", 0)]
    public void DoesNotStartAStandaloneDriveWordAtAnEmbeddedOrRelativePosition(string source, int start) =>
        Assert.False(TranscriptMarkdown.TryReadWindowsProsePath(source, start, out _, out _));
}
