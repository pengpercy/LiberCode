using System.Text;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Preview;

public enum WorkspaceTextCreateStatus { Created, Exists, Unavailable, OutsideRoot }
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
        // Even a path naming a file under root must be supplied as a relative path.
        // Reject the spelling itself; never resolve or probe an absolute destination.
        if (Path.IsPathFullyQualified(relativePath)) return new(WorkspaceTextCreateStatus.OutsideRoot);
        var parts = relativePath.Split(['/', '\\']);
        // Check all components before creating even the first missing directory.
        if (parts.Length > 32 || parts.Any(part => !OrdinaryName(part) || ReservedGitName(part))) return unavailable;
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

    // The Files editor must check the entire path, including the workspace root
    // and its ancestors, on both the initial snapshot and save-time reads.
    internal static async Task<bool> VerifyDirectoryRouteAsync(string admitted, string target, bool createParents,
        CancellationToken ct)
    {
        if (ReservedGitName(Path.GetFileName(target))) return false;
        var volume = Path.GetPathRoot(target)!;
        var parent = Path.GetDirectoryName(target)!;
        var walk = volume;
        string? container = null;
        if (!PlainDirectory(walk)) return false;
        foreach (var segment in parent[volume.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            ct.ThrowIfCancellationRequested();
            if (ReservedGitName(segment)) return false;
            var next = Path.Combine(walk, segment);
            var role = await DirectoryRoleAsync(walk, ct).ConfigureAwait(false);
            if (role == FolderRole.Protected) return false;
            if (role == FolderRole.Container)
            {
                if (container is not null || IsControlFolder(segment)) return false;
                container = walk;
            }

            if (container is not null)
            {
                // Between a bare root and a registered checkout, walk only
                // existing ordinary folders. Never create a missing ancestor.
                if (!PlainDirectory(next)) return false;
                var pointer = Path.Combine(next, ".git");
                if (HasEntry(pointer))
                {
                    if (!LocalPdfPreviewSource.HasOrdinaryComponents(pointer) ||
                        await LocalPdfPreviewSource.ReadRegularIdentityAsync(pointer, ct).ConfigureAwait(false) is null ||
                        !await RegisteredCheckoutAsync(container, next, ct).ConfigureAwait(false)) return false;
                    container = null;
                }
            }
            else if (!HasEntry(next))
            {
                if (!createParents || !ProjectWorkspace.ContainsFolder(admitted, next) ||
                    ProjectWorkspace.PathComparer.Equals(admitted, next)) return false;
                ct.ThrowIfCancellationRequested();
                Directory.CreateDirectory(next);
            }
            if (!PlainDirectory(next)) return false;
            walk = next;
        }
        return container is null && await DirectoryRoleAsync(walk, ct).ConfigureAwait(false) == FolderRole.Ordinary;
    }

    private enum FolderRole { Ordinary, Protected, Container }

    private static async ValueTask<FolderRole> DirectoryRoleAsync(string directory, CancellationToken token)
    {
        var head = Path.Combine(directory, "HEAD");
        if (!HasEntry(head)) return FolderRole.Ordinary;
        const FileAttributes uncertain = FileAttributes.Device | FileAttributes.ReparsePoint;
        var headAttributes = File.GetAttributes(head);
        if ((headAttributes & uncertain) != 0 ||
            HasEntry(Path.Combine(directory, "commondir")) || HasEntry(Path.Combine(directory, "gitdir")))
            return FolderRole.Protected;

        // A directory named HEAD is not a Git HEAD. Unknown types are not evidence of safety.
        var headDirectory = headAttributes.HasFlag(FileAttributes.Directory);
        if (!headDirectory && await LocalPdfPreviewSource.ReadRegularIdentityAsync(head, token).ConfigureAwait(false) is null)
            return FolderRole.Protected;
        var container = false;
        foreach (var name in new[] { "objects", "refs" })
        {
            var path = Path.Combine(directory, name);
            if (!HasEntry(path)) continue;
            var attrs = File.GetAttributes(path);
            if ((attrs & uncertain) != 0) return FolderRole.Protected;
            if (attrs.HasFlag(FileAttributes.Directory)) container = true;
            // A reference list stored as ordinary text isn't a Git directory.
            else if (await LocalPdfPreviewSource.ReadRegularIdentityAsync(path, token).ConfigureAwait(false) is null)
                return FolderRole.Protected;
        }
        return container && !headDirectory ? FolderRole.Container : FolderRole.Ordinary;
    }

    private static bool IsControlFolder(string name) => name.TrimEnd(' ', '.').ToLowerInvariant() is
        "objects" or "refs" or "hooks" or "logs" or "worktrees" or "modules" or "info" or "branches" or
        "reftable" or "rr-cache" or "lost-found" or "lfs" or "rebase-merge" or "rebase-apply" or "sequencer";

    private static async Task<bool> RegisteredCheckoutAsync(string container, string checkout, CancellationToken token)
    {
        var git = new GitWorkspaceService();
        if (await git.GetCommonGitDirectoryAsync(container, token).ConfigureAwait(false) is not { } common ||
            !ProjectWorkspace.PathComparer.Equals(container,
                Path.TrimEndingDirectorySeparator(LocalMediaPreviewSource.CanonicalMediaPath(common)))) return false;
        var candidates = await git.ListCurrentWorktreesAsync(container, token).ConfigureAwait(false);
        return candidates.Any(candidate => ProjectWorkspace.PathComparer.Equals(checkout,
            Path.TrimEndingDirectorySeparator(LocalMediaPreviewSource.CanonicalMediaPath(candidate.Path))));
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

    internal static bool ReservedGitName(string name)
    {
        // Reserve Git's own name and its filesystem aliases, not ordinary
        // neighbors such as .gitignore, .github or a folder ending in .git.
        var colon = name.IndexOf(':');
        var stem = (colon < 0 ? name : name[..colon]).TrimEnd(' ', '.').Replace('\u0131', 'i');
        return GitControlSegment(stem) || stem.Equals("GIT~1", StringComparison.OrdinalIgnoreCase);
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
