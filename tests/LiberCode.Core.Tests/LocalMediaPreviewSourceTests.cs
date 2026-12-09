using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalMediaPreviewSourceTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("libercode-media-source-");
    private static readonly byte[] RasterPngHeader =
        Convert.FromHexString("89504E470D0A1A0A0000000D49484452000000010000000108060000001F15C489");

    [Fact]
    public async Task ReturnsSnapshotOnlyForAllowedReadableRasterWithMatchingSignature()
    {
        var allowed = _temp.CreateSubdirectory("allowed");
        var external = _temp.CreateSubdirectory("external");
        var valid = await WriteAsync(allowed, "valid.PNG", RasterPngHeader);
        var wrongType = await WriteAsync(allowed, "renamed.jpg", RasterPngHeader);
        var html = await WriteAsync(allowed, "text.png", "This is not image data"u8.ToArray());
        var empty = await WriteAsync(allowed, "empty.png", []);
        var unapproved = await WriteAsync(external, "valid.png", RasterPngHeader);
        var oversized = Path.Combine(allowed.FullName, "oversized.png");
        using (var file = File.Create(oversized)) file.SetLength(LocalMediaPreviewPolicy.MaxBytes + 1);

        var accepted = await LocalMediaPreviewSource.ReadAsync(valid, [allowed.FullName]);
        Assert.Equal(LocalMediaPreviewError.None, accepted.Error);
        Assert.Equal(RasterPngHeader, accepted.Bytes);
        await Reject(Path.Combine(allowed.FullName, "absent.png"), LocalMediaPreviewError.Missing);
        await Reject(wrongType, LocalMediaPreviewError.TypeMismatch);
        await Reject(html, LocalMediaPreviewError.UnsupportedType);
        await Reject(empty, LocalMediaPreviewError.Empty);
        await Reject(oversized, LocalMediaPreviewError.TooLarge);
        await Reject(unapproved, LocalMediaPreviewError.Disallowed);
        await Reject(Path.Combine(allowed.FullName, "unsupported.bmp"), LocalMediaPreviewError.UnsupportedType);
        await Reject("relative.png", LocalMediaPreviewError.Disallowed);
        await Reject(@"\not-a-servershareimage.png", LocalMediaPreviewError.Disallowed);
        Assert.Equal(LocalMediaPreviewError.Disallowed, (await LocalMediaPreviewSource.ReadAsync(valid, [])).Error);

        using (File.Open(valid, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await Reject(valid, LocalMediaPreviewError.Unreadable);

        async Task Reject(string path, LocalMediaPreviewError error)
        {
            var result = await LocalMediaPreviewSource.ReadAsync(path, [allowed.FullName]);
            Assert.Equal(error, result.Error);
            Assert.Null(result.Bytes);
        }
    }

    [Fact]
    public async Task RejectsLinkedFilesAndDirectoriesBeforeOpeningTheirTargets()
    {
        if (OperatingSystem.IsWindows()) return; // Creating links requires additional privileges on Windows.
        var allowed = _temp.CreateSubdirectory("allowed");
        var outside = _temp.CreateSubdirectory("outside");
        var sample = await WriteAsync(outside, "sample.png", RasterPngHeader);
        var link = Path.Combine(allowed.FullName, "linked.png");
        File.CreateSymbolicLink(link, sample);
        var folderLink = Path.Combine(allowed.FullName, "linked-folder");
        Directory.CreateSymbolicLink(folderLink, outside.FullName);
        foreach (var path in new[] { link, Path.Combine(folderLink, "sample.png") })
        {
            var preview = await LocalMediaPreviewSource.ReadAsync(path, [allowed.FullName]);
            Assert.Equal(LocalMediaPreviewError.Disallowed, preview.Error);
            Assert.Null(preview.Bytes);
        }
    }

    [Fact]
    public async Task LocalAccessDeniedIsDistinctFromMissingAndBlockedScope()
    {
        if (OperatingSystem.IsWindows()) return; // The fixture uses a POSIX local permission.
        var allowed = _temp.CreateSubdirectory("permission-scope");
        var path = await WriteAsync(allowed, "private.png", RasterPngHeader);
        var prior = File.GetUnixFileMode(path);
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.None);
            try { using var stream = File.OpenRead(path); return; } // For example CI running as root.
            catch (UnauthorizedAccessException) { }

            var snapshot = await LocalMediaPreviewSource.ReadAsync(path, [allowed.FullName]);
            Assert.Null(snapshot.Bytes);
            Assert.Equal(LocalMediaPreviewError.AccessDenied, snapshot.Error);
            Assert.Equal(LocalMediaPreviewError.Disallowed, (await LocalMediaPreviewSource.ReadAsync(path, [])).Error);
            Assert.Equal(LocalMediaPreviewError.Missing,
                (await LocalMediaPreviewSource.ReadAsync(Path.Combine(allowed.FullName, "missing.png"), [allowed.FullName])).Error);
        }
        finally { File.SetUnixFileMode(path, prior); }
    }

    [Fact]
    public async Task RejectsSpecialFilesAndLinksAboveTheConfiguredRasterRoot()
    {
        if (!OperatingSystem.IsLinux()) return;
        var target = _temp.CreateSubdirectory("real").CreateSubdirectory("nested");
        await WriteAsync(target, "sample.png", RasterPngHeader);
        var alias = Path.Combine(_temp.FullName, "alias");
        Directory.CreateSymbolicLink(alias, Path.GetDirectoryName(target.FullName)!);
        var aliasedRoot = Path.Combine(alias, "nested");
        var linked = await LocalMediaPreviewSource.ReadAsync(Path.Combine(aliasedRoot, "sample.png"), [aliasedRoot]);
        Assert.Equal(LocalMediaPreviewError.Disallowed, linked.Error);
        Assert.Null(linked.Bytes);

        var fifo = Path.Combine(target.FullName, "blocked.png");
        var start = new System.Diagnostics.ProcessStartInfo("/usr/bin/mkfifo");
        start.ArgumentList.Add(fifo);
        using var child = System.Diagnostics.Process.Start(start)!;
        await child.WaitForExitAsync();
        Assert.Equal(0, child.ExitCode);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var blocked = await LocalMediaPreviewSource.ReadAsync(fifo, [target.FullName], timeout.Token);
        Assert.Equal(LocalMediaPreviewError.Disallowed, blocked.Error);
        Assert.Null(blocked.Bytes);
    }

    private static async Task<string> WriteAsync(DirectoryInfo folder, string name, byte[] contents)
    {
        var path = Path.Combine(folder.FullName, name);
        await File.WriteAllBytesAsync(path, contents);
        return path;
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
