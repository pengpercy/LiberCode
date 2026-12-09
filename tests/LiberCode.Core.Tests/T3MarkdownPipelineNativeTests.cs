using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

// Scope: frozen T3 markdownPipeline.test.ts at 15a3ce8, native prose and explicit HTTP.
public sealed class T3MarkdownPipelineNativeTests
{
    private const string Backtick = "\u0060";
    private const string Fence = Backtick + Backtick + Backtick;

    [Theory] // :425–450
    [InlineData(@"Saved to C:\Users\me\.t3\_build and (C:\.scratch) and C:/work\.config.", @"Saved to C:\Users\me\.t3\_build and (C:\.scratch) and C:/work\.config.")]
    [InlineData(@"Escaped C:\\Users\\me", @"Escaped C:\\Users\\me")]
    [InlineData(@"See C:\x and \*this\* and Note:\*that\*.", @"See C:\x and *this* and Note:*that*.")]
    [InlineData(Backtick + @"C:\me\.t3" + Backtick + @" and C:\me\.t3", @"C:\me\.t3 and C:\me\.t3")]
    [InlineData(@"\*\*literal\*\* and \_\_ and \~\~", @"**literal** and __ and ~~")]
    public void WindowsDriveWordsKeepSeparatorsWhileProseEscapesStayLiteral(string markdown, string visible) =>
        Assert.Equal(visible, ThreadFind.VisibleMarkdown(markdown));

    [Fact]
    public void NativeCodeSpansAndFencesNeverDecodeProseEscapes()
    {
        const string literal = @"C:\me\.t3 \*code\*";
        Assert.Equal(literal, ThreadFind.VisibleMarkdown(Backtick + literal + Backtick));
        Assert.Equal(literal, ThreadFind.VisibleMarkdown(Fence + "text\n" + literal + "\n" + Fence));
    }

    [Fact] // :33–63, only explicit HTTP(S) in plain body text.
    public void ExistingExplicitHttpBoundariesRetainTheRawUrlRatherThanProsePunctuation()
    {
        string[] urls = ["https://x.com/dimasike_", "http://example.com/name__", "HTTPS://example.com/name_",
            "https://example.com/a_(b)_", "https://example.com/?name=value_", "https://example.com/#section_",
            "https://example.com/a_?name=value_#section_", "https://example.com/name~", "https://example.com/name~~",
            "https://example.com/name_~", "https://example.com/name~_", "https://example.com/name__~~_",
            "https://example.com/?name=value~", "https://example.com/#section~", "https://example.com/name-",
            "https://example.com/name/", "https://example.com/name%5F", "https://example.com/name%7E"];
        foreach (var url in urls)
            foreach (var punctuation in new[] { "", ".", ",", "!", "?", ":", ";", ")", "]", "\"" })
            {
                var raw = $"See {url}{punctuation} next";
                Assert.True(ChatWebUrls.TryReadBare(raw, 4, out var end, out var link), raw);
                Assert.Equal(url, raw[4..end]);
                Assert.True(link.Scheme is "https" or "http");
            }
    }
}
