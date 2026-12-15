using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Runtime.InteropServices;
using LiberCode.Core.Preview;
using LiberCode.TestFixtures;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalArchivePreviewTests
{
    [Theory]
    [InlineData(false, CompressionLevel.NoCompression)]
    [InlineData(false, CompressionLevel.Optimal)]
    [InlineData(true, CompressionLevel.Optimal)]
    public void ClassicBclZipKeepsOrdinaryInventoryAndAnOwnedSnapshot(bool streaming, CompressionLevel level)
    {
        const string member = "docs/checksum.txt";
        const uint crc = 0xCBF43926; // CRC-32/ISO-HDLC, standard "123456789" check vector.
        using var output = new MemoryStream();
        using Stream? streamingOutput = streaming ? new NonSeekableZipOutput(output) : null;
        using (var writer = new ZipArchive(streamingOutput ?? output, ZipArchiveMode.Create, leaveOpen: true))
        {
            // Put the nonempty checked member first so its local header is
            // directly observable without writing or handcrafting ZIP records.
            using (var body = writer.CreateEntry(member, level).Open())
                body.Write("123456789"u8);
            writer.CreateEntry("docs/", CompressionLevel.NoCompression);
            using (var body = writer.CreateEntry("about.txt", CompressionLevel.NoCompression).Open())
                body.Write("ordinary archive"u8);
        }

        var input = output.ToArray();
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(6, 2));
        Assert.Equal(streaming, (flags & 8) != 0); // real BCL classic descriptor versus a finalized local header.
        using (var standard = new ZipArchive(new MemoryStream(input, writable: false), ZipArchiveMode.Read))
            Assert.Equal(crc, standard.GetEntry(member)!.Crc32);

        var archive = LocalArchivePreview.Open("ordinary.zip", input);
        Assert.True(archive.IsZip);
        Assert.Equal(new[] { member, "docs/", "about.txt" }, archive.Entries.Select(entry => entry.Path));
        Assert.Equal(new[] { 9, 0, 16 }, archive.Entries.Select(entry => entry.Size));
        Assert.Equal(new[] { false, true, false }, archive.Entries.Select(entry => entry.Directory));
        // The only archive given to Open was the pristine standard BCL output.
        // Reuse the caller's disposable buffer only after Open has returned.
        Array.Clear(input);

        var folder = Assert.Single(LocalArchiveNavigation.ReadChildren(archive, "").Where(row => row.IsDirectory));
        Assert.Equal("docs", folder.Path);
        Assert.Equal(member, Assert.Single(LocalArchiveNavigation.ReadChildren(archive, folder.FolderKey!)).Entry!.Path);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry(member, out var checkedText));
        Assert.True(checkedText.Span.SequenceEqual("123456789"u8));
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry("about.txt", out var about));
        Assert.True(about.Span.SequenceEqual("ordinary archive"u8));
        Assert.Equal(LocalArchiveEntryResult.Unavailable, archive.ReadEntry("docs/", out var empty));
        Assert.True(empty.IsEmpty);
    }

    private sealed class NonSeekableZipOutput(Stream destination) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => destination.Flush();
        public override void Write(byte[] buffer, int offset, int count) => destination.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => destination.Write(buffer);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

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
