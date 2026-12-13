using System.Text;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Preview;

public enum WorkspaceTextCreateStatus { Created, Exists, Unavailable }
public sealed record WorkspaceTextCreateResult(WorkspaceTextCreateStatus Status, string? Path = null);

public static class WorkspaceTextCreate
{
    private const int MaximumBytes = 256 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static async Task<WorkspaceTextCreateResult> CreateAsync(string root, string relativePath, string text,
        CancellationToken token = default)
    {
        var unavailable = new WorkspaceTextCreateResult(WorkspaceTextCreateStatus.Unavailable);
        if (!Path.IsPathFullyQualified(root) || root.StartsWith("//", StringComparison.Ordinal) ||
            root.StartsWith(@"\\", StringComparison.Ordinal) || relativePath.Length is 0 or > 1024 ||
            text.Length > MaximumBytes || text.Contains('\0')) return unavailable;
        var parts = relativePath.Split(['/', '\\']);
        if (parts.Length > 32 || parts.Any(part => !OrdinaryName(part))) return unavailable;
        string? staging = null;
        string? target = null;
        try
        {
            var bytes = Utf8.GetBytes(text);
            if (bytes.Length > MaximumBytes) return unavailable;
            var admitted = Path.TrimEndingDirectorySeparator(LocalMediaPreviewSource.CanonicalMediaPath(root));
            target = Path.Combine(admitted, Path.Combine(parts));
            if (WorkspaceFilePreviewRoute.Resolve(target, admitted, [admitted]).Kind != WorkspaceFilePreviewKind.File ||
                !LocalPdfPreviewSource.IsLocalMount(admitted)) return unavailable;

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(8));
            var ct = deadline.Token;
            if (!await VerifyDirectoryRouteAsync(admitted, target, createParents: true, ct).ConfigureAwait(false)) return unavailable;
            if (HasEntry(target)) return new(WorkspaceTextCreateStatus.Exists);
            var temporary = Path.Combine(Path.GetDirectoryName(target)!, $".libercode-create-{Guid.NewGuid():N}.partial");
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous))
            {
                staging = temporary;
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            }
            if (!await VerifyDirectoryRouteAsync(admitted, target, createParents: false, ct).ConfigureAwait(false)) return unavailable;
            if (HasEntry(target)) return new(WorkspaceTextCreateStatus.Exists);
            ct.ThrowIfCancellationRequested();
            File.Move(staging!, target, overwrite: false);
            staging = null;
            return new(WorkspaceTextCreateStatus.Created, target);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return unavailable; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return error is IOException && target is not null && File.Exists(target)
                ? new(WorkspaceTextCreateStatus.Exists) : unavailable;
        }
        finally
        {
            if (staging is not null)
            {
                try { File.Delete(staging); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static async Task<bool> VerifyDirectoryRouteAsync(string admitted, string target, bool createParents,
        CancellationToken ct)
    {
        var volume = Path.GetPathRoot(target)!;
        var parent = Path.GetDirectoryName(target)!;
        var walk = volume;
        if (!PlainDirectory(walk)) return false;
        foreach (var segment in parent[volume.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            ct.ThrowIfCancellationRequested();
            if (GitControlSegment(segment)) return false;
            var next = Path.Combine(walk, segment);
            var hasHead = HasEntry(Path.Combine(walk, "HEAD"));
            if (hasHead && (HasEntry(Path.Combine(walk, "commondir")) || HasEntry(Path.Combine(walk, "gitdir")))) return false;
            if (hasHead && (HasEntry(Path.Combine(walk, "objects")) || HasEntry(Path.Combine(walk, "refs"))))
            {
                // A bare repository is a workspace container, not a writable
                // project. Only a registered local descendant is admitted.
                if (!PlainDirectory(next)) return false;
                var candidates = await new GitWorkspaceService().ListCurrentWorktreesAsync(walk, ct).ConfigureAwait(false);
                if (!candidates.Any(candidate => ProjectWorkspace.PathComparer.Equals(next,
                    Path.TrimEndingDirectorySeparator(LocalMediaPreviewSource.CanonicalMediaPath(candidate.Path))))) return false;
            }
            if (!HasEntry(next))
            {
                if (!createParents || !ProjectWorkspace.ContainsFolder(admitted, next) ||
                    ProjectWorkspace.PathComparer.Equals(admitted, next)) return false;
                ct.ThrowIfCancellationRequested();
                Directory.CreateDirectory(next);
            }
            if (!PlainDirectory(next)) return false;
            walk = next;
        }
        return !HasEntry(Path.Combine(walk, "HEAD")) ||
            !(HasEntry(Path.Combine(walk, "objects")) || HasEntry(Path.Combine(walk, "refs")) ||
              HasEntry(Path.Combine(walk, "commondir")) || HasEntry(Path.Combine(walk, "gitdir")));
    }

    internal static bool OrdinaryName(string name)
    {
        if (name.Length is 0 or > 255 || name is "." or ".." || name != name.Trim() ||
            name.EndsWith('.') || name.Any(char.IsControl) || name.IndexOfAny([':', '<', '>', '"', '|', '*', '?']) >= 0 ||
            GitControlSegment(name)) return false;
        if (!OperatingSystem.IsWindows()) return true;
        if (name.Contains('~')) return false;
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL") &&
            !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(stem[3]));
    }

    private static bool GitControlSegment(string name) => name.Equals(".git", StringComparison.OrdinalIgnoreCase);
    private static bool PlainDirectory(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == FileAttributes.Directory;
    private static bool HasEntry(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
