using System.Diagnostics;
using System.Text;

namespace LiberCode.Core.Git;

public sealed record WorktreeCreationResult(bool Success, string WorktreePath, string BranchName, string? ErrorMessage = null);

public sealed class WorktreeManager
{
    private readonly GitWorkspaceService _git = new();

    public Task<IReadOnlyList<GitWorktreeEntry>> ListAsync(string repoRoot, CancellationToken ct = default) =>
        _git.ListWorktreesAsync(repoRoot, ct);

    public async Task<WorktreeCreationResult> CreateWorktreeAsync(
        string repoRoot,
        string branchName,
        string? baseRef = null,
        string? worktreesRoot = null,
        CancellationToken ct = default)
    {
        var safeBranch = SanitizeBranchSegment(branchName);
        var root = worktreesRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".libercode",
            "worktrees");
        Directory.CreateDirectory(root);

        var targetPath = Path.Combine(root, $"{safeBranch}-{Guid.NewGuid().ToString("N")[..8]}");
        var args = new List<string> { "worktree", "add", "-b", safeBranch, targetPath };
        if (!string.IsNullOrWhiteSpace(baseRef))
            args.Add(baseRef);

        var (code, _, stderr) = await RunGitAsync(repoRoot, args, ct);
        if (code != 0)
            return new WorktreeCreationResult(false, targetPath, safeBranch, stderr.Trim());

        return new WorktreeCreationResult(true, targetPath, safeBranch);
    }

    public async Task<bool> RemoveWorktreeAsync(string repoRoot, string worktreePath, bool force = true, CancellationToken ct = default)
    {
        var args = force
            ? new[] { "worktree", "remove", "--force", worktreePath }
            : new[] { "worktree", "remove", worktreePath };
        var (code, _, _) = await RunGitAsync(repoRoot, args, ct);
        return code == 0;
    }

    private static string SanitizeBranchSegment(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input.Trim())
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_' or '/')
                sb.Append(ch);
            else if (ch == ' ')
                sb.Append('-');
        }
        return sb.Length > 0 ? sb.ToString().Trim('/') : $"wt-{DateTime.UtcNow:yyyyMMddHHmmss}";
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunGitAsync(
        string workingDirectory,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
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

        using var stop = ct.Register(() =>
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return (process.ExitCode, await stdoutTask, await stderrTask);
    }
}
