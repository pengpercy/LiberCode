using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeCheckoutPathPresentationTests
{
    [Fact]
    public void ClearsOnlyConfirmedMissingLocalBranchPathWithoutChangingItsMetadata()
    {
        var parent = Path.GetFullPath("checkout-presentation-fixture");
        var missing = new GitWorktreeEntry(Path.Combine(parent, "missing"), "feature", "saved-head");
        var existing = new GitWorktreeEntry(Path.Combine(parent, "present"), "active", "present-head");
        var unknown = new GitWorktreeEntry(Path.Combine(parent, "unknown"), "unknown", "unknown-head");
        var detached = new GitWorktreeEntry(Path.Combine(parent, "detached"), null, "detached-head");
        var source = new[] { missing, existing, unknown, detached };
        FileAttributes Attributes(string path) => path == missing.Path || path == detached.Path
            ? throw new FileNotFoundException()
            : path == unknown.Path ? throw new UnauthorizedAccessException() : FileAttributes.Directory;

        var projected = ProjectCheckoutPresentation.ForSettings(source, false, _ => true, Attributes);
        Assert.Equal(missing with { Path = "" }, projected[0]);
        Assert.Equal(missing, source[0]);
        Assert.Equal(source.Skip(1), projected.Skip(1));

        Assert.Same(source, ProjectCheckoutPresentation.ForSettings(source, true,
            _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException()));
        Assert.Equal(source.AsEnumerable(), ProjectCheckoutPresentation.ForSettings(source, false,
            _ => false, _ => throw new InvalidOperationException()));
        Assert.Equal(missing, Assert.Single(ProjectCheckoutPresentation.ForSettings([missing], false,
            _ => true, path => path == parent ? throw new DirectoryNotFoundException() : Attributes(path))));
        Assert.Equal(missing, Assert.Single(ProjectCheckoutPresentation.ForSettings([missing], false,
            _ => true, path => path == parent ? FileAttributes.Directory | FileAttributes.ReparsePoint : Attributes(path))));
    }
}
