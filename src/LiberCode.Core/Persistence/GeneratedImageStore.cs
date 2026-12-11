using System.Buffers.Binary;
using System.Security.Cryptography;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Persistence;

/// <summary>Imports a native Codex PNG from the exact thread's generated-images directory.</summary>
public static class GeneratedImageStore
{
    public static async Task<MessageAttachment?> SnapshotCodexPngAsync(string codexHome, string threadId,
        string savedPath, string snapshotRoot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (threadId.Length is < 1 or > 200 ||
            !threadId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
            !IsLocal(codexHome) || !IsLocal(savedPath)) return null;
        try
        {
            var home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(codexHome));
            var generated = Path.Combine(home, "generated_images");
            var expected = Path.Combine(generated, threadId);
            var path = Path.GetFullPath(savedPath);
            var match = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.Equals(path, savedPath, match) ||
                !string.Equals(Path.GetDirectoryName(path), expected, match) ||
                !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase)) return null;
            foreach (var directory in new[] { home, generated, expected })
                if ((File.GetAttributes(directory) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    return null;
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
                return null;
            var size = new FileInfo(path).Length;
            if (size is < 45 or > SentAttachmentPresentation.MaximumPreviewBytes) return null;
            var bytes = new byte[(int)size];
            await using (var source = File.OpenRead(path))
            {
                if (source.Length != size) return null;
                await source.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                if (source.Length != size) return null;
            }
            return await SnapshotPngAsync(bytes, snapshotRoot, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }

    public static async Task<MessageAttachment?> SnapshotInlinePngAsync(string data, string snapshotRoot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        const int limit = (SentAttachmentPresentation.MaximumPreviewBytes + 2) / 3 * 4;
        if (data.Length is 0 or > limit || data.Length % 4 != 0) return null;
        try
        {
            return await SnapshotPngAsync(Convert.FromBase64String(data), snapshotRoot, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }

    private static async Task<MessageAttachment?> SnapshotPngAsync(byte[] bytes, string snapshotRoot, CancellationToken token)
    {
        if (bytes.Length is < 45 or > SentAttachmentPresentation.MaximumPreviewBytes || !IsBoundedPng(bytes)) return null;
        using var content = new MemoryStream(bytes, writable: false);
        var descriptor = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)), "image.png", "image/png", bytes.Length);
        var stored = await SentAttachmentStore.PersistAsync(snapshotRoot, descriptor, content, token).ConfigureAwait(false);
        return stored with { VerifiedSizeBytes = bytes.LongLength };
    }

    private static bool IsLocal(string path) => Path.IsPathFullyQualified(path) &&
        !path.StartsWith("//", StringComparison.Ordinal) && !path.StartsWith(@"\\", StringComparison.Ordinal);

    private static bool IsBoundedPng(ReadOnlySpan<byte> bytes)
    {
        if (!bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]) != 13 || !bytes[12..16].SequenceEqual("IHDR"u8))
            return false;
        var width = BinaryPrimitives.ReadUInt32BigEndian(bytes[16..]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(bytes[20..]);
        return width is > 0 and <= 8192 && height is > 0 and <= 8192 && (long)width * height <= 32L * 1024 * 1024;
    }
}
