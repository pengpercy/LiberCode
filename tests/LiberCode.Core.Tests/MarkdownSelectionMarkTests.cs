using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownSelectionMarkTests
{
    // composer-rich-text-doc.test.ts:713. Compare the marked ranges read from
    // the edited sentence and the independently authored Markdown sentence.
    [Theory]
    [InlineData('`', "say `hello` now")]
    [InlineData('*', "say *hello* now")]
    public void ReadsTheSameMarkAsDirectlyTypedMarkdown(char marker, string typed)
    {
        const string source = "say hello now";
        var edit = MarkdownInlineEmphasis.WrapTypedSelection(source, 4, 9, marker);
        Assert.NotNull(edit);
        var value = source[..edit.Start] + edit.Replacement + source[edit.End..];
        Assert.Equal(typed, value);
        Assert.Equal("hello", value[edit.ContentStart..edit.ContentEnd]);
        var mark = MarkdownInlineEmphasis.ReadMark(value, edit.Start);
        Assert.NotNull(mark);
        Assert.Equal((marker, "hello", 11), mark.Value);
        Assert.Equal(MarkdownInlineEmphasis.ReadMark(typed, 4), mark);
        Assert.Equal("say hello now", value[..edit.Start] + mark.Value.Content + value[mark.Value.End..]);
    }

    [Theory]
    [InlineData("try x * y", 9, 4, "`x * y`")]
    [InlineData("a e\u0301 z", 3, 4, "`e\u0301`")]
    [InlineData("测试 漢字", 3, 5, "`漢字`")]
    [InlineData("[a.cs](src/a.cs) hello", 17, 22, "`hello`")]
    public void PreservesTheGraphemesAndNearbySource(string text, int anchor, int active, string expected)
    {
        var edit = MarkdownInlineEmphasis.WrapTypedSelection(text, anchor, active, '`');
        Assert.NotNull(edit);
        Assert.Equal(expected, edit.Replacement);
        Assert.Equal(text[edit.Start..edit.End], edit.Replacement[1..^1]);
    }

    [Theory]
    [InlineData("hello", 3, 3)]
    [InlineData("hello", 0, 6)]
    [InlineData("one\r\ntwo", 1, 6)]
    [InlineData("hello there", 0, 6)]
    [InlineData("```ts\nhello\n```", 6, 11)]
    [InlineData("~~~\r\nhello", 5, 10)]
    [InlineData("    hello", 4, 9)]
    [InlineData("`hello`", 1, 6)]
    [InlineData("`hi` there", 0, 4)]
    [InlineData("hello`", 0, 5)]
    [InlineData("\\hello", 1, 6)]
    [InlineData("[a.cs](src/a.cs) ", 7, 10)]
    [InlineData("see @\"my dir/a.cs\" ", 9, 12)]
    public void DoesNotTakeOverLiteralOrAmbiguousInput(string text, int start, int end) =>
        Assert.Null(MarkdownInlineEmphasis.WrapTypedSelection(text, start, end, '`'));

    [Fact]
    public void DelimiterAndSizeMustFitTheTypedEdit()
    {
        Assert.Null(MarkdownInlineEmphasis.WrapTypedSelection("hello", 0, 5, '_'));
        var text = new string('x', ComposerSubmissionValidator.ProviderTurnLimit - 2);
        Assert.NotNull(MarkdownInlineEmphasis.WrapTypedSelection(text, 0, 5, '`'));
        Assert.Null(MarkdownInlineEmphasis.WrapTypedSelection(text + "x", 0, 5, '`'));
    }
}
