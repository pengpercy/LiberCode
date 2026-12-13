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

    [Fact]
    public async Task MissingGitDirectoryIsNotAReleasedLock()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-disappeared-config-parent-");
        try
        {
            var parent = Path.Combine(folder.FullName, ".git");
            var path = Path.Combine(parent, "config.lock");
            var inspections = 0;
            var error = await Record.ExceptionAsync(async () =>
            {
                await using var guard = await GitWorkspaceService.TryAcquireComparisonConfigLockAsync(path,
                    CancellationToken.None, candidate =>
                    {
                        // The first real CreateNew failed because there is no .git.
                        // If mistaken for contention, a replacement directory can
                        // appear before inspection and look just like a freed lock.
                        inspections++;
                        Directory.CreateDirectory(parent);
                        return File.GetAttributes(candidate);
                    });
            });
            Assert.True(error is DirectoryNotFoundException && inspections == 0 && !File.Exists(path),
                $"Missing config parent must not be retried as a lock: inspections={inspections}, created={File.Exists(path)}");
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task PersistentWriterRemainsUntouchedWhenTheContentionBudgetExpires()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-busy-config-");
        try
        {
            var path = Path.Combine(folder.FullName, "config.lock");
            const string marker = "other writer";
            await File.WriteAllTextAsync(path, marker);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await using var guard = await GitWorkspaceService.TryAcquireComparisonConfigLockAsync(path, deadline.Token);
            Assert.Null(guard);
            Assert.Equal(marker, await File.ReadAllTextAsync(path));
        }
        finally { folder.Delete(recursive: true); }
    }
}
