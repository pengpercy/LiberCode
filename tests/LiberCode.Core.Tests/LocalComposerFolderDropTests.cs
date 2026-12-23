using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalComposerFolderDropTests
{
    [Fact]
    public void ExplicitOrdinaryDirectoryRoundTripsCjkSpacesAndLiteralPercent()
    {
        if (!OperatingSystem.IsLinux()) return;
        var fixture = Directory.CreateTempSubdirectory("lc-folder-link-");
        try
        {
            var root = fixture.CreateSubdirectory("repo");
            var leaf = root.CreateSubdirectory("资料 (研发) [v1]%2F");
            File.WriteAllText(Path.Combine(leaf.FullName, "sentinel"), "not attached or enumerated");
            var link = LocalComposerFolderDrop.TryReadLink(root.FullName, leaf.FullName);
            Assert.Equal("[资料 (研发) &#91;v1&#93;%2F](" + root.FullName +
                "/%E8%B5%84%E6%96%99%20%28%E7%A0%94%E5%8F%91%29%20%5Bv1%5D%252F)", link);
            Assert.True(TranscriptMarkdown.TryReadInlineLink(link!, 0, out var parsed));
            Assert.Equal(link!.Length, parsed.End);
            Assert.Equal(new MarkdownFilePosition(leaf.FullName), MarkdownFileLinks.Parse(parsed.Destination));
        }
        finally { fixture.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("outside")]
    [InlineData("root")]
    [InlineData("missing")]
    [InlineData("regular-file")]
    [InlineData("symlink-leaf")]
    [InlineData("symlink-component")]
    [InlineData("noncanonical")]
    [InlineData("managed-component")]
    [InlineData("git-component")]
    [InlineData("line-position")]
    [InlineData("network")]
    public void RefusesNonOrdinaryOrUnownedDirectory(string shape)
    {
        if (!OperatingSystem.IsLinux()) return;
        var fixture = Directory.CreateTempSubdirectory("lc-folder-refuse-");
        try
        {
            var root = fixture.CreateSubdirectory("repo");
            var leaf = root.CreateSubdirectory("folder");
            var outside = fixture.CreateSubdirectory("outside");
            var path = shape switch
            {
                "outside" => outside.FullName,
                "root" => root.FullName,
                "missing" => Path.Combine(root.FullName, "missing"),
                "regular-file" => Path.Combine(root.FullName, "regular"),
                "symlink-leaf" => Path.Combine(root.FullName, "alias"),
                "symlink-component" => Path.Combine(root.FullName, "alias", "nested"),
                "noncanonical" => root.FullName + "/folder/../folder",
                "managed-component" => root.CreateSubdirectory(".libercode").CreateSubdirectory("folder").FullName,
                "git-component" => root.CreateSubdirectory(".git").FullName,
                "line-position" => root.CreateSubdirectory("folder:12").FullName,
                "network" => "//host/share/folder",
                _ => throw new InvalidOperationException()
            };
            if (shape == "regular-file") File.WriteAllText(path, "ordinary file");
            if (shape == "symlink-leaf") Directory.CreateSymbolicLink(path, leaf.FullName);
            if (shape == "symlink-component")
            {
                leaf.CreateSubdirectory("nested");
                Directory.CreateSymbolicLink(Path.Combine(root.FullName, "alias"), leaf.FullName);
            }
            Assert.Null(LocalComposerFolderDrop.TryReadLink(root.FullName, path));
        }
        finally { fixture.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("\u202e")]
    [InlineData("\u2066")]
    [InlineData("\U000E0061")]
    [InlineData("\uFFFD")]
    [InlineData("\u2028")]
    public void RefusesInvisibleOrMalformedFolderSpelling(string suffix)
    {
        if (!OperatingSystem.IsLinux()) return;
        var fixture = Directory.CreateTempSubdirectory("lc-folder-invisible-");
        try
        {
            var sibling = fixture.CreateSubdirectory("ordinary");
            Assert.NotNull(LocalComposerFolderDrop.TryReadLink(fixture.FullName, sibling.FullName));
            var leaf = fixture.CreateSubdirectory("folder" + suffix);
            Assert.True(Directory.Exists(leaf.FullName));
            Assert.Null(LocalComposerFolderDrop.TryReadLink(fixture.FullName, leaf.FullName));
        }
        finally { fixture.Delete(recursive: true); }
    }

    [Fact]
    public void MalformedUtf16CannotBecomeAPath()
    {
        if (!OperatingSystem.IsLinux()) return;
        var fixture = Directory.CreateTempSubdirectory("lc-folder-malformed-");
        try { Assert.Null(LocalComposerFolderDrop.TryReadLink(fixture.FullName, fixture.FullName + "/folder" + (char)0xd800)); }
        finally { fixture.Delete(recursive: true); }
    }

    [Fact]
    public void CancellationWinsBeforeAnyMetadata()
    {
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => LocalComposerFolderDrop.TryReadLink("/missing", "/missing/folder", cancellation.Token));
    }
}
