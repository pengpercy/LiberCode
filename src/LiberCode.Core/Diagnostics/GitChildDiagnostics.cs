using System.Diagnostics;

namespace LiberCode.Core.Diagnostics;

public enum GitChildStage { Started, StartFailed, Exited, Cancelled, Failed }

public readonly record struct GitChildObservation(string Operation, GitChildStage Stage, int? Pid, int? ExitCode);

/// <summary>Optional, lossy diagnostics for direct Git calls, never raw process input or output.</summary>
public static class GitChildDiagnostics
{
    public static event Action<GitChildObservation>? Observed;

    internal static string? Track(ProcessStartInfo start) =>
        Observed is null ? null : Classify(start);

    internal static string? Classify(ProcessStartInfo start)
    {
        var executable = Path.GetFileName(start.FileName);
        if (!string.Equals(executable, "git", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(executable, "git.exe", StringComparison.OrdinalIgnoreCase))
            return null;
        var args = start.ArgumentList;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg is "-c" or "-C" or "--git-dir" or "--work-tree" or "--config-env") { i++; continue; }
            if (arg.StartsWith("-", StringComparison.Ordinal)) continue;
            return arg switch
            {
                "worktree" => i + 1 < args.Count ? args[i + 1] switch
                {
                    "add" => "worktree-add", "list" => "worktree-list", "remove" => "worktree-remove",
                    "prune" => "worktree-prune", "lock" => "worktree-lock", "unlock" => "worktree-unlock",
                    _ => "worktree"
                } : "worktree",
                "status" or "diff" or "rev-parse" or "for-each-ref" or "symbolic-ref" or "log" or "branch" or
                "config" or "remote" or "merge-base" or "cat-file" or "ls-files" or "show" or "check-ignore" or
                "fetch" or "push" or "checkout" or "commit" or "clone" or "maintenance" => arg,
                _ => "other"
            };
        }
        return "other";
    }

    internal static void Publish(string? operation, GitChildStage stage, int? pid = null, int? exitCode = null)
    {
        if (operation is null) return;
        try { Observed?.Invoke(new(operation, stage, pid, exitCode)); }
        catch (Exception) { /* A diagnostic sink cannot interfere with Git. */ }
    }
}
