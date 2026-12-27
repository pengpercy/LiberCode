using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Projects;

/// <summary>A source match with absolute UTF-16 line ranges and a separate presentation snippet.</summary>
public sealed record ProjectContentMatch(string RelativePath, int LineNumber, string Line,
    IReadOnlyList<FileWordRange> Ranges, string Sha256)
{
    // Keep Line as the existing presentation value. Neither display property
    // is a source snapshot or the coordinate space of Ranges.
    public string DisplaySnippet => Line;
    public IReadOnlyList<FileWordRange> DisplayMatchRanges { get; init; } = [];
}

public sealed record ProjectContentSearchResult(IReadOnlyList<ProjectContentMatch> Matches,
    bool IsIncomplete, bool RootUnavailable, bool IsLiteralFallback = false)
{
    public bool IgnoreRulesUnavailable { get; init; }
    public bool RootIgnoreRulesUnavailable { get; init; }
}

public sealed record VerifiedProjectContentPreview(string FullPath, string Text);

/// <summary>Bounded search confined to a securely opened Linux checkout.</summary>
public static class ProjectContentSearch
{
    private const int FileBytes = 64 * 1024;
    private const int TotalBytes = 8 * 1024 * 1024;
    private const int MaxFiles = 512;
    private const int MaxPathBytes = 4095;
    private const int MaxMatches = 500;
    private const int MaxMatchesPerFile = 100;
    private const int MaxDisplaySnippetLength = 256;
    private const int DisplayContextBeforeMatch = 40;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static string Helper => Path.Combine(AppContext.BaseDirectory, "libercode-workspace-search");

    public static bool IsSupported => OperatingSystem.IsLinux() && File.Exists(Helper);

