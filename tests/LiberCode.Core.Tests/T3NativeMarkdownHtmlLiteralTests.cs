using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeMarkdownHtmlLiteralTests
{
    // Frozen T3 apps/mobile/src/lib/markdownHtml.test.ts:265.
    [Fact]
    public void KeepsBothAuthoredDriveSpellingsWhileDecodingProseEmphasisEscape()
    {
        const string prose = @"Saved to C:\Users\fixture\.t3\_build\shot.png and C:/work\.config.";
        const string source = prose + @" Then \*this\*.";
        Assert.Equal(new[] { prose + " Then *this*." }, ThreadFind.VisibleMarkdownBlocks(source).ToArray());
    }
}
