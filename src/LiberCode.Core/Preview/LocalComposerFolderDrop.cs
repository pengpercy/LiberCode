using System.Buffers;
using System.Globalization;
using System.Text;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Preview;

/// <summary>Metadata-only admission of a folder explicitly selected for inert composer path text.
/// Linux local primary checkout only; no folder contents, enumeration, open or extraction.</summary>
public static class LocalComposerFolderDrop
{
    public static string? TryReadLink(string root, string candidate, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsLinux() || !Canonical(root) || !Canonical(candidate) || root == candidate ||
            WorkspaceFilePreviewRoute.Resolve(candidate, root, [root]) is not { Kind: WorkspaceFilePreviewKind.File, Path: { } resolved } ||
            !string.Equals(resolved, candidate, StringComparison.Ordinal) ||
            ComposerFileLink.SerializeReadableSelection(candidate) is not { } link ||
            !TranscriptMarkdown.TryReadInlineLink(link, 0, out var parsed) || parsed.End != link.Length ||
            MarkdownFileLinks.Parse(parsed.Destination) != new MarkdownFilePosition(candidate)) return null;
        try
        {
            // Only the specified pathname's directory components are inspected.
            // Do not admit mount changes inside the selected project checkout.
            if (!SameLocalMount(root, candidate) || !OrdinaryDirectories(candidate, token) ||
                !SameLocalMount(root, candidate) || !OrdinaryDirectories(candidate, token)) return null;
            token.ThrowIfCancellationRequested();
            return link;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }

    private static bool Canonical(string path)
    {
        if (path.Length is <= 1 or > 4096 || !path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) ||
            path.Any(ch => ch is '\\' or ':') || !SafeVisibleText(path)) return false;
        try
        {
            return Path.IsPathFullyQualified(path) && Path.GetFullPath(path) == path && !path.EndsWith('/') &&
                path[1..].Split('/').All(segment => segment.Length > 0 && segment is not ("." or "..") &&
                    !segment.Equals(".git", StringComparison.OrdinalIgnoreCase) &&
                    !segment.Equals(".libercode", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException) { return false; }
    }

    private static bool SafeVisibleText(string path)
    {
        for (var index = 0; index < path.Length;)
        {
            if (Rune.DecodeFromUtf16(path.AsSpan(index), out var rune, out var consumed) != OperationStatus.Done ||
                rune == Rune.ReplacementChar || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) return false;
            index += consumed;
        }
        return true;
    }

    private static bool OrdinaryDirectories(string path, CancellationToken token)
    {
        var current = "/";
        if (!PlainDirectory(current)) return false;
        foreach (var component in path[1..].Split('/'))
        {
            token.ThrowIfCancellationRequested();
            current = Path.Combine(current, component);
            if (!PlainDirectory(current)) return false;
        }
        return true;
    }

    private static bool PlainDirectory(string path)
    {
        var attributes = File.GetAttributes(path);
        return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == FileAttributes.Directory;
    }

    private static bool SameLocalMount(string root, string path)
    {
        var drives = DriveInfo.GetDrives();
        DriveInfo? Mount(string value) => drives.Where(drive => ProjectWorkspace.ContainsFolder(drive.Name, value))
            .OrderByDescending(drive => drive.Name.Length).FirstOrDefault();
        return Mount(root) is { } a && Mount(path) is { } b && a.Name == b.Name &&
            a.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram &&
            b.DriveType == a.DriveType;
    }
}
