using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3HighlightedOriginalTextTests
{
    // TurnWorkLogView's expanded-command inlines consume these token strings unchanged.
    [Theory]
    [InlineData("git status\ngit diff")]
    [InlineData("\tgit status\r\ngit diff\r\n\r\n")]
    [InlineData("git diff -- '🧪中.txt'\n\n git status\n")]
    public void ExpandedCommandHighlightPreservesTheOriginalText(string source)
    {
        var tokens = ShellCommandHighlight.Tokenize(source);
        Assert.Equal(["git", "git"], tokens
            .Where(token => token.Kind == ShellCommandTokenKind.Command)
            .Select(token => token.Text)
            .ToArray());
        Assert.Contains(tokens, token => token.Kind == ShellCommandTokenKind.Plain);
        Assert.Equal(source, string.Concat(tokens.Select(token => token.Text)));

        var offset = 0;
        foreach (var token in tokens)
        {
            Assert.True(token.Text.Length > 0);
            Assert.Equal(token.Text, source.Substring(offset, token.Text.Length));
            offset += token.Text.Length;
            if (offset < source.Length)
                Assert.False(char.IsLowSurrogate(source[offset]) && char.IsHighSurrogate(source[offset - 1]));
        }
        Assert.Equal(source.Length, offset);
    }

}
