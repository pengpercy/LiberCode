using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalFileTreeBoundedListingTests
{
    [Fact]
    public void BoundedDirectoryReadPublishesOnlyCompleteSortedSnapshots()
    {
        var checkout = Directory.CreateTempSubdirectory("lc-file-tree-bounded-");
        try
        {
            var root = checkout.FullName;
            var folder = checkout.CreateSubdirectory("src").FullName;
            Directory.CreateDirectory(Path.Combine(folder, ".git"));
            var empty = LocalFileTreeListing.ReadDirectory(root, folder, CancellationToken.None, 1);
            Assert.Empty(empty);

            File.WriteAllText(Path.Combine(folder, "b.txt"), "b");
            File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
            // With .git filtered out, the two visible entries still require
            // three raw directory entries. No truncated success is returned.
            Assert.Throws<InvalidDataException>(() =>
                LocalFileTreeListing.ReadDirectory(root, folder, CancellationToken.None, 2));
            var loaded = LocalFileTreeListing.ReadDirectory(root, folder, CancellationToken.None, 3);
            Assert.Equal<string>(["a.txt", "b.txt"], loaded.Select(entry => entry.Name));
            Assert.Equal<string>([Path.Combine("src", "a.txt"), Path.Combine("src", "b.txt")],
                loaded.Select(entry => entry.RelativePath));

            File.Delete(Path.Combine(folder, "a.txt"));
            Assert.Empty(empty);
            Assert.Equal<string>(["a.txt", "b.txt"], loaded.Select(entry => entry.Name));
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() =>
                LocalFileTreeListing.ReadDirectory(root, folder, canceled.Token, 3));
        }
        finally { checkout.Delete(recursive: true); }
    }
}
