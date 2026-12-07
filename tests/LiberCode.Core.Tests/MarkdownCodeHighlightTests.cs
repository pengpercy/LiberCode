using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownCodeHighlightTests
{
    [Theory]
    [InlineData("cs", "var count = 42;", "var", MarkdownCodeTone.Keyword)]
    [InlineData("csharp", "string text = @\"raw\"\"value\";", "@\"raw\"\"value\"", MarkdownCodeTone.String)]
    [InlineData("python", "text = \"\"\"first\nsecond\"\"\"\nprint(text)", "\"\"\"first\nsecond\"\"\"", MarkdownCodeTone.String)]
    [InlineData("typescript", "/* a\nb */\nconst n = 42", "/* a\nb */", MarkdownCodeTone.Comment)]
    [InlineData("go", "func greet() {}", "greet", MarkdownCodeTone.Name)]
    [InlineData("rust", "let size: usize = 4;", "usize", MarkdownCodeTone.Type)]
    [InlineData("bash", "printf \"%s\" $NAME\nprintf hi", "$NAME", MarkdownCodeTone.Name)]
    [InlineData("sql", "SELECT 'can''t' -- note", "'can''t'", MarkdownCodeTone.String)]
    [InlineData("json", "{\"name\":\"Ada\",\"age\":-37}", "\"name\"", MarkdownCodeTone.Name)]
    [InlineData("yaml", "name: Ada\ncount: 37", "name", MarkdownCodeTone.Name)]
    [InlineData("html", "<a class=\"test\">text</a>", "class", MarkdownCodeTone.Name)]
    [InlineData("diff", "+++ file\n+added\n-removed", "-removed", MarkdownCodeTone.Removed)]
    public void RecognizesSyntaxWithoutChangingOriginalOffsets(string language, string code, string expected, MarkdownCodeTone tone)
    {
        var spans = MarkdownCodeHighlight.Tokenize(language, code);
        Assert.Contains(spans, span => span.Tone == tone && code.Substring(span.Start, span.Length) == expected);
        var last = 0;
        foreach (var span in spans)
        {
            Assert.InRange(span.Start, last, code.Length - 1);
            last = span.Start + span.Length;
            Assert.InRange(last, span.Start + 1, code.Length);
        }
    }

    [Fact]
    public void PlainAndUnrecognizedLanguagesStayPlainAndLargeDocumentsAreBounded()
    {
        foreach (var language in new[] { "", "unknown-lang", "text", "plaintext" })
            Assert.Empty(MarkdownCodeHighlight.Tokenize(language, "SELECT a;\nconst value = 12"));
        var veryLongCode = string.Concat(Enumerable.Repeat("const value = 123; // comment\n", 10_000));
        var tokens = MarkdownCodeHighlight.Tokenize("javascript", veryLongCode);
        Assert.Equal(MarkdownCodeHighlight.MaxStyledSpans, tokens.Count);
        Assert.True(tokens[^1].Start + tokens[^1].Length < veryLongCode.Length);
    }
}
