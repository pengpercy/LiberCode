using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TypeScriptHighlightDocumentTests
{
    [Fact]
    public void FrozenSevenTypeScriptRevisionsMatchFullSpansAndReuseOnlyAnUnchangedCompletedLine()
    {
        var revisions = new[]
        {
            "/* open\ncomment\n",
            "/* open\ncomment\n*/\nconst x = 1;",
            "const edited = 2;\nconst x = 1;",
            "const edited = 2;\nconst x = 10;",
            "const edited = 2;\n",
            "",
            "\n\n\nconst fresh = true;",
        };
        var document = new MarkdownCodeHighlight.TypeScriptDocument();
        var firstLineEnd = revisions[3].IndexOf('\n') + 1;
        for (var i = 0; i < revisions.Length; ++i)
        {
            var text = revisions[i];
            var current = document.Update(text);
            Assert.Equal<MarkdownCodeSpan>(MarkdownCodeHighlight.Tokenize("typescript", text), current);
            var work = document.LastWork;
            if (i == 3)
            {
                Assert.Equal(firstLineEnd, work.ReusedCharacters);
                Assert.Equal(text.Length - firstLineEnd, work.ScannedCharacters);
                Assert.Contains(current, span => span.Tone == MarkdownCodeTone.Number &&
                    text.Substring(span.Start, span.Length) == "10");
            }
            else if (i != 4)
            {
                Assert.Equal(0, work.ReusedCharacters);
                Assert.Equal(text.Length, work.ScannedCharacters);
            }
        }
    }

    [Fact]
    public void OpenTemplateCannotSeedAnInteriorCheckpointAndUtf16OffsetsStayAbsolute()
    {
        const string initial = "const title = `☀\U0001F680\npartial\n";
        const string close = initial + "complete`;\r\nconst total = 20;";
        const string append = close + "\r\nconst next = 30;";
        var document = new MarkdownCodeHighlight.TypeScriptDocument();
        Assert.Equal<MarkdownCodeSpan>(MarkdownCodeHighlight.Tokenize("typescript", initial), document.Update(initial));
        var closed = document.Update(close);
        Assert.Equal<MarkdownCodeSpan>(MarkdownCodeHighlight.Tokenize("typescript", close), closed);
        Assert.Equal(0, document.LastWork.ReusedCharacters);
        Assert.Equal(close.Length, document.LastWork.ScannedCharacters);

        var appended = document.Update(append);
        var neutralLineEnd = close.LastIndexOf('\n') + 1;
        Assert.Equal<MarkdownCodeSpan>(MarkdownCodeHighlight.Tokenize("typescript", append), appended);
        Assert.Equal(neutralLineEnd, document.LastWork.ReusedCharacters);
        Assert.Equal(append.Length - neutralLineEnd, document.LastWork.ScannedCharacters);
        Assert.Contains(appended, span => span.Tone == MarkdownCodeTone.Number &&
            span.Start == append.LastIndexOf("30", StringComparison.Ordinal) && span.Length == 2);
    }
}
