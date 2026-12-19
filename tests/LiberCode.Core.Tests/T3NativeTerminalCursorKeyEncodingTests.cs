using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeTerminalCursorKeyEncodingTests
{
    [Theory]
    [InlineData('D', false, true, "\u001b[1;5D")]
    [InlineData('D', true, true, "\u001b[1;5D")]
    [InlineData('A', false, true, "\u001b[1;5A")]
    [InlineData('B', true, true, "\u001b[1;5B")]
    [InlineData('C', false, true, "\u001b[1;5C")]
    [InlineData('D', false, false, "\u001b[D")]
    [InlineData('A', true, false, "\u001bOA")]
    [InlineData('X', true, true, null)]
    public void CursorMappingInMemory(char direction, bool application, bool controlOnly, string? expected)
    {
        Assert.Equal(expected, TerminalCursorKeyEncoding.Encode(direction, application, controlOnly));
    }

    [Theory]
    [InlineData('D', false, "\u001bb")]
    [InlineData('D', true, "\u001bb")]
    [InlineData('C', false, "\u001bf")]
    [InlineData('C', true, "\u001bf")]
    [InlineData('A', false, "\u001b[A")]
    [InlineData('B', true, "\u001bOB")]
    [InlineData('X', true, null)]
    public void AltMovesByWordOnlyOnTheHorizontalAxis(char direction, bool application, string? expected)
    {
        Assert.Equal(expected, TerminalCursorKeyEncoding.Encode(direction, application, controlOnly: false, altOnly: true));
    }

    [Theory]
    [InlineData('D', false, "\u001bb", "\u001b[1;3D")]
    [InlineData('C', true, "\u0005", "\u001b[1;9C")]
    public void TheFrozenMacPromptChordsFollowTheActualAlternateScreen(char direction, bool commandOnly,
        string prompt, string app)
    {
        var buffer = new VtScreenBuffer();
        var encoder = typeof(VtScreenBuffer).GetMethod("EncodeMacHorizontalCursorKey");
        string? Send() => encoder is null
            // Before the product has a Mac-specific branch, Canvas calls this existing encoder.
            ? TerminalCursorKeyEncoding.Encode(direction, buffer.ApplicationCursorKeys, controlOnly: false, altOnly: !commandOnly)
            : (string?)encoder.Invoke(buffer, [direction, commandOnly]);
        var atPrompt = Send();
        buffer.FeedText("\u001b[?1049h");
        var inApplication = Send();
        buffer.FeedText("\u001b[?1049l");
        var backAtPrompt = Send();
        Assert.Equal(new[] { prompt, app, prompt }, new[] { atPrompt, inApplication, backAtPrompt });
    }

    [Theory]
    [InlineData('C', false, "\u001bf", "\u001b[1;3C")]
    [InlineData('D', true, "\u0001", "\u001b[1;9D")]
    public void TheOppositeMacChordWorksWithoutChangingUnmodifiedApplicationArrows(char direction, bool commandOnly,
        string prompt, string app)
    {
        var buffer = new VtScreenBuffer();
        var encoder = typeof(VtScreenBuffer).GetMethod("EncodeMacHorizontalCursorKey")!;
        string? Send() => (string?)encoder.Invoke(buffer, [direction, commandOnly]);
        buffer.FeedText("\u001b[?1h");
        Assert.Equal(prompt, Send());
        Assert.Equal($"\u001bO{direction}", TerminalCursorKeyEncoding.Encode(direction, buffer.ApplicationCursorKeys, false));
        buffer.FeedText("\u001b[?1049h");
        Assert.Equal(app, Send());
        Assert.Equal($"\u001b[1;5{direction}", TerminalCursorKeyEncoding.Encode(direction, buffer.ApplicationCursorKeys, true));
        Assert.Null(encoder.Invoke(buffer, ['A', commandOnly]));
        buffer.FeedText("\u001b[?1049l");
        Assert.Equal(prompt, Send());
    }
}