    public static async Task<ProjectContentSearchResult> SearchAsync(string root, string query,
        bool matchCase, bool wholeWord, CancellationToken token = default, bool useRegex = false)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(query) || query.Length > VisibleFileContents.MaximumWordLength ||
            query.Any(char.IsControl)) return new([], false, false);
        if (!IsSupported || SafeRoot(root) is not { } fullRoot) return new([], false, true);

        var extension = useRegex ? null : TakeLiteralExtension(ref query);
        var pattern = useRegex ? new VisibleFilePattern(query, wholeWord, matchCase) : null;
        var literal = !useRegex && !matchCase && query.Any(c => c > 0x7f)
            ? new ProjectSearchLiteral(query, wholeWord) : null;
        var files = new List<(string Relative, byte[] Bytes)>();
        byte[]? rootIgnoreSnapshot = null;
        var hasCapturedNestedIgnore = false;
        var hasRejectedIgnore = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var remaining = TotalBytes;
        var incomplete = false;
        try
        {
            // The explicit extended scan protocol never falls back to legacy
            // mode, where silently omitted .ignore names are indistinguishable
            // from absence. Both modes capture the same bounded source records.
            using var helper = Start("--scan-with-ignore-observation", fullRoot);
            try
            {
                var output = helper.StandardOutput.BaseStream;
                var header = new byte[8];
                while (true)
                {
                    await output.ReadExactlyAsync(header, token).ConfigureAwait(false);
                    var pathBytes = BinaryPrimitives.ReadUInt32LittleEndian(header);
                    var size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
                    if (pathBytes == 0)
                    {
                        if (size > 3 || await output.ReadAsync(header.AsMemory(0, 1), token).ConfigureAwait(false) != 0)
                            return new([], false, true);
                        await helper.WaitForExitAsync(token).ConfigureAwait(false);
                        if (helper.ExitCode != 0) return new([], false, true);
                        incomplete = (size & 1) != 0;
                        hasRejectedIgnore = (size & 2) != 0;
                        break;
                    }

                    if (pathBytes > MaxPathBytes || size > FileBytes || size > remaining || seen.Count >= MaxFiles)
                        return new([], false, true);
                    remaining -= (int)size;
                    var path = new byte[(int)pathBytes];
                    await output.ReadExactlyAsync(path, token).ConfigureAwait(false);
                    var relative = StrictUtf8.GetString(path);
                    if (!SafeRelative(relative) || !seen.Add(relative)) return new([], false, true);
                    var bytes = new byte[(int)size];
                    await output.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                    // These bytes have already passed the same handle-relative, same-mount
                    // regular single-link snapshot guard as all other search candidates.
                    // Keep the root rules even when the query has an extension selector.
                    if (relative == ".ignore") rootIgnoreSnapshot = bytes;
                    else if (relative.EndsWith("/.ignore", StringComparison.Ordinal)) hasCapturedNestedIgnore = true;
                    if (extension is not null && !relative.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                        continue;
                    files.Add((relative, bytes));
                }
            }
            finally { Stop(helper); }

            // Apply one bounded, local Git decision before consuming either
            // match budget. The captured bytes and verified preview route stay unchanged.
            var ignored = await LocalFileTreeIgnoredPaths.ReadCheckoutPathsAsync(fullRoot,
                files.Select(file => file.Relative).ToArray(), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // This post-capture presentation filter does not prune traversal:
            // even excluded files consume the native scan budgets. If the
            // scan is incomplete, or the helper observed a rejected .ignore,
            // a nested rule could override the root. Conservatively use none.
            // Never seek rules from a second path-based scan or a symlink.
            var rootIgnoreRules = rootIgnoreSnapshot is null || hasCapturedNestedIgnore || hasRejectedIgnore || incomplete
                ? null : ParseRootDirectoryIgnoreRules(rootIgnoreSnapshot);
            var matches = new List<ProjectContentMatch>();
            foreach (var (relative, bytes) in files)
            {
                token.ThrowIfCancellationRequested();
                if (ignored?.Contains(relative) == true ||
                    rootIgnoreRules is not null && MatchesDirectoryIgnoreRule(relative, rootIgnoreRules)) continue;
                if (Decode(bytes, relative) is not { } text) continue;

                using var reader = new StringReader(text);
                var lineNumber = 0;
                var fileMatches = 0;
                string? digest = null;
                while (reader.ReadLine() is { } line)
                {
                    token.ThrowIfCancellationRequested();
                    lineNumber++;
                    // The decoded line is already bounded by the verified
                    // per-file byte cap. Match against it intact so regex
                    // anchors, whole words and UTF-16 offsets stay correct.
                    bool clipped;
                    var ranges = literal is not null
                        ? literal.Find(line, out clipped, token)
                        : pattern is null
                            ? VisibleFileContents.FindLiteral(line, query, wholeWord, matchCase, out clipped)
                            : pattern.Find(line, out clipped, token);
                    token.ThrowIfCancellationRequested();
                    if (ranges.Count == 0) continue;
                    // Only a further eligible row proves anything was
                    // omitted; exactly 100 hits still constitutes a complete file.
                    if (matches.Count == MaxMatches || fileMatches == MaxMatchesPerFile)
                    {
                        incomplete = true;
                        break;
                    }
                    incomplete |= clipped;
                    digest ??= Convert.ToHexString(SHA256.HashData(bytes));
                    var display = ProjectSnippet(line, ranges);
                    matches.Add(new(relative, lineNumber, display.Text, ranges, digest)
                        { DisplayMatchRanges = display.Ranges });
                    fileMatches++;
                }
            }
            return new(matches.OrderBy(hit => hit.RelativePath, StringComparer.Ordinal)
                .ThenBy(hit => hit.LineNumber).ToArray(), incomplete, false, pattern?.IsLiteralFallback == true)
                { IgnoreRulesUnavailable = ignored is null,
                    RootIgnoreRulesUnavailable = (rootIgnoreSnapshot is not null || hasCapturedNestedIgnore || hasRejectedIgnore) &&
                        rootIgnoreRules is null };
        }
        catch (Exception error) when (IsUnavailable(error)) { return new([], false, true); }
    }

    // A deliberately small, all-or-nothing subset of the root .ignore file:
    // a literal, unanchored directory component followed by '/'. Such rules
    // match directory names at every depth, not similarly named files or
    // siblings. Unsupported glob/negation/escaping must not silently apply
    // only the positive subset and accidentally hide a user's intended files.
    // Root rules are also withheld for securely known nested rules or an
    // incomplete scan. The subset does not claim inaccessible/omitted rules.
    private static HashSet<string>? ParseRootDirectoryIgnoreRules(byte[] snapshot)
    {
        try
        {
            var text = StrictUtf8.GetString(snapshot);
            var lines = text.Split('\n');
            if (lines.Length > 256) return null;
            var rules = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in lines)
            {
                // Frozen IgnorePatterns.ts splits LF only and strips at most
                // one terminal CR. A bare CR never introduces a new rule.
                // Comments are still comments over their complete LF line.
                var line = raw.EndsWith('\r') ? raw[..^1] : raw;
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (line.Length is < 2 or > 129 || !line.EndsWith('/')) return null;
                var name = line[..^1];
                if (name is "." or ".." ||
                    !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) return null;
                rules.Add(name);
            }
            return rules;
        }
        catch (DecoderFallbackException) { return null; }
    }

    private static bool MatchesDirectoryIgnoreRule(string relative, HashSet<string> rules)
    {
        for (var start = 0; start < relative.Length;)
        {
            var slash = relative.IndexOf('/', start);
            if (slash < 0) return false; // The final component is a file, never a directory.
            if (rules.Contains(relative[start..slash])) return true;
            start = slash + 1;
        }
        return false;
    }

    private static (string Text, IReadOnlyList<FileWordRange> Ranges) ProjectSnippet(string line,
        IReadOnlyList<FileWordRange> sourceRanges)
    {
        var start = 0;
        var end = line.Length;
        if (line.Length > MaxDisplaySnippetLength)
        {
            // Reserve both omission markers; opening the match still uses the
            // unchanged source ranges, not these presentation coordinates.
            start = Math.Max(0, sourceRanges[0].Start - DisplayContextBeforeMatch);
            end = Math.Min(line.Length, start + MaxDisplaySnippetLength - 2);
            if (InsideSurrogatePair(line, start)) start++;
            if (InsideSurrogatePair(line, end)) end--;
        }

        var prefix = start == 0 ? "" : "…";
        var suffix = end == line.Length ? "" : "…";
        var marks = new List<FileWordRange>();
        var offset = prefix.Length - start;
        foreach (var range in sourceRanges)
        {
            var first = Math.Max(start, range.Start);
            var last = Math.Min(end, range.End);
            if (first >= last) continue;
            if (InsideSurrogatePair(line, first)) first++;
            if (InsideSurrogatePair(line, last)) last--;
            if (first >= last) continue;
            var clipped = new FileWordRange(first + offset, last + offset);
            if (marks.Count > 0 && marks[^1].End >= clipped.Start)
                marks[^1] = new(marks[^1].Start, Math.Max(marks[^1].End, clipped.End));
            else
                marks.Add(clipped);
        }
        var text = prefix.Length == 0 && suffix.Length == 0 ? line :
            string.Concat(prefix, line.AsSpan(start, end - start), suffix);
        return (text, marks.ToArray());

        static bool InsideSurrogatePair(string text, int index) =>
            index > 0 && index < text.Length && char.IsSurrogatePair(text, index - 1);
    }

    public static async Task<VerifiedProjectContentPreview?> OpenVerifiedPreviewAsync(string root,
        ProjectContentMatch match, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!IsSupported || SafeRoot(root) is not { } fullRoot || !SafeRelative(match.RelativePath) ||
            match.Sha256 is not { Length: 64 }) return null;
        try
        {
            using var helper = Start("--read", fullRoot, match.RelativePath);
            try
            {
                var bytes = new byte[FileBytes + 1];
                var length = 0;
                while (length < bytes.Length)
                {
                    var got = await helper.StandardOutput.BaseStream.ReadAsync(bytes.AsMemory(length), token)
                        .ConfigureAwait(false);
                    if (got == 0) break;
                    length += got;
                }
                if (length > FileBytes) return null;
                await helper.WaitForExitAsync(token).ConfigureAwait(false);
                var data = bytes.AsMemory(0, length);
                if (helper.ExitCode != 0 ||
                    !string.Equals(Convert.ToHexString(SHA256.HashData(data.Span)), match.Sha256, StringComparison.Ordinal) ||
                    Decode(data.Span, match.RelativePath) is not { } text) return null;
                return new(Path.Combine(fullRoot, match.RelativePath), text);
            }
            finally { Stop(helper); }
        }
        catch (Exception error) when (IsUnavailable(error)) { return null; }
    }

    internal static async Task<byte[]?> ReadOwnedBytesAsync(string root, string path, string identity,
        CancellationToken token)
    {
        if (!IsSupported || SafeRoot(root) is not { } fullRoot || identity.Length > 63) return null;
        try
        {
            var relative = Path.GetRelativePath(fullRoot, path);
            if (!SafeRelative(relative)) return null;
            using var helper = Start("--read-identity", fullRoot, relative, identity);
            try
            {
                var bytes = new byte[FileBytes + 1];
                var length = 0;
                while (length < bytes.Length)
                {
                    var got = await helper.StandardOutput.BaseStream.ReadAsync(bytes.AsMemory(length), token)
                        .ConfigureAwait(false);
                    if (got == 0) break;
                    length += got;
                }
                if (length > FileBytes) return null;
                await helper.WaitForExitAsync(token).ConfigureAwait(false);
                return helper.ExitCode == 0 ? bytes[..length] : null;
            }
            finally { Stop(helper); }
        }
        catch (Exception error) when (IsUnavailable(error)) { return null; }
    }

    internal static async Task<(string Identity, byte[] Bytes)?> ReadDocxRevisionAsync(string root, string path,
        string? expectedIdentity, CancellationToken token)
    {
        const int maxIdentityBytes = 255;
        if (!IsSupported || SafeRoot(root) is not { } fullRoot ||
            expectedIdentity is { Length: > maxIdentityBytes }) return null;
        try
        {
            var relative = Path.GetRelativePath(fullRoot, path);
            if (!SafeRelative(relative)) return null;
            using var helper = expectedIdentity is null ? Start("--read-docx", fullRoot, relative) :
                Start("--read-docx", fullRoot, relative, expectedIdentity);
            try
            {
                var output = helper.StandardOutput.BaseStream;
                var header = new byte[8];
                await output.ReadExactlyAsync(header, token).ConfigureAwait(false);
                var identityLength = BinaryPrimitives.ReadUInt32LittleEndian(header);
                var bodyLength = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
                if (identityLength is 0 or > maxIdentityBytes ||
                    bodyLength is 0 or > DocxDocumentPreview.MaximumArchiveBytes) return null;
                var encoded = new byte[(int)identityLength];
                await output.ReadExactlyAsync(encoded, token).ConfigureAwait(false);
                var identity = Encoding.ASCII.GetString(encoded);
                if (identity.Any(ch => ch is not (>= '0' and <= '9' or ':' or '/' or '-')) ||
                    (expectedIdentity is not null && !string.Equals(identity, expectedIdentity, StringComparison.Ordinal)))
                    return null;
                var bytes = new byte[(int)bodyLength];
                await output.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                if (await output.ReadAsync(header.AsMemory(0, 1), token).ConfigureAwait(false) != 0) return null;
                await helper.WaitForExitAsync(token).ConfigureAwait(false);
                return helper.ExitCode == 0 ? (identity, bytes) : null;
            }
            finally { Stop(helper); }
        }
        catch (Exception error) when (IsUnavailable(error)) { return null; }
    }

    // Dedicated fixed metadata projection. The native helper emits only one
    // admitted credentialless literal HTTPS origin in a synthetic frame, not
    // the raw configuration. Ordinary preview/search still rejects .git.
    internal static async Task<byte[]?> ReadImportOriginConfigAsync(string root, CancellationToken token)
    {
        const int maximum = 16 * 1024;
        token.ThrowIfCancellationRequested();
        if (!IsSupported || SafeRoot(root) is not { } fullRoot ||
            !string.Equals(root, fullRoot, StringComparison.Ordinal)) return null;
        try
        {
            token.ThrowIfCancellationRequested();
            using var helper = Start("--read-import-origin-config", fullRoot);
            try
            {
                var bytes = new byte[maximum + 1];
                var used = 0;
                while (used < bytes.Length)
                {
                    var count = await helper.StandardOutput.BaseStream.ReadAsync(bytes.AsMemory(used), token)
                        .ConfigureAwait(false);
                    if (count == 0) break;
                    used += count;
                }
                if (used is 0 or > maximum) return null;
                await helper.WaitForExitAsync(token).ConfigureAwait(false);
                return helper.ExitCode == 0 ? bytes[..used] : null;
            }
            finally
            {
                Stop(helper);
                await helper.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (IsUnavailable(error)) { return null; }
    }

    internal enum ProjectConfigStatus { Read, Absent, Special, TooLarge, Refused, Unavailable }

    // Helper-not-installed (or older helper) fallback is metadata-only. It
    // can confirm absence but never upgrades an existing named path to
    // readable, especially a FIFO or ambiguous symbolic link.
    internal static async Task<ProjectConfigStatus> ProbeProjectConfigAbsenceAsync(string root, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            await Task.Run(() => File.GetAttributes(Path.Combine(root, "t3.json")), token)
                .WaitAsync(token).ConfigureAwait(false);
            return ProjectConfigStatus.Unavailable;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { return ProjectConfigStatus.Absent; }
        catch (Exception error) when (IsUnavailable(error))
        { return ProjectConfigStatus.Unavailable; }
    }

    // Fixed literal t3.json only, preserving the previously selected root's
    // spelling. Do not normalize a root containing symlink components into
    // another path or increase the generic 64 KiB search/read capability.
    internal static Task<(ProjectConfigStatus Status, byte[]? Bytes)> ReadProjectConfigAsync(string root,
        CancellationToken token) => ReadFixedProjectMetadataAsync(root, projectConfig: true, token);

    // The additional mode has one fixed root .gitmodules name. There is no
    // arbitrary path/filename parameter or linked metadata fallback.
    internal static Task<(ProjectConfigStatus Status, byte[]? Bytes)> ReadProjectGitmodulesAsync(string root,
        CancellationToken token) => ReadFixedProjectMetadataAsync(root, projectConfig: false, token);

    // Workspace discovery may pass a single enumerated root basename from
    // this recognized editor metadata class only; the helper independently
    // validates it and uses the strict single-link same-mount read policy.
    internal static bool IsCodeWorkspaceName(string name)
    {
        try
        {
            return name.EndsWith(".code-workspace", StringComparison.Ordinal) && StrictUtf8.GetByteCount(name) <= 255 &&
                !name.Any(c => c is '/' or '\\' or '\uFFFD' || char.IsControl(c));
        }
        catch (EncoderFallbackException) { return false; }
    }

    internal static Task<(ProjectConfigStatus Status, byte[]? Bytes)> ReadProjectWorkspaceAsync(string root,
        string name, CancellationToken token) => IsCodeWorkspaceName(name)
        ? ReadFixedProjectMetadataAsync(root, projectConfig: false, token, name)
        : Task.FromResult<(ProjectConfigStatus, byte[]?)>((ProjectConfigStatus.Refused, null));

    // Narrow metadata-only disposition for the newly recognized leading-space
    // relative workspace directory, never a generic path/content read. The
    // native observer independently repeats all constraints and named walk.
    internal static async Task<bool?> ObserveLeadingWorkspaceFolderAsync(string root, string relative,
        CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (!IsSupported || !Path.IsPathFullyQualified(root) || root.StartsWith("//", StringComparison.Ordinal) ||
                root.Any(char.IsControl) || StrictUtf8.GetByteCount(root) > MaxPathBytes ||
                relative.Length == 0 || relative[0] != ' ' || char.IsWhiteSpace(relative[^1]) ||
                StrictUtf8.GetByteCount(relative) > MaxPathBytes)
                return null;
            var parts = relative.Split('/');
            if (parts.Length > 16 || parts.Any(part => part.Length == 0 || part is "." or ".." ||
                part.Equals(".git", StringComparison.OrdinalIgnoreCase) || StrictUtf8.GetByteCount(part) > 255 ||
                part.Any(c => c is '\\' or '\uFFFD' || char.IsControl(c)))) return null;
            using var helper = Start("--observe-workspace-leading-space-folder", root, relative);
            try
            {
                await helper.WaitForExitAsync(token).ConfigureAwait(false);
                return helper.ExitCode switch { 0 => false, 10 => true, _ => null };
            }
            finally { Stop(helper); }
        }
        catch (Exception error) when (IsUnavailable(error) || error is OperationCanceledException)
        { return null; }
    }

    private static async Task<(ProjectConfigStatus Status, byte[]? Bytes)> ReadFixedProjectMetadataAsync(string root,
        bool projectConfig, CancellationToken token, string? workspaceName = null)
    {
        const int maximum = 128 * 1024;
        token.ThrowIfCancellationRequested();
        try
        {
            if (!Path.IsPathFullyQualified(root) || root.StartsWith("//", StringComparison.Ordinal) ||
                root.Any(char.IsControl) || StrictUtf8.GetByteCount(root) > MaxPathBytes)
                return (ProjectConfigStatus.Refused, null);
            if (!IsSupported)
                return (projectConfig ? await ProbeProjectConfigAbsenceAsync(root, token).ConfigureAwait(false) :
                    ProjectConfigStatus.Unavailable, null);
            using var helper = workspaceName is null
                ? Start(projectConfig ? "--read-project-config" : "--read-project-gitmodules", root)
                : Start("--read-project-workspace", root, workspaceName);
            try
            {
                var bytes = new byte[maximum + 1];
                var used = 0;
                while (used < bytes.Length)
                {
                    var count = await helper.StandardOutput.BaseStream.ReadAsync(bytes.AsMemory(used), token)
                        .ConfigureAwait(false);
                    if (count == 0) break;
                    used += count;
                }
                if (used > maximum) return (ProjectConfigStatus.TooLarge, null);
                await helper.WaitForExitAsync(token).ConfigureAwait(false);
                return helper.ExitCode switch
                {
                    0 => (ProjectConfigStatus.Read, bytes[..used]),
                    2 when used == 0 && projectConfig => (await ProbeProjectConfigAbsenceAsync(root, token).ConfigureAwait(false), null),
                    6 when used == 0 => (ProjectConfigStatus.Absent, null),
                    7 when used == 0 => (ProjectConfigStatus.TooLarge, null),
                    8 when used == 0 => (ProjectConfigStatus.Special, null),
                    9 when used == 0 => (ProjectConfigStatus.Refused, null),
                    _ => (ProjectConfigStatus.Unavailable, null)
                };
            }
            finally { Stop(helper); }
        }
        catch (Exception error) when (IsUnavailable(error)) { return (ProjectConfigStatus.Unavailable, null); }
    }

    private static string? SafeRoot(string root)
    {
        try
        {
            if (!Path.IsPathFullyQualified(root) || root.StartsWith("//", StringComparison.Ordinal) || root.Any(char.IsControl))
                return null;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            return full == Path.GetPathRoot(full) || StrictUtf8.GetByteCount(full) > MaxPathBytes ||
                !LocalPdfPreviewSource.IsLocalMount(full) ? null : full;
        }
        catch (Exception error) when (IsUnavailable(error)) { return null; }
    }

    // Recognize only a single leading *.ext constraint with a literal payload.
    // Other query shapes still go through the original literal matcher as typed.
    private static string? TakeLiteralExtension(ref string query)
    {
        if (!query.StartsWith("*.", StringComparison.Ordinal)) return null;
        var separator = query.IndexOf(' ');
        if (separator is < 3 or > 18) return null;
        foreach (var c in query.AsSpan(2, separator - 2))
            if (!char.IsAsciiLetterOrDigit(c)) return null;

        var payload = query.AsSpan(separator).TrimStart();
        if (payload.IsEmpty) return null;
        var tokenStart = true;
        for (var index = 0; index < payload.Length; index++)
        {
            var c = payload[index];
            if (c is '*' or '?' or '{' or '}' or '/' or '\\' ||
                (tokenStart && (c == '!' || payload[index..].StartsWith("type:", StringComparison.OrdinalIgnoreCase))))
                return null;
            tokenStart = char.IsWhiteSpace(c);
        }

        var extension = query[1..separator];
        query = payload.ToString();
        return extension;
    }

    private static bool SafeRelative(string relative) => relative.Length != 0 && relative[0] != '/' &&
        !relative.Any(ch => char.IsControl(ch) || ch == '\\') &&
        relative.Split('/').All(name => name is not ("" or "." or "..") &&
            !string.Equals(name, ".git", StringComparison.OrdinalIgnoreCase)) &&
        StrictUtf8.GetByteCount(relative) <= MaxPathBytes;

    private static string? Decode(ReadOnlySpan<byte> bytes, string relativePath)
    {
        if (bytes.Contains((byte)0)) return null;
        try
        {
            var text = StrictUtf8.GetString(bytes);
            return text.StartsWith('\uFEFF') ? text[1..] : text;
        }
        catch (DecoderFallbackException)
        {
            // Only recognized source-like files gain the lossy search projection.
            return PreviewFileFormat.Classify(relativePath) is PreviewFileKind.Text or PreviewFileKind.Markdown or
                PreviewFileKind.Html or PreviewFileKind.Mermaid
                ? PreviewTextDecoder.DecodeMalformedUtf8SearchSnapshot(bytes)
                : null;
        }
    }

    private static Process Start(params string[] args)
    {
        var info = new ProcessStartInfo(Helper)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("Cannot invoke workspace search.");
    }

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private static bool IsUnavailable(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or
            System.ComponentModel.Win32Exception or InvalidOperationException;
}
