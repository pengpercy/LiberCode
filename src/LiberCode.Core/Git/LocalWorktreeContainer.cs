using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

/// <summary>Read-only recognition of a metadata-and-worktrees folder that is not itself a checkout.</summary>
public static class LocalWorktreeContainer
{
    private const int MaximumGitFileBytes = 8192;

    public static async Task<bool> IsContainerAsync(string directory, CancellationToken token = default)
    {
        if (!Path.IsPathFullyQualified(directory)) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        var probeToken = deadline.Token;
        try
        {
            // Ordinary checkouts with a .git directory don't start any Git process.
            var gitFile = new FileInfo(Path.Combine(directory, ".git"));
            if (!gitFile.Exists || gitFile.LinkTarget is not null || gitFile.Length > MaximumGitFileBytes)
                return false;
            var bytes = new byte[MaximumGitFileBytes + 1];
            await using var stream = new FileStream(gitFile.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, probeToken);
            if (length > MaximumGitFileBytes) return false;
            var contents = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes, 0, length);
            const string prefix = "gitdir: ";
            if (!contents.StartsWith(prefix, StringComparison.Ordinal)) return false;
            // Git removes only line endings; e.g. NBSP is part of a metadata directory name.
            var target = contents[prefix.Length..].TrimEnd('\r', '\n');
            if (target.Length == 0 || target.Contains('\0')) return false;
            var root = PhysicalDirectory(directory);
            var metadata = PhysicalDirectory(Path.GetFullPath(target, Path.GetFullPath(directory)));
            if (root is null || metadata is null || !Inside(root, metadata)) return false;

            var bare = (await GitAsync("rev-parse", "--is-bare-repository"))?.Trim();
            if (bare is not ("true" or "false")) return false;
            if (bare == "false")
            {
                var head = await GitAsync("rev-parse", "--quiet", "--verify", "HEAD^{commit}");
                if (string.IsNullOrWhiteSpace(head)) return false;
                // File.GetAttributes distinguishes a missing index from one inaccessible to this process.
                try { _ = File.GetAttributes(Path.Combine(metadata, "index")); return false; }
                catch (FileNotFoundException) { }
            }

            var raw = await GitAsync("worktree", "list", "--porcelain", "-z");
            if (raw is null)
            {
                // Pre-2.36 Git has a line format; don't guess the meaning of a C-quoted legacy path.
                raw = (await GitAsync("worktree", "list", "--porcelain"))?.Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Replace('\n', '\0');
            }
            if (raw is null) return false;
            foreach (var field in raw.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                         .Where(field => field.StartsWith("worktree ", StringComparison.Ordinal)).Skip(1))
            {
                var checkout = field["worktree ".Length..];
                if (Path.IsPathFullyQualified(checkout) && PhysicalDirectory(checkout) is { } actual && Inside(root, actual))
                    return true;
            }
            return false;

            async Task<string?> GitAsync(params string[] arguments)
            {
                var start = new ProcessStartInfo("git") { WorkingDirectory = root };
                // Select the independently resolved metadata; inherited repository and index variables
                // cannot redirect the read. No hooks, fetch, writes or custom project commands.
                foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                    start.Environment.Remove(key);
                start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
                start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
                start.ArgumentList.Add("--git-dir=" + metadata);
                foreach (var arg in arguments) start.ArgumentList.Add(arg);
                var result = await ProjectMachine.RunProcessAsync(start, null, probeToken);
                return result.ExitCode == 0 ? result.StdOut : null;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or Win32Exception) { return false; }
    }

    private static bool Inside(string root, string child)
    {
        var relative = Path.GetRelativePath(root, child);
        return relative is not ("." or "..") && !Path.IsPathRooted(relative) &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static string? PhysicalDirectory(string path, int depth = 0)
    {
        if (depth >= 32) return null;
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full)!;
        foreach (var segment in full[current.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = new DirectoryInfo(Path.Combine(current, segment));
            if (candidate.LinkTarget is not null)
            {
                if (candidate.ResolveLinkTarget(returnFinalTarget: true) is not { } resolved ||
                    PhysicalDirectory(resolved.FullName, depth + 1) is not { } actual) return null;
                current = actual;
            }
            else
            {
                if (!candidate.Exists) return null;
                current = candidate.FullName;
            }
        }
        return Path.TrimEndingDirectorySeparator(current);
    }
}
