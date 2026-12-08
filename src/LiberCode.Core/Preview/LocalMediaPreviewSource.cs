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
            var full = CanonicalMediaPath(path);
            var root = allowedRoots.Where(Path.IsPathFullyQualified).Select(CanonicalMediaPath)
                .Where(candidate => ProjectWorkspace.ContainsFolder(candidate, full))
                .OrderByDescending(candidate => candidate.Length).FirstOrDefault();
            if (root is null) return Reject(LocalMediaPreviewError.Disallowed);

            // Match the PDF boundary: all absolute ancestors must be ordinary,
            // on a local mount, and the selected leaf must be a regular file.
            if (!LocalPdfPreviewSource.IsLocalMount(full) || !LocalPdfPreviewSource.HasOrdinaryComponents(full) ||
                await LocalPdfPreviewSource.ReadRegularIdentityAsync(full, token).ConfigureAwait(false) is not { } identity)
                return Reject(LocalMediaPreviewError.Disallowed);
            var info = new FileInfo(full);
            var modified = info.LastWriteTimeUtc;
            if (info.Length == 0) return Reject(LocalMediaPreviewError.Empty);
            if (info.Length > LocalMediaPreviewPolicy.MaxBytes) return Reject(LocalMediaPreviewError.TooLarge);

            await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            var length = stream.Length;
            if (length == 0) return Reject(LocalMediaPreviewError.Empty);
            if (length > LocalMediaPreviewPolicy.MaxBytes) return Reject(LocalMediaPreviewError.TooLarge);
            var snapshot = new byte[(int)length];
            await stream.ReadExactlyAsync(snapshot, token).ConfigureAwait(false);
            if (stream.ReadByte() != -1 || !LocalPdfPreviewSource.HasOrdinaryComponents(full) ||
                identity != await LocalPdfPreviewSource.ReadRegularIdentityAsync(full, token).ConfigureAwait(false) ||
                modified != File.GetLastWriteTimeUtc(full)) return Reject(LocalMediaPreviewError.Unreadable);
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
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return Reject(LocalMediaPreviewError.Unreadable);
        }
    }

    internal static string CanonicalMediaPath(string path)
    {
        var full = Path.GetFullPath(path);
        if (!OperatingSystem.IsMacOS()) return full;
        // macOS exposes its system temp root through these fixed OS aliases.
        // Honor them only when they point to their exact standard destination;
        // ordinary user/checkout links are still refused by the shared check.
        foreach (var alias in new[] { "/var", "/tmp" })
        {
            var target = "/private" + alias;
            if ((full == alias || full.StartsWith(alias + "/", StringComparison.Ordinal)) &&
                new DirectoryInfo(alias).ResolveLinkTarget(returnFinalTarget: false)?.FullName == target)
                return target + full[alias.Length..];
        }
        return full;
    }

    private static LocalMediaPreviewSnapshot Reject(LocalMediaPreviewError error) => new(null, error);
}
