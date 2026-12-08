using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3GitActionsDisplayBoundaryTests
{
    [Fact]
    public void SuggestedNameSkipsBothOccupiedLabelsWithoutCreatingOrCheckingOutAnything()
    {
        var existing = new[] { "main", "feature/fix-toast-copy", "feature/fix-toast-copy-2" };
        Assert.Equal("feature/fix-toast-copy-3",
            GitNamingPolicy.ResolveAutoFeatureBranchName(existing, "fix toast copy"));
    }
}
