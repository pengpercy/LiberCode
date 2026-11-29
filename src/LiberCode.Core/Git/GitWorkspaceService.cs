using System.Diagnostics;
using System.Text;

namespace LiberCode.Core.Git;

public sealed record GitDiffSummary(int AddedLines, int RemovedLines, IReadOnlyList<GitChangedFile> Files);

public sealed record GitChangedFile(string Status, string RelativePath, int AddedLines, int RemovedLines);

public sealed record GitWorktreeEntry(string Path, string? Branch, string? HeadSha);

public sealed class GitWorkspaceService
{
    public async Task<string?> GetCurrentBranchAsync(string workingDirectory, CancellationToken ct = default)
    {
        var (code, stdout, _) = await RunGitAsync(workingDirectory, ["rev-parse", "--abbrev-ref", "HEAD"], ct);
        return code == 0 ? stdout.Trim() : null;
    }

    public async Task<GitDiffSummary> GetDiffSummaryAsync(string workingDirectory, CancellationToken ct = default)
    {
        var (code, stdout, _) = await RunGitAsync(workingDirectory, ["diff", "--numstat", "HEAD"], ct);
        if (code != 0)
            return new GitDiffSummary(0, 0, []);

        var files = new List<GitChangedFile>();
        var totalAdded = 0;
        var totalRemoved = 0;

        foreach (var rawLine in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = rawLine.Split('\t');
            if (parts.Length < 3) continue;
            var added = int.TryParse(parts[0], out var a) ? a : 0;
            var removed = int.TryParse(parts[1], out var r) ? r : 0;
            totalAdded += added;
            totalRemoved += removed;
            files.Add(new GitChangedFile("M", parts[2], added, removed));
        }

        return new GitDiffSummary(totalAdded, totalRemoved, files);
    }

    public async Task<IReadOnlyList<string>> ListWorkspaceFilesAsync(string workingDirectory, CancellationToken ct = default)
    {
        var (code, stdout, error) = await RunGitAsync(workingDirectory,
            ["ls-files", "-z", "--cached", "--others", "--exclude-standard"], ct);
        if (code != 0)
            throw new IOException(error.Trim());

        return stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal).OrderBy(path => path, StringComparer.Ordinal).ToArray();
    }

    public async Task<string> GetUnifiedDiffAsync(string workingDirectory, string? relativePath = null, CancellationToken ct = default)
    {
        var args = relativePath is null
            ? new[] { "diff", "HEAD" }
            : new[] { "diff", "HEAD", "--", relativePath };
        var (_, stdout, _) = await RunGitAsync(workingDirectory, args, ct);
        return stdout;
    }

    public async Task<IReadOnlyList<GitWorktreeEntry>> ListWorktreesAsync(string workingDirectory, CancellationToken ct = default)
    {
        var (code, stdout, _) = await RunGitAsync(workingDirectory, ["worktree", "list", "--porcelain"], ct);
        if (code != 0) return [];

        var entries = new List<GitWorktreeEntry>();
        string? path = null;
        string? head = null;
        string? branch = null;

        void Flush()
        {
            if (path is not null)
                entries.Add(new GitWorktreeEntry(path, branch, head));
            path = head = branch = null;
        }

        foreach (var line in stdout.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                Flush();
                continue;
            }
            if (trimmed.StartsWith("worktree ", StringComparison.Ordinal))
                path = trimmed["worktree ".Length..];
            else if (trimmed.StartsWith("HEAD ", StringComparison.Ordinal))
                head = trimmed["HEAD ".Length..];
            else if (trimmed.StartsWith("branch ", StringComparison.Ordinal))
                branch = trimmed["branch ".Length..].Replace("refs/heads/", string.Empty);
        }
        Flush();
        return entries;
    }

    public async Task<string> ReadFileContentAsync(string fullPath, int? startLine = null, int? endLine = null, CancellationToken ct = default)
    {
        if (!File.Exists(fullPath))
            return string.Empty;

        var lines = await File.ReadAllLinesAsync(fullPath, ct);
        if (startLine is null && endLine is null)
            return string.Join('\n', lines);

        var s = Math.Max(1, startLine ?? 1) - 1;
        var e = Math.Min(lines.Length, endLine ?? lines.Length);
        return s >= e ? string.Empty : string.Join('\n', lines[s..e]);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunGitAsync(
        string workingDirectory,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi);
        if (process is null)
            return (-1, string.Empty, "Failed to start git process.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return (process.ExitCode, await stdoutTask, await stderrTask);
    }
}
