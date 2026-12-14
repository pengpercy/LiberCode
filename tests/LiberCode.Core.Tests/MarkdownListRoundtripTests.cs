using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownListRoundtripTests
{
    [Theory]
    [InlineData("- parent\n- ch|ild", "- parent\n  - ch|ild")]
    [InlineData("1. parent\n2. ch|ild", "1. parent\n   1. ch|ild")]
    [InlineData("10. parent\n11. ch|ild", "10. parent\n    1. ch|ild")]
    [InlineData("  08) parent\r\n  09) ch|ild", "  08) parent\r\n      1) ch|ild")]
    [InlineData("* parent\n* [x] 中文|内容", "* parent\n  * [x] 中文|内容")]
    [InlineData("+\tparent\r+\t🙂|text", "+\tparent\r    +\t🙂|text")]
    public void ActualMarkerAndCaretRoundtrip(string initial, string nested)
    {
        Assert.Equal(nested, Apply(initial, MarkdownOrderedListIndent.NestFirstChild));
        Assert.Equal(initial, Apply(nested, MarkdownOrderedListIndent.OutdentFirstChild));

        static string Apply(string withCaret, Func<string, int, MarkdownOrderedIndentEdit?> transform)
        {
            var text = withCaret.Replace("|", "");
            var edit = Assert.IsType<MarkdownOrderedIndentEdit>(transform(text, withCaret.IndexOf('|')));
            return (text[..edit.Start] + edit.Replacement + text[edit.End..]).Insert(edit.Caret, "|");
        }
    }

    [Theory]
    [InlineData("- parent\n  - child|\n- sibling")]
    [InlineData("- parent\n  - child|\n    - descendant")]
    [InlineData("1. parent\n   1. child|\n2. sibling")]
    [InlineData("1. parent\n   3. child|")]
    [InlineData("1. parent\n   1) child|")]
    [InlineData("1. parent\n  1. child|")]
    [InlineData("- parent\n- child|")]
    [InlineData("prose\n  - child|")]
    [InlineData("- parent\n  * child|")]
    [InlineData("- parent\n  -| child")]
    [InlineData("- parent\n  - a|\u0301")]
    [InlineData("- parent\n  - child\r|\n")]
    [InlineData("- parent\n  - - -|")]
    [InlineData("~~~md\n- parent\n  - child|\n~~~")]
    public void DoesNotOutdentUnrelatedOrAmbiguousText(string withCaret) =>
        Assert.Null(MarkdownOrderedListIndent.OutdentFirstChild(withCaret.Replace("|", ""), withCaret.IndexOf('|')));

    [Theory]
    [InlineData("- parent\n- child|\n- sibling")]
    [InlineData("- parent\n- child|\n  - descendant")]
    [InlineData("- parent\n+ child|")]
    [InlineData("- - -\n- child|")]
    [InlineData("* parent\n* * *|")]
    [InlineData("- parent\n- e|\u0301")]
    [InlineData("~~~md\n- parent\n- child|\n~~~")]
    public void DoesNotNestAmbiguousBullets(string withCaret) =>
        Assert.Null(MarkdownOrderedListIndent.NestFirstChild(withCaret.Replace("|", ""), withCaret.IndexOf('|')));
}
