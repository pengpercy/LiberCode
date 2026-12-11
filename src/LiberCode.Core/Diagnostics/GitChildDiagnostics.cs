using System.Diagnostics;

namespace LiberCode.Core.Diagnostics;

public enum GitChildStage { Started, StartFailed, Exited, Cancelled, Failed }

public readonly record struct GitChildObservation(string Operation, GitChildStage Stage, int? Pid, int? ExitCode)
{
    // Monotonic time from the launch attempt through the terminal observation.
    // A Started observation intentionally has no elapsed time.
    public long? ElapsedMicroseconds { get; init; }
}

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
            if (arg.StartsWith("-", StringComparison.Ordinal))
            {
                var equals = arg.IndexOf('=');
                var option = equals < 0 ? arg : arg[..equals];
                if (arg is "-c" or "-C")
                {
                    if (++i >= args.Count) return "other";
                    continue;
                }
                if (option is "--git-dir" or "--work-tree" or "--namespace" or "--config-env" or
                    "--attr-source" or "--shallow-file" or "--super-prefix")
                {
                    if (equals < 0 && ++i >= args.Count) return "other";
                    continue;
                }
                // Bare --exec-path prints Git's path and exits; only the explicit
                // --exec-path=<path> form can precede a command.
                if (option == "--exec-path" && equals >= 0) continue;
                if (arg is "-p" or "-P" or "--paginate" or "--no-pager" or "--no-replace-objects" or "--no-lazy-fetch" or
                    "--no-optional-locks" or "--no-advice" or "--bare" or "--literal-pathspecs" or "--glob-pathspecs" or
                    "--noglob-pathspecs" or "--icase-pathspecs") continue;
                // Unknown options may consume a value, and top-level --help /
                // --version do not dispatch a subcommand. Never scan past them.
                return "other";
            }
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

    internal static void Publish(string? operation, GitChildStage stage, int? pid = null, int? exitCode = null,
        long? elapsedMicroseconds = null)
    {
        if (operation is null || Observed is not { } sinks) return;
        var observation = new GitChildObservation(operation, stage, pid, exitCode) { ElapsedMicroseconds = elapsedMicroseconds };
        foreach (Action<GitChildObservation> sink in sinks.GetInvocationList())
        {
            try { sink(observation); }
            catch (Exception) { /* A diagnostic sink cannot interfere with Git or the other sinks. */ }
        }
    }
}
