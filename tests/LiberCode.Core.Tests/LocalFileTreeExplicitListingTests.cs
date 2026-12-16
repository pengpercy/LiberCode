using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalFileTreeExplicitListingTests
{
    [Fact]
    public void ExplicitListingDistinguishesFilteredEmptyFromMissingAndRefreshDoesNotAdmitAnUnloadedFolder()
    {
        var folder = Directory.CreateTempSubdirectory("lc-file-tree-listing-");
        try
        {
            var root = folder.CreateSubdirectory("checkout").FullName;
            var src = Path.Combine(root, "src");
            var cached = Path.Combine(root, "cached");
            var outside = Path.Combine(folder.FullName, "temporarily-away");
            Directory.CreateDirectory(Path.Combine(src, ".git"));
            Directory.CreateDirectory(cached);
            var token = CancellationToken.None;

            // A complete but filtered, genuinely empty listing is successful.
            Assert.Empty(LocalFileTreeListing.ReadDirectory(root, src, token));
            Directory.Move(src, outside);
            Assert.ThrowsAny<IOException>(() => { _ = LocalFileTreeListing.ReadDirectory(root, src, token); });

            File.WriteAllText(Path.Combine(outside, "b.txt"), "b");
            File.WriteAllText(Path.Combine(outside, "a.txt"), "a");
            Directory.Move(outside, src);
            // A passive root refresh knows src exists again, but only reads
            // already admitted folders. A successful empty cache is retained.
            var passive = LocalFileTreeListing.Read(root, new HashSet<string>(StringComparer.Ordinal) { "cached" }, token);
            Assert.Equal<string>(["cached", "src"], passive[""].Select(entry => entry.Name));
            Assert.Empty(passive["cached"]);
            Assert.False(passive.ContainsKey("src"));

            var retried = LocalFileTreeListing.ReadDirectory(root, src, token);
            Assert.Equal<string>(["a.txt", "b.txt"], retried.Select(entry => entry.Name));
            Assert.Equal<string>([Path.Combine("src", "a.txt"), Path.Combine("src", "b.txt")],
                retried.Select(entry => entry.RelativePath));
            Assert.All(retried, entry =>
            {
                Assert.False(entry.IsDirectory);
                Assert.Equal(Path.Combine(src, entry.Name), entry.FullPath);
            });
        }
        finally { folder.Delete(recursive: true); }
    }
}
