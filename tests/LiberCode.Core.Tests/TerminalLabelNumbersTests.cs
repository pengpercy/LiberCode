using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalLabelNumbersTests
{
    [Fact]
    public void SkipsTakenSlotsAndReusesTheFirstFreeVisibleNumber()
    {
        Assert.Equal(4, TerminalLabelNumbers.NextAvailable([1, 2, 3]));
        Assert.Equal(2, TerminalLabelNumbers.NextAvailable([1, 3]));
        Assert.Equal(1, TerminalLabelNumbers.NextAvailable([2, 3]));
        Assert.Equal(1, TerminalLabelNumbers.NextAvailable([]));
    }
}
