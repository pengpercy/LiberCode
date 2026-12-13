using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorktreeComparisonConfigLockTests
{
    [Fact]
    public async Task AcquiresFreshLockWhenPreviousWriterReleasesBeforeClassification()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-worktree-config-lock-");
        try
        {
            var path = Path.Combine(folder.FullName, "config.lock");
            const string foreignLock = "the existing writer still owns this";
            await File.WriteAllTextAsync(path, foreignLock);
            var inspections = 0;
            var guard = await Record.ExceptionAsync(async () =>
            {
                await using var fresh = await GitWorkspaceService.TryAcquireComparisonConfigLockAsync(path,
                    CancellationToken.None, candidate =>
                    {
                        Assert.Equal(path, candidate);
                        Assert.Equal(foreignLock, File.ReadAllText(candidate));
                        inspections++;
                        // The simulated ordinary writer releases its own lock between
                        // exclusive creation failing and the ordinary attribute lookup.
                        File.Delete(candidate);
                        return File.GetAttributes(candidate);
                    });
                Assert.NotNull(fresh);
                Assert.Equal(0, fresh.Length);
            });
            Assert.True(guard is null && inspections == 1,
                $"Released comparison lock was not reacquired: {guard?.GetType().Name}, inspections={inspections}");
            Assert.True(File.Exists(path), "exclusively acquired the replacement lock rather than overwriting config");
        }
        finally { folder.Delete(recursive: true); }
    }
}
