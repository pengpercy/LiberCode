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
}
