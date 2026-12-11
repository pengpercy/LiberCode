using System.Reflection;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownInlineEmphasisTests
{
    [Theory]
    [InlineData("word", 0, 4, "*word*", 1, 5)]
    [InlineData("a word here", 6, 2, "*word*", 3, 7)]
    [InlineData("a e\u0301 z", 3, 4, "*e\u0301*", 3, 5)]
    public void WrapsTheExactPlainSelectionWithoutSplittingGraphemes(string text, int start, int end,
        string replacement, int contentStart, int contentEnd)
    {
        var edit = Find(text, start, end);
        Assert.NotNull(edit);
        Assert.Equal(replacement, edit.GetType().GetProperty("Replacement")?.GetValue(edit));
        Assert.Equal(contentStart, edit.GetType().GetProperty("ContentStart")?.GetValue(edit));
        Assert.Equal(contentEnd, edit.GetType().GetProperty("ContentEnd")?.GetValue(edit));
    }

    [Theory]
    [InlineData("word", 2, 2)]
    [InlineData(" word", 0, 5)]
    [InlineData("one\ntwo", 0, 7)]
    [InlineData("`word`", 1, 5)]
    [InlineData("    word", 4, 8)]
    [InlineData("```\r\nword\r\n```", 5, 9)]
    [InlineData("~~~\nword", 4, 8)]
    [InlineData("> ```\n> word\n> ```", 8, 12)]
    public void LeavesLiteralOrInvalidSelectionsToTheNativeEditor(string text, int start, int end) =>
        Assert.Null(Find(text, start, end));

    private static object? Find(string text, int start, int end)
    {
        var type = typeof(LiberCode.Core.Composer.MarkdownCodeIndentation).Assembly
            .GetType("LiberCode.Core.Composer.MarkdownInlineEmphasis");
        Assert.NotNull(type);
        var method = type.GetMethod("WrapSelection", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);
        return method.Invoke(null, [text, start, end]);
    }
}
