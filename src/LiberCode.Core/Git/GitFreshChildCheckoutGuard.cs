using System.Text;
using System.Text.Json;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

/// <summary>
/// A bounded, target-specific analogue of local auto-discovery. Never scans
/// the parent, reads another repository, or expands a switch's authority.
/// </summary>
internal static class GitFreshChildCheckoutGuard
{
    internal enum Match { None, Owned, Uncertain }
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static async Task<Match> CheckAsync(string parent, string target, CancellationToken token)
    {
        // Only Linux's existing handle-relative no-follow reader is used to
        // inspect the exact configured parent's t3.json, never another file.
        if (!ProjectContentSearch.IsSupported || !OrdinaryAbsolute(parent) || !OrdinaryAbsolute(target))
            return Match.None;
        try
        {
            if (!ProjectWorkspace.ContainsFolder(parent, target) || ProjectWorkspace.PathComparer.Equals(parent, target))
                return Match.None;
            var parts = Path.GetRelativePath(parent, target).Split(Path.DirectorySeparatorChar);
            if (parts.Length is < 1 or > 2 || parts.Any(part => part.Length == 0 || part.StartsWith('.') ||
                part == "node_modules" || part.Any(char.IsControl))) return Match.None;

            // Existing local automatic discovery recognizes ordinary .git
            // directories at one/two levels, not nested Git intermediates,
            // linked checkout pointers, hidden directories or symlinks.
            bool OrdinaryRoute() => OrdinaryDirectory(parent) && OrdinaryDirectory(target) &&
                OrdinaryDirectory(Path.Combine(target, ".git")) &&
                !ProjectWorkspace.IsRepository(parent) &&
                (parts.Length != 2 || !ProjectWorkspace.IsRepository(Path.Combine(parent, parts[0])));
            if (!OrdinaryRoute()) return Match.None;

            var config = Path.Combine(parent, "t3.json");
            FileAttributes attributes;
            try { attributes = File.GetAttributes(config); }
            catch (FileNotFoundException) { return OrdinaryRoute() ? Match.Owned : Match.Uncertain; }
            catch (DirectoryNotFoundException) { return Match.Uncertain; }
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
                !LocalPdfPreviewSource.HasOrdinaryComponents(config) ||
                await LocalPdfPreviewSource.ReadRegularIdentityAsync(config, token).ConfigureAwait(false) is not { } identity)
                return Match.Uncertain;
            // Read only through the existing handle-relative identity
            // snapshot helper, and sandwich its result with fresh ordinary
            // path and identity observations. The final name is never used
            // to open bytes outside that helper.
            async Task<bool> CurrentConfigIdentity()
            {
                token.ThrowIfCancellationRequested();
                return OrdinaryRoute() && LocalPdfPreviewSource.HasOrdinaryComponents(config) &&
                    await LocalPdfPreviewSource.ReadRegularIdentityAsync(config, token).ConfigureAwait(false) == identity &&
                    LocalPdfPreviewSource.HasOrdinaryComponents(config) && OrdinaryRoute();
            }
            async Task<byte[]?> ReadCurrentConfig()
            {
                if (!await CurrentConfigIdentity().ConfigureAwait(false)) return null;
                var snapshot = await ProjectContentSearch.ReadOwnedBytesAsync(parent, config, identity, token)
                    .ConfigureAwait(false);
                return snapshot is not null && await CurrentConfigIdentity().ConfigureAwait(false) ? snapshot : null;
            }
            if (await ReadCurrentConfig().ConfigureAwait(false) is not { } bytes || bytes.AsSpan().Contains((byte)0))
                return Match.Uncertain;
            var offset = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
            var text = StrictUtf8.GetString(bytes, offset, bytes.Length - offset);
            // STJ's usual duplicate-property last-value behavior is not a
            // sufficient authorization witness. Use the same JSONC options
            // as ProjectFileResult, and reject duplicate decoded keys
            // (including case variants) before the normal typed parser.
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions
                { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                document.RootElement.EnumerateObject().Count(property =>
                    string.Equals(property.Name, "ignoreRepositories", StringComparison.OrdinalIgnoreCase)) > 1)
                return Match.Uncertain;
            var parsed = ProjectFileResult.Parse(text);
            if (parsed.Error is not null || !OrdinaryRoute()) return Match.Uncertain;
            var ignored = parsed.File?.IgnoreRepositories?.Any(entry =>
                ProjectWorkspace.ResolveFolder(parent, entry) is { } path &&
                ProjectWorkspace.PathComparer.Equals(path, target)) == true;
            if (!ignored) return Match.Owned;

            // The exception to refusal requires two fresh snapshots of the
            // same identity and exact bytes, and another ordinary route/name
            // observation. Any changed/dangling/ambiguous config fails closed.
            // The caller repeats this check immediately before Git; this
            // is observational freshness, not a cross-process file lock.
            return await ReadCurrentConfig().ConfigureAwait(false) is { } repeated &&
                bytes.AsSpan().SequenceEqual(repeated) && await CurrentConfigIdentity().ConfigureAwait(false)
                ? Match.None : Match.Uncertain;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or JsonException or System.ComponentModel.Win32Exception)
        {
            return Match.Uncertain;
        }
    }

    private static bool OrdinaryAbsolute(string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path) && !path.StartsWith("//", StringComparison.Ordinal) &&
                !path.Any(char.IsControl) && path.Length <= 4095 &&
                Path.GetPathRoot(path) != path &&
                ProjectWorkspace.PathComparer.Equals(path, Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    private static bool OrdinaryDirectory(string path)
    {
        if (!LocalPdfPreviewSource.IsLocalMount(path)) return false;
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) !=
                FileAttributes.Directory) return false;
        return true;
    }
}
