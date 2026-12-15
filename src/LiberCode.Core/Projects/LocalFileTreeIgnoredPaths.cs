using System.Diagnostics;
using System.Text;

namespace LiberCode.Core.Projects;

/// <summary>Optional Git decoration for one already-enumerated local Files directory.</summary>
public static class LocalFileTreeIgnoredPaths
{
    private const int MaxCandidates = 2048;
    private const int MaxOutputBytes = 4 * 1024 * 1024;
    private const int MaxErrorBytes = 64 * 1024;
    private const int MaxPathBytes = 256 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <returns>Null when the directory cannot be classified. Otherwise, exact relative paths Git ignores.</returns>
    public static async Task<HashSet<string>?> ReadAsync(
        string root, string directory, IReadOnlyList<string> entries, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested || entries.Count > MaxCandidates ||
                !Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(directory) ||
                (OperatingSystem.IsWindows() && (root.StartsWith(@"\\", StringComparison.Ordinal) ||
                    root.StartsWith("//", StringComparison.Ordinal))) || !Ordinary(root, directory: true))
                return null;

            var relativeDirectory = Path.GetRelativePath(root, directory).Replace(Path.DirectorySeparatorChar, '/');
            string[] segments = relativeDirectory == "." ? [] : relativeDirectory.Split('/');
            if (segments.Length > 24 || segments.Any(segment => !ValidSegment(segment))) return null;

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            var ct = deadline.Token;
            var authority = root;
            var gitlinks = await ReadIndexAsync(authority, ct).ConfigureAwait(false);
            if (gitlinks is null) return null;

            var walk = root;
            var fromAuthority = "";
            for (var index = 0; index < segments.Length; index++)
            {
                walk = Path.Combine(walk, segments[index]);
                if (!Ordinary(walk, directory: true)) return null;
                fromAuthority = Join(fromAuthority, segments[index]);
                if (!gitlinks.TryGetValue(fromAuthority, out var isGitlink) || !isGitlink) continue;

                // An ordinary nested clone does not change the parent status rule.
                // Enter a child Git authority only at an exact stage-zero gitlink.
                authority = walk;
                gitlinks = await ReadIndexAsync(authority, ct).ConfigureAwait(false);
                if (gitlinks is null) return null;
                fromAuthority = "";
            }

            var directoryPrefix = string.Join("/", segments);
            var compare = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var trackedChildren = FindTrackedChildren(gitlinks.Keys, fromAuthority, compare);
            var protocolPaths = new Dictionary<string, string>(StringComparer.Ordinal);
            var input = new StringBuilder();
            var inputBytes = 0;
            foreach (var workspacePath in entries)
            {
                if (directoryPrefix.Length != 0 &&
                    !workspacePath.StartsWith(directoryPrefix + "/", compare)) return null;
                var name = directoryPrefix.Length == 0 ? workspacePath : workspacePath[(directoryPrefix.Length + 1)..];
                if (!ValidSegment(name)) continue;
                var gitPath = Join(fromAuthority, name);
                // Compare actual index records, not Git pathspec matching. With
                // --no-index, check-ignore evaluates the literal ignore rules
                // even if a bracketed name resembles another tracked file.
                if (trackedChildren.Contains(name)) continue;
                var protocolPath = "./" + gitPath;
                inputBytes += Utf8.GetByteCount(protocolPath) + 1;
                if (inputBytes > MaxPathBytes || !protocolPaths.TryAdd(protocolPath, workspacePath)) return null;
                input.Append(protocolPath).Append('\0');
            }

            HashSet<string> ignored = new(StringComparer.Ordinal);
            if (input.Length == 0) return ignored;
            var result = await GitAsync(authority, ["check-ignore", "--no-index", "-z", "--stdin"], input.ToString(), ct)
                .ConfigureAwait(false);
            if (result.ExitCode is not (0 or 1) || !TryRecords(result.StdOut, out var paths)) return null;
            foreach (var path in paths)
            {
                if (!protocolPaths.TryGetValue(path, out var candidate) || !ignored.Add(candidate)) return null;
            }
            if ((result.ExitCode == 0) != (ignored.Count != 0)) return null;

