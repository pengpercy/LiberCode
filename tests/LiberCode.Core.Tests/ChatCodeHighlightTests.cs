using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ChatCodeHighlightTests
{
    [Theory]
    [InlineData("cs", "var count = 42;", "var", ChatCodeTone.Keyword)]
    [InlineData("csharp", "string text = @\"raw\"\"value\";", "@\"raw\"\"value\"", ChatCodeTone.String)]
    [InlineData("python", "text = \"\"\"first\nsecond\"\"\"\nprint(text)", "\"\"\"first\nsecond\"\"\"", ChatCodeTone.String)]
    [InlineData("typescript", "/* a\nb */\nconst n = 42", "/* a\nb */", ChatCodeTone.Comment)]
    [InlineData("go", "func greet() {}", "greet", ChatCodeTone.Name)]
    [InlineData("rust", "let size: usize = 4;", "usize", ChatCodeTone.Type)]
    [InlineData("bash", "printf \"%s\" $NAME\nprintf hi", "$NAME", ChatCodeTone.Name)]
    [InlineData("sql", "SELECT 'can''t' -- note", "'can''t'", ChatCodeTone.String)]
    [InlineData("json", "{\"name\":\"Ada\",\"age\":-37}", "\"name\"", ChatCodeTone.Name)]
    [InlineData("yaml", "name: Ada\ncount: 37", "name", ChatCodeTone.Name)]
    [InlineData("html", "<a class=\"test\">text</a>", "class", ChatCodeTone.Name)]
    [InlineData("diff", "+++ file\n+added\n-removed", "-removed", ChatCodeTone.Removed)]
    public void RecognizesSyntaxWithoutChangingOriginalOffsets(string language, string code, string expected, ChatCodeTone tone)
    {
        var spans = ChatCodeHighlight.Tokenize(language, code);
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
            Assert.Empty(ChatCodeHighlight.Tokenize(language, "SELECT a;\nconst value = 12"));
        var veryLongCode = string.Concat(Enumerable.Repeat("const value = 123; // comment\n", 10_000));
        var tokens = ChatCodeHighlight.Tokenize("javascript", veryLongCode);
        Assert.Equal(ChatCodeHighlight.MaxStyledSpans, tokens.Count);
        Assert.True(tokens[^1].Start + tokens[^1].Length < veryLongCode.Length);
    }
}
