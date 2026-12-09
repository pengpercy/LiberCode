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
}
