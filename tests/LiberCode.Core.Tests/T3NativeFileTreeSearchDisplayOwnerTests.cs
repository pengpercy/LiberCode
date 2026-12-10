using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeFileTreeSearchDisplayOwnerTests
{
    [Fact]
    public void ClearingOrReenteringTheSameQueryDoesNotReviveAnOlderResult()
    {
        var owner = new FileTreeSearchDisplayOwner();
        var firstQuery = owner.Advance();
        Assert.True(owner.IsCurrent(firstQuery));

        // Clearing also advances the display, even though it does not start a search.
        var cleared = owner.Advance();
        Assert.False(owner.IsCurrent(firstQuery));
        Assert.True(owner.IsCurrent(cleared));

        var sameQueryAgain = owner.Advance();
        Assert.False(owner.IsCurrent(firstQuery));
        Assert.False(owner.IsCurrent(cleared));
        Assert.True(owner.IsCurrent(sameQueryAgain));
    }
}
