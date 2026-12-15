using LiberCode.Core.Projects;

namespace LiberCode.Core.Preview;

public enum WorkspaceFilePreviewKind { Rejected, Explorer, File }

/// <summary>Choose a desktop preview surface without opening a file or widening the allowed roots.</summary>
public sealed record WorkspaceFilePreviewRoute(WorkspaceFilePreviewKind Kind, string? Path = null)
{
    public static WorkspaceFilePreviewRoute Resolve(string? target, string root, IReadOnlyList<string> allowedRoots)
    {
        if (!IsLocalPath(root) || !System.IO.Path.IsPathFullyQualified(root) || target is null || !IsLocalPath(target))
            return new(WorkspaceFilePreviewKind.Rejected);
        try
        {
            var activeRoot = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root));
            var file = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(target, activeRoot));
            if (ProjectWorkspace.PathComparer.Equals(activeRoot, file))
                return new(WorkspaceFilePreviewKind.Explorer);
            foreach (var allowed in allowedRoots)
            {
                if (!IsLocalPath(allowed) || !System.IO.Path.IsPathFullyQualified(allowed)) continue;
                var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(allowed));
                if (!ProjectWorkspace.PathComparer.Equals(file, full) && ProjectWorkspace.ContainsFolder(full, file))
                    return new(WorkspaceFilePreviewKind.File, file);
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { }
        return new(WorkspaceFilePreviewKind.Rejected);
    }

    // A second boundary at the filesystem read, for direct inspector state
    // changes as well as clicks on a chat link. No special file or symlink IO.
    public static async Task<string?> VerifyRegularFileAsync(string candidate, string root, IReadOnlyList<string> allowedRoots,
        CancellationToken token = default)
    {
        if (Resolve(candidate, root, allowedRoots) is not { Kind: WorkspaceFilePreviewKind.File, Path: { } resolved })
            return null;
        token.ThrowIfCancellationRequested();
        try
        {
            var file = LocalMediaPreviewSource.CanonicalMediaPath(resolved);
            if (LocalPdfPreviewSource.IsLocalMount(file) && LocalPdfPreviewSource.HasOrdinaryComponents(file))
                return await LocalPdfPreviewSource.ReadRegularIdentityAsync(file, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A missing, vanished or inaccessible path is not a verified file.
        }
        return null;
    }

    // A picker/drop gives the user-selected pathname itself, not a grant to open
    // its contents. Check only ordinary local metadata; never open its stream.
    public static async Task<bool> IsOversizedLocalSelectionAsync(string path, long limit, CancellationToken token)
    {
        if (!IsLocalPath(path) || !System.IO.Path.IsPathFullyQualified(path) ||
            System.IO.Path.GetFullPath(path) != path ||
            System.IO.Path.GetPathRoot(path) is not { } root || path[root.Length..].Contains(':')) return false;
        token.ThrowIfCancellationRequested();
        if (!LocalPdfPreviewSource.IsLocalMount(path) || !LocalPdfPreviewSource.HasOrdinaryComponents(path)) return false;
        var before = new FileInfo(path);
        var size = before.Length;
        var modified = before.LastWriteTimeUtc;
        if (size <= limit || !LocalPdfPreviewSource.HasOrdinaryComponents(path)) return false;
        var identity = await LocalPdfPreviewSource.ReadRegularIdentityAsync(path, token).ConfigureAwait(false);
        if (identity is null || !LocalPdfPreviewSource.HasOrdinaryComponents(path)) return false;
        var after = new FileInfo(path);
        if (size != after.Length || modified != after.LastWriteTimeUtc) return false;
        token.ThrowIfCancellationRequested();
        return identity == await LocalPdfPreviewSource.ReadRegularIdentityAsync(path, token).ConfigureAwait(false) &&
            LocalPdfPreviewSource.HasOrdinaryComponents(path);
    }

    private static bool IsLocalPath(string value) => !string.IsNullOrWhiteSpace(value) &&
        !value.StartsWith("//", StringComparison.Ordinal) && !value.StartsWith(@"\\", StringComparison.Ordinal) &&
        !value.Contains("://", StringComparison.Ordinal) && !value.Any(char.IsControl);
}
