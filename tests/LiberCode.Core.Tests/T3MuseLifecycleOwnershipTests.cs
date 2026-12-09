using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3MuseLifecycleOwnershipTests
{
    [Fact]
    public void StaleTeardownCannotReleaseReacquiredSyntheticOwnership()
    {
        var owners = new MuseTurnOwners();
        var finished = Assert.IsType<MuseTurnOwners.Ticket>(owners.TryAcquire("owner", "old"));
        Assert.True(finished.TryReserveReplacement("replacement"));
        Assert.Null(owners.TryAcquire("unrelated", "replacement"));

        finished.Dispose();
        using var current = Assert.IsType<MuseTurnOwners.Ticket>(owners.TryAcquire("owner", "replacement"));
        using var previousId = Assert.IsType<MuseTurnOwners.Ticket>(owners.TryAcquire("other-owner", "old"));

        finished.Dispose();
        Assert.Null(owners.TryAcquire("owner", "different-id"));
        Assert.Null(owners.TryAcquire("unrelated", "old"));
        Assert.Null(owners.TryAcquire("unrelated", "replacement"));
        Assert.False(finished.TryReserveReplacement("unreserved"));
    }
}
