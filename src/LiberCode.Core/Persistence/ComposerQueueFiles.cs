using System.Security.Cryptography;

namespace LiberCode.Core.Persistence;

public sealed record ComposerQueueAttachment(string Hash, string Name, string MimeType, long SizeBytes);

public enum AttachmentSnapshotStatus { Available, Unavailable, Corrupt }

/// <summary>Private, content-addressed snapshots. Manifests never store filesystem paths.</summary>
public sealed class ComposerQueueFiles(string directory)
{
    private const int BufferSize = 65_536;

    public string PathFor(ComposerQueueAttachment item)
    {
        if (!ValidHash(item.Hash) || item.SizeBytes is < 0 or > 50L * 1024 * 1024)
            throw new InvalidDataException("Invalid attachment snapshot metadata.");
        return Path.Combine(directory, item.Hash);
    }

    public bool Exists(ComposerQueueAttachment item) => Inspect(item) == AttachmentSnapshotStatus.Available;

    // Cheap metadata check: Available here does not imply a verified checksum.
    public AttachmentSnapshotStatus Inspect(ComposerQueueAttachment item)
    {
        try
        {
            var path = PathFor(item);
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return AttachmentSnapshotStatus.Unavailable;
            return new FileInfo(path).Length == item.SizeBytes
                ? AttachmentSnapshotStatus.Available : AttachmentSnapshotStatus.Corrupt;
        }
        catch (InvalidDataException) { return AttachmentSnapshotStatus.Corrupt; }
        catch (IOException) { return AttachmentSnapshotStatus.Unavailable; }
        catch (UnauthorizedAccessException) { return AttachmentSnapshotStatus.Unavailable; }
    }

    public async Task<bool> VerifyAsync(ComposerQueueAttachment item, CancellationToken ct) =>
        await VerifyIntegrityAsync(item, ct) == AttachmentSnapshotStatus.Available;

    public async Task<AttachmentSnapshotStatus> VerifyIntegrityAsync(ComposerQueueAttachment item, CancellationToken ct)
    {
        var status = Inspect(item);
        if (status != AttachmentSnapshotStatus.Available) return status;
        try
        {
            await using var source = File.OpenRead(PathFor(item));
            var hash = await SHA256.HashDataAsync(source, ct);
            return string.Equals(Convert.ToHexString(hash), item.Hash, StringComparison.Ordinal)
                ? AttachmentSnapshotStatus.Available : AttachmentSnapshotStatus.Corrupt;
        }
        catch (IOException) { return AttachmentSnapshotStatus.Unavailable; }
        catch (UnauthorizedAccessException) { return AttachmentSnapshotStatus.Unavailable; }
    }

    public async Task SaveAsync(ComposerQueueAttachment item, Stream source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var destination = PathFor(item);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var staging = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await CopyVerifiedAsync(item, source, staging, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(staging, destination, overwrite: true);
        }
        finally { TryDelete(staging); }
    }

    public Task CopyVerifiedAsync(ComposerQueueAttachment item, string destination, CancellationToken ct) =>
        CopyFromCacheAsync(item, destination, ct);

    private async Task CopyFromCacheAsync(ComposerQueueAttachment item, string destination, CancellationToken ct)
    {
        if (!Exists(item)) throw new InvalidDataException("Queued attachment is missing.");
        await using var source = File.OpenRead(PathFor(item));
        await CopyVerifiedAsync(item, source, destination, ct);
    }

    internal static async Task CopyVerifiedAsync(ComposerQueueAttachment item, Stream source, string destination, CancellationToken ct)
    {
        await using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long size = 0;
        while (await source.ReadAsync(buffer.AsMemory(), ct) is > 0 and var read)
        {
            size += read;
            if (size > item.SizeBytes) throw new InvalidDataException("Queued attachment length mismatch.");
            hash.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        if (size != item.SizeBytes || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), item.Hash, StringComparison.Ordinal))
            throw new InvalidDataException("Queued attachment checksum mismatch.");
        await target.FlushAsync(ct);
        target.Flush(flushToDisk: true);
    }

    private static bool ValidHash(string? hash) => hash is { Length: 64 } && hash.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    public void Sweep(IReadOnlySet<string> referenced, DateTimeOffset oldestUnreferenced)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            var name = Path.GetFileName(path);
            if ((!ValidHash(name) && !IsStagingName(name)) || referenced.Contains(name)) continue;
            if (File.GetLastWriteTimeUtc(path) < oldestUnreferenced.UtcDateTime)
                TryDelete(path);
        }
    }

    private static bool IsStagingName(string name) => name.Length == 37 && name[0] == '.' &&
        name.EndsWith(".tmp", StringComparison.Ordinal) &&
        Guid.TryParseExact(name.AsSpan(1, 32), "N", out _);

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
