using System.Security.Cryptography;

namespace LiberCode.Core.Persistence;

public sealed record ComposerQueueAttachment(string Hash, string Name, string MimeType, long SizeBytes);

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

    public bool Exists(ComposerQueueAttachment item)
    {
        try
        {
            var file = new FileInfo(PathFor(item));
            return file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0 && file.Length == item.SizeBytes;
        }
        catch (InvalidDataException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public async Task<bool> VerifyAsync(ComposerQueueAttachment item, CancellationToken ct)
    {
        if (!Exists(item)) return false;
        try
        {
            await using var source = File.OpenRead(PathFor(item));
            var hash = await SHA256.HashDataAsync(source, ct);
            return string.Equals(Convert.ToHexString(hash), item.Hash, StringComparison.Ordinal);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public async Task SaveAsync(ComposerQueueAttachment item, Stream source, CancellationToken ct)
    {
        var destination = PathFor(item);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var staging = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await CopyVerifiedAsync(item, source, staging, ct);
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

    private static async Task CopyVerifiedAsync(ComposerQueueAttachment item, Stream source, string destination, CancellationToken ct)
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
            if ((!ValidHash(name) && !(name.StartsWith('.') && name.EndsWith(".tmp", StringComparison.Ordinal))) ||
                referenced.Contains(name)) continue;
            if (File.GetLastWriteTimeUtc(path) < oldestUnreferenced.UtcDateTime)
                TryDelete(path);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
