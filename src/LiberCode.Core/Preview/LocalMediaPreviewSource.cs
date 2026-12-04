using LiberCode.Core.Projects;

namespace LiberCode.Core.Preview;

public sealed record LocalMediaPreviewSnapshot(byte[]? Bytes, LocalMediaPreviewError Error);

/// <summary>Reads a bounded snapshot for the local raster preview, not for navigation or execution.</summary>
public static class LocalMediaPreviewSource
{
    public static bool IsRasterCandidate(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".ico";

    public static async Task<LocalMediaPreviewSnapshot> ReadAsync(string path, IReadOnlyList<string> allowedRoots,
        CancellationToken token = default)
    {
        var declared = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ => null
        };
        if (declared is null) return Reject(LocalMediaPreviewError.UnsupportedType);

        try
        {
            if (!Path.IsPathFullyQualified(path) || path.StartsWith("//", StringComparison.Ordinal) ||
                path.StartsWith(@"\\", StringComparison.Ordinal)) return Reject(LocalMediaPreviewError.Disallowed);
            var full = Path.GetFullPath(path);
            var root = allowedRoots.Where(Path.IsPathFullyQualified).Select(Path.GetFullPath)
                .Where(candidate => ProjectWorkspace.ContainsFolder(candidate, full))
                .OrderByDescending(candidate => candidate.Length).FirstOrDefault();
            if (root is null) return Reject(LocalMediaPreviewError.Disallowed);

            // Inspect each component from the allowed root before looking at
            // its children, rather than inspecting an arbitrary link target.
            var entry = root;
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0) return Reject(LocalMediaPreviewError.Disallowed);
            foreach (var component in Path.GetRelativePath(root, full).Split(Path.DirectorySeparatorChar))
            {
                entry = Path.Combine(entry, component);
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                    return Reject(LocalMediaPreviewError.Disallowed);
            }

            var info = new FileInfo(full);
            if ((info.Attributes & FileAttributes.Directory) != 0) return Reject(LocalMediaPreviewError.Disallowed);
            if (info.Length == 0) return Reject(LocalMediaPreviewError.Empty);
            if (info.Length > LocalMediaPreviewPolicy.MaxBytes) return Reject(LocalMediaPreviewError.TooLarge);

            await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            var length = stream.Length;
            if (length == 0) return Reject(LocalMediaPreviewError.Empty);
            if (length > LocalMediaPreviewPolicy.MaxBytes) return Reject(LocalMediaPreviewError.TooLarge);
            var snapshot = new byte[(int)length];
            await stream.ReadExactlyAsync(snapshot, token).ConfigureAwait(false);
            if (stream.ReadByte() != -1) return Reject(LocalMediaPreviewError.Unreadable); // File grew during the snapshot.
            var inspected = LocalMediaPreviewPolicy.Inspect(snapshot, declared);
            return inspected.Error == LocalMediaPreviewError.None ? new(snapshot, inspected.Error) : Reject(inspected.Error);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return Reject(LocalMediaPreviewError.Missing);
        }
        catch (UnauthorizedAccessException)
        {
            return Reject(LocalMediaPreviewError.AccessDenied);
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
        {
            return Reject(LocalMediaPreviewError.Unreadable);
        }
    }

    private static LocalMediaPreviewSnapshot Reject(LocalMediaPreviewError error) => new(null, error);
}