            // Only this ordinary, self-contained metadata layout is supported;
            // if it changed while the child was running, do not use its answer.
            if (!SafeMetadata(authority, out _)) return null;
            return ignored;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception or
            InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
    }

    private static HashSet<string> FindTrackedChildren(IEnumerable<string> trackedPaths, string directory,
        StringComparison comparison)
    {
        var prefix = directory.Length == 0 ? "" : directory + "/";
        HashSet<string> children = new(comparison == StringComparison.OrdinalIgnoreCase
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var path in trackedPaths)
        {
            if (!path.StartsWith(prefix, comparison) || path.Length == prefix.Length) continue;
            var slash = path.IndexOf('/', prefix.Length);
            var end = slash >= 0 ? slash : path.Length;
            children.Add(path[prefix.Length..end]);
        }
        return children;
    }

    private static string Join(string prefix, string name) => prefix.Length == 0 ? name : prefix + "/" + name;

    private static bool ValidSegment(string segment) => segment.Length is > 0 and <= 1024 &&
        segment is not ("." or "..") &&
        !segment.Equals(".git", StringComparison.OrdinalIgnoreCase) &&
        !segment.Contains('/') && !segment.Contains('\\') && !segment.Any(char.IsControl);

    private static bool Ordinary(string path, bool directory)
    {
        var attributes = File.GetAttributes(path);
        return (attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
            attributes.HasFlag(FileAttributes.Directory) == directory;
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool SafeMetadata(string authority, out string config)
    {
        var git = Path.Combine(authority, ".git");
        config = Path.Combine(git, "config");
        if (!Ordinary(git, directory: true) || !Ordinary(config, directory: false) ||
            !Ordinary(Path.Combine(git, "HEAD"), directory: false) ||
            !Ordinary(Path.Combine(git, "objects"), directory: true)) return false;

        var index = Path.Combine(git, "index");
        var info = Path.Combine(git, "info");
        var objectInfo = Path.Combine(git, "objects", "info");
        if (Exists(index) && !Ordinary(index, directory: false) ||
            Exists(info) && !Ordinary(info, directory: true) ||
            Exists(objectInfo) && !Ordinary(objectInfo, directory: true)) return false;
        var exclude = Path.Combine(info, "exclude");
        if (Exists(exclude) && !Ordinary(exclude, directory: false)) return false;

        return !Exists(Path.Combine(git, "commondir")) && !Exists(Path.Combine(git, "config.worktree")) &&
            !Exists(Path.Combine(info, "sparse-checkout")) &&
            !Exists(Path.Combine(objectInfo, "alternates")) && !Exists(Path.Combine(objectInfo, "http-alternates")) &&
            !Directory.EnumerateFileSystemEntries(git, "sharedindex.*").Any();
    }

    private static async Task<Dictionary<string, bool>?> ReadIndexAsync(string authority, CancellationToken token)
    {
        if (!SafeMetadata(authority, out var config) || new FileInfo(config).Length > 64 * 1024) return null;
        // Parse the one local config with includes disabled before running a
        // command that would normally load it. Start outside the worktree.
        var keys = await GitAsync(null, ["config", "--file", config, "--no-includes", "--name-only", "-z", "--list"],
            null, token).ConfigureAwait(false);
        if (keys.ExitCode != 0 || !TryRecords(keys.StdOut, out var names) || names.Any(name =>
            name.StartsWith("include.", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("includeif.", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("core.worktree", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("core.splitindex", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("core.sparsecheckout", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("index.sparse", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("extensions.", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".promisor", StringComparison.OrdinalIgnoreCase))) return null;

        var response = await GitAsync(authority, ["ls-files", "--stage", "--sparse", "-z"], null, token)
            .ConfigureAwait(false);
        if (response.ExitCode != 0 || !TryRecords(response.StdOut, out var lines)) return null;

        Dictionary<string, bool> records = new(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0 || tab == line.Length - 1) return null;
            var header = line[..tab].Split(' ');
            if (header.Length != 3 || header[0] is not ("100644" or "100755" or "120000" or "160000") ||
                header[1].Length is not (40 or 64) || !header[1].All(char.IsAsciiHexDigit) ||
                header[2] is not ("0" or "1" or "2" or "3")) return null;
            var path = line[(tab + 1)..];
            var gitlink = header[0] == "160000" && header[2] == "0";
            if (!records.TryAdd(path, gitlink) && (gitlink || records[path])) return null;
        }
        return records;
    }

    private static bool TryRecords(string output, out string[] records)
    {
        records = [];
        if (output.Length == 0) return true;
        if (output[^1] != '\0') return false;
        records = output[..^1].Split('\0');
        return records.All(record => record.Length != 0);
    }

    private static Task<(int ExitCode, string StdOut, string StdErr)> GitAsync(
        string? authority, string[] arguments, string? input, CancellationToken token)
    {
        var neutralDirectory = Path.GetPathRoot(AppContext.BaseDirectory) ?? "/";
        var start = new ProcessStartInfo("git") { WorkingDirectory = authority ?? neutralDirectory };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["LC_ALL"] = "C";
        if (authority is not null)
        {
            foreach (var arg in new[] { "--git-dir=" + Path.Combine(authority, ".git"), "--work-tree=" + authority,
                "-c", "core.fsmonitor=false", "-c", "core.untrackedCache=false", "-c",
                OperatingSystem.IsWindows() ? "core.excludesFile=NUL" : "core.excludesFile=/dev/null" })
                start.ArgumentList.Add(arg);
        }
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        return ProjectMachine.RunProcessAsync(start, input, token, Utf8, MaxOutputBytes,
            maximumGitErrorBytes: MaxErrorBytes);
    }
}
