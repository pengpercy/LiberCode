using System.Text;
using System.Runtime.InteropServices;
using LiberCode.Core.Preview;
using LiberCode.TestFixtures;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalArchivePreviewTests
{
    [Fact]
    public void BrowserGroupsDisplayAliasesWithoutRebindingExactMemberBytes()
    {
        var archive = LocalArchivePreview.Open("paths.tar", LocalTarFixture.NormalizedPaths());
        var folder = Assert.Single(LocalArchiveNavigation.ReadChildren(archive, ""));
        Assert.True(folder.IsDirectory);
        Assert.Equal("a", folder.Path);
        var members = LocalArchiveNavigation.ReadChildren(archive, folder.FolderKey!);
        Assert.Equal(new[] { "dot.txt", "hello.txt", "hello.txt" }, members.Select(row => row.Path));
        Assert.Equal(new[] { "./a/./dot.txt", "/a//hello.txt", "a/hello.txt" }, members.Select(row => row.Entry!.Path));
        for (var index = 0; index < members.Count; index++)
        {
            Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry(members[index].Entry!.Path, out var bytes));
            Assert.Equal(new[] { "dot hello", "nested hello", "plain hello" }[index], Encoding.UTF8.GetString(bytes.Span));
        }
    }

    [Fact]
    public void OnlyPreviewableTarMembersExposeBytesWithoutCopyingTheSnapshot()
    {
        var source = LocalTarFixture.Mixed();
        var archive = LocalArchivePreview.Open("mixed.tar", source);
        Assert.Equal(new[] { "before.txt", "large.txt", "empty.txt", "large-link.txt", "after.txt" },
            archive.Entries.Select(entry => entry.Path));
        Assert.Equal(new[] { 6, LocalTarFixture.Oversized, 0, LocalTarFixture.Oversized, 5 },
            archive.Entries.Select(entry => entry.Size));
        Assert.All(archive.Entries, entry =>
        {
            Assert.False(entry.Directory);
            Assert.Equal(DateTimeOffset.UnixEpoch, entry.Modified);
        });

        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry("before.txt", out var before));
        Assert.True(before.Span.SequenceEqual("before"u8));
        Assert.True(MemoryMarshal.TryGetArray(before, out var backing));
        Assert.Same(source, backing.Array);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry("after.txt", out var after));
        Assert.True(after.Span.SequenceEqual("after"u8));
        Assert.True(MemoryMarshal.TryGetArray(after, out backing));
        Assert.Same(source, backing.Array);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry("empty.txt", out var empty));
        Assert.True(empty.IsEmpty);
        Assert.Equal(LocalArchiveEntryResult.TooLarge, archive.ReadEntry("large.txt", out var large));
        Assert.True(large.IsEmpty);
        Assert.Equal(LocalArchiveEntryResult.TooLarge, archive.ReadEntry("large-link.txt", out var linked));
        Assert.True(linked.IsEmpty);
        Assert.Equal(LocalArchiveEntryResult.Unavailable, archive.ReadEntry("missing.txt", out var missing));
        Assert.True(missing.IsEmpty);
    }

    [Theory]
    [InlineData("backup.gz", true, "notes.txt", 3)]
    [InlineData("notes.gz", false, "notes", 2048)]
    public void PlainGzipOnlyBecomesTarWhenFirstHeaderChecksOut(string input, bool tar, string member, int size)
    {
        var archive = LocalArchivePreview.Open(input, tar ? LocalTarFixture.GzipTar() : LocalTarFixture.GzipNonTar());
        var entry = Assert.Single(archive.Entries);
        Assert.Equal(member, entry.Path);
        Assert.Equal(size, entry.Size);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry(member, out var body));
        Assert.Equal(size, body.Length);
        if (tar) Assert.True(body.Span.SequenceEqual("hi\n"u8));
        else Assert.True(body.Span[..257].IndexOfAnyExcept((byte)'a') == -1);
    }
}
