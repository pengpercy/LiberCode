using System.Security.Cryptography;
using System.Text;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Preview;

public sealed record WorkspaceTextSnapshot(string Root, string FilePath, string Identity, string Digest, bool Utf8Bom, string Text);
public enum WorkspaceTextSaveOutcome { Saved, Changed, Unavailable, ReadOnly }

/// <summary>Reads and conditionally saves an existing, bounded UTF-8 text file in one local checkout.</summary>
public static class WorkspaceTextEdit
{
    private const int MaximumBytes = 256 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static async Task<WorkspaceTextSnapshot?> ReadAsync(string path, string root, CancellationToken token = default)
    {
        if (WorkspaceFilePreviewRoute.Resolve(path, root, [root]) is not { Kind: WorkspaceFilePreviewKind.File, Path: { } full })
            return null;
        try
        {
            full = LocalMediaPreviewSource.CanonicalMediaPath(full);
            var canonicalRoot = LocalMediaPreviewSource.CanonicalMediaPath(root);
            if (full.Split(Path.DirectorySeparatorChar).Any(WorkspaceTextCreate.ReservedGitName)) return null;
            if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(full, canonicalRoot, [canonicalRoot], token).ConfigureAwait(false)
                is not { } identity) return null;
            using (var route = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                route.CancelAfter(TimeSpan.FromSeconds(8));
                if (!await WorkspaceTextCreate.VerifyDirectoryRouteAsync(canonicalRoot, full, createParents: false, route.Token)
                    .ConfigureAwait(false)) return null;
            }
            if (await ReadSmallFileAsync(full, token).ConfigureAwait(false) is not { } bytes ||
                bytes.AsSpan().Contains((byte)0)) return null;
            if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(full, canonicalRoot, [canonicalRoot], token).ConfigureAwait(false)
                != identity) return null;

            var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
            var offset = bom ? Encoding.UTF8.Preamble.Length : 0;
            return new(canonicalRoot, full, identity, Digest(bytes), bom, StrictUtf8.GetString(bytes, offset, bytes.Length - offset));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>Only the saved identity may produce bytes for a watcher-driven refresh.</summary>
    public static async Task<WorkspaceTextSnapshot?> ReadObservedAsync(WorkspaceTextSnapshot saved, CancellationToken token)
    {
        if (saved.FilePath.Split(Path.DirectorySeparatorChar).Any(WorkspaceTextCreate.ReservedGitName) ||
            await ProjectContentSearch.ReadOwnedBytesAsync(saved.Root, saved.FilePath, saved.Identity, token)
                .ConfigureAwait(false) is not { } bytes || Array.IndexOf(bytes, (byte)0) >= 0)
            return null;
        try
        {
            var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
            var offset = bom ? Encoding.UTF8.Preamble.Length : 0;
            return saved with { Text = StrictUtf8.GetString(bytes, offset, bytes.Length - offset),
                Digest = Digest(bytes), Utf8Bom = bom };
        }
        catch (DecoderFallbackException) { return null; }
    }

    public static async Task<WorkspaceTextSaveOutcome> SaveAsync(WorkspaceTextSnapshot snapshot, string text,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (text.Contains('\0') || text.Length > MaximumBytes) return WorkspaceTextSaveOutcome.Unavailable;
        string? staged = null;
        try
        {
            var preamble = snapshot.Utf8Bom ? Encoding.UTF8.GetPreamble() : [];
            var encoded = StrictUtf8.GetBytes(text);
            if (encoded.Length + preamble.Length > MaximumBytes) return WorkspaceTextSaveOutcome.Unavailable;
            var current = await ReadAsync(snapshot.FilePath, snapshot.Root, token).ConfigureAwait(false);
            if (!Matches(snapshot, current)) return WorkspaceTextSaveOutcome.Changed;
            if (File.GetAttributes(snapshot.FilePath).HasFlag(FileAttributes.ReadOnly))
                return WorkspaceTextSaveOutcome.ReadOnly;
            if (!CanWriteExisting(snapshot.FilePath)) return WorkspaceTextSaveOutcome.Unavailable;

            var folder = Path.GetDirectoryName(snapshot.FilePath)!;
            var temp = Path.Combine(folder, $".libercode-edit-{Guid.NewGuid():N}.partial");
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            {
                staged = temp;
                await file.WriteAsync(preamble, token).ConfigureAwait(false);
                await file.WriteAsync(encoded, token).ConfigureAwait(false);
            }
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(snapshot.FilePath));

            current = await ReadAsync(snapshot.FilePath, snapshot.Root, token).ConfigureAwait(false);
            if (!Matches(snapshot, current)) return WorkspaceTextSaveOutcome.Changed;
            if (File.GetAttributes(snapshot.FilePath).HasFlag(FileAttributes.ReadOnly))
                return WorkspaceTextSaveOutcome.ReadOnly;
            if (!CanWriteExisting(snapshot.FilePath)) return WorkspaceTextSaveOutcome.Unavailable;
            token.ThrowIfCancellationRequested();
            if (OperatingSystem.IsWindows()) File.Replace(temp, snapshot.FilePath, null);
            else File.Move(temp, snapshot.FilePath, overwrite: true);
            staged = null;
            return WorkspaceTextSaveOutcome.Saved;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return WorkspaceTextSaveOutcome.Unavailable;
        }
        finally
        {
            if (staged is not null)
            {
                try { File.Delete(staged); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static bool CanWriteExisting(string path)
    {
        // An atomic rename only needs directory access. Check the actual
        // selected file's write access too, without truncating or touching it.
        using var handle = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        return handle.CanWrite;
    }

    private static bool Matches(WorkspaceTextSnapshot expected, WorkspaceTextSnapshot? actual) =>
        actual is not null && actual.Identity == expected.Identity && actual.Digest == expected.Digest;

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static async Task<byte[]?> ReadSmallFileAsync(string path, CancellationToken token)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (file.Length > MaximumBytes) return null;
        var buffer = new byte[MaximumBytes + 1];
        var count = await file.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: token).ConfigureAwait(false);
        return count <= MaximumBytes ? buffer[..count] : null;
    }
}
