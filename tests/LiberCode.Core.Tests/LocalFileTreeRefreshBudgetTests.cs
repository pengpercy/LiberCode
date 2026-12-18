using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalFileTreeRefreshBudgetTests
{
    [Fact]
    public void RefreshKeepsTheLoadedChildLimitWithoutChangingRootOrUnloadedScopes()
    {
        var fixture = Directory.CreateTempSubdirectory("lc-file-tree-refresh-limit-");
        try
        {
            var root = fixture.CreateSubdirectory("checkout");
            var loaded = root.CreateSubdirectory("loaded");
            var empty = root.CreateSubdirectory("empty");
            Directory.CreateDirectory(Path.Combine(loaded.FullName, ".git")); // Filtered but counts toward the raw limit.
            for (int i = 0; i < LocalFileTreeListing.MaximumDirectoryEntries - 1; i++)
                using (File.Create(Path.Combine(loaded.FullName, $"kept-{i:D4}.txt"))) { }

            var known = new HashSet<string>(StringComparer.Ordinal) { "loaded", "empty" };
            var token = CancellationToken.None;
            var edge = LocalFileTreeListing.ReadForRefresh(root.FullName, known, token);
            Assert.False(edge.HasOverBudgetLoadedDirectory);
            Assert.Equal(4096, LocalFileTreeListing.MaximumDirectoryEntries);
            Assert.Equal(4095, edge.Listings["loaded"].Count);
            Assert.Empty(edge.Listings["empty"]);
            Assert.Equal<string>(["empty", "loaded"], edge.Listings[""].Select(entry => entry.Name));

            var extra = Path.Combine(loaded.FullName, "overflow.txt");
            using (File.Create(extra)) { }
            var over = LocalFileTreeListing.ReadForRefresh(root.FullName, known, token);
            Assert.True(over.HasOverBudgetLoadedDirectory);
            Assert.Empty(over.Listings);

            var notLoaded = LocalFileTreeListing.ReadForRefresh(root.FullName, new HashSet<string> { "empty" }, token);
            Assert.False(notLoaded.HasOverBudgetLoadedDirectory);
            Assert.False(notLoaded.Listings.ContainsKey("loaded"));
            Assert.Empty(notLoaded.Listings["empty"]);
            var sameDirectoryAsRoot = LocalFileTreeListing.ReadForRefresh(loaded.FullName, new HashSet<string>(), token);
            Assert.False(sameDirectoryAsRoot.HasOverBudgetLoadedDirectory);
            Assert.Equal(4096, sameDirectoryAsRoot.Listings[""].Count);

            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() =>
                LocalFileTreeListing.ReadForRefresh(root.FullName, known, canceled.Token));

            File.Delete(extra);
            var recovered = LocalFileTreeListing.ReadForRefresh(root.FullName, known, token);
            Assert.False(recovered.HasOverBudgetLoadedDirectory);
            Assert.Equal(4095, recovered.Listings["loaded"].Count);

            Directory.Move(loaded.FullName, Path.Combine(fixture.FullName, "moved-outside"));
            var removed = LocalFileTreeListing.ReadForRefresh(root.FullName, known, token);
            Assert.False(removed.HasOverBudgetLoadedDirectory);
            Assert.False(removed.Listings.ContainsKey("loaded"));
            Assert.Empty(removed.Listings["empty"]);
        }
        finally { fixture.Delete(recursive: true); }
    }
}
