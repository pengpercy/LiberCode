using System.Diagnostics;
using System.Security.Cryptography;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

public enum GitInitialCommitStatus { Ready, Unavailable, NoFiles, Stale, IndexBusy, Failed, Committed, CommittedIndexUnconfirmed }

public sealed record GitInitialCommitResult(GitInitialCommitStatus Status, GitInitialCommitPlan? Plan = null);

public sealed class GitInitialCommitPlan
{
    internal sealed record CheckoutIdentity(string Root, string GitDirectory, string Branch, string RootId, string GitDirectoryId);
    internal sealed record InputFile(string Path, string Hash, bool Executable);
    internal CheckoutIdentity Identity { get; }
    internal IReadOnlyList<InputFile> Inputs { get; }
    public IReadOnlyList<string> Paths { get; }
    public string Branch => Identity.Branch;
    public string Message { get; }
    internal int Used;

    public GitInitialCommitPlan? Select(IReadOnlyList<string> paths, string message)
    {
        if (!GitInitialCommit.ValidMessage(message)) return null;
        var requested = paths.ToHashSet(StringComparer.Ordinal);
        if (requested.Count == 0) return null;
        var selected = Inputs.Where(input => requested.Contains(input.Path)).ToArray();
        return selected.Length == requested.Count ? new(Identity, message, selected) : null;
    }

    internal GitInitialCommitPlan(CheckoutIdentity identity, string message, IReadOnlyList<InputFile> inputs)
    {
        Identity = identity;
        Message = message;
        Inputs = inputs;
        Paths = Array.AsReadOnly(inputs.Select(f => f.Path).ToArray());
    }
}

/// <summary>Local first commit for a standalone checkout with no existing staging index.</summary>
public sealed class GitInitialCommit
{
    private const int MaximumFiles = 256;
    private const long MaximumBytes = 32L * 1024 * 1024;

    public async Task<GitInitialCommitResult> PrepareAsync(string checkout, string message,
        IReadOnlyList<string>? paths, CancellationToken token = default)
    {
        if (!ValidMessage(message)) return new(GitInitialCommitStatus.Unavailable);
        try
        {
            var identity = await ReadIdentityAsync(checkout, token);
            if (identity is null || HasIndex(identity)) return new(GitInitialCommitStatus.Unavailable);
            var eligible = await ListUntrackedAsync(identity, token);
            if (eligible is null) return new(GitInitialCommitStatus.Unavailable);
            var selected = (paths ?? eligible).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (selected.Length == 0) return new(GitInitialCommitStatus.NoFiles);
            if (selected.Length > MaximumFiles || selected.Any(p => !eligible.Contains(p, StringComparer.Ordinal)))
                return new(GitInitialCommitStatus.Unavailable);
            if (await ReadInputsAsync(identity, selected, token) is not { } inputs ||
                await ReadIdentityAsync(checkout, token) != identity || HasIndex(identity))
                return new(GitInitialCommitStatus.Stale);
            return new(GitInitialCommitStatus.Ready, new(identity, message, inputs));
        }
        catch (Exception error) when (Expected(error)) { return new(GitInitialCommitStatus.Unavailable); }
    }

    public async Task<GitInitialCommitStatus> ExecuteAsync(GitInitialCommitPlan plan, Func<bool> isCurrent,
        CancellationToken token = default)
    {
        if (Interlocked.Exchange(ref plan.Used, 1) != 0) return GitInitialCommitStatus.Stale;
        var identity = plan.Identity;
        var index = Path.Combine(identity.GitDirectory, "index");
        var lockPath = index + ".lock";
        var published = false;
        try
        {
            if (!isCurrent() || await ReadIdentityAsync(identity.Root, token) != identity)
                return GitInitialCommitStatus.Stale;
            FileStream indexLock;
            try { indexLock = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (IOException) when (File.Exists(lockPath)) { return GitInitialCommitStatus.IndexBusy; }
            var moved = false;
            try
            {
                if (File.Exists(index) || !await VerifyInputsAsync(plan, token)) return GitInitialCommitStatus.Stale;
                var scratch = Directory.CreateTempSubdirectory("libercode-initial-commit-");
                var transaction = "refs/libercode/initial/" + Guid.NewGuid().ToString("N");
                string? commit = null;
                try
                {
                    await File.WriteAllTextAsync(Path.Combine(scratch.FullName, "commondir"), identity.GitDirectory + "\n", token);
                    await File.WriteAllTextAsync(Path.Combine(scratch.FullName, "HEAD"), "ref: " + transaction + "\n", token);
                    var gitDirectory = scratch.FullName;
                    var run = await GitAsync(identity.Root, ["--literal-pathspecs", "add", "--", .. plan.Paths], token, gitDirectory);
                    if (run.ExitCode != 0 || !await VerifyInputsAsync(plan, token)) return GitInitialCommitStatus.Stale;
                    var tree = await OutputAsync(identity.Root, ["write-tree"], token, gitDirectory);
                    if (!IsObjectId(tree) || !isCurrent()) return GitInitialCommitStatus.Stale;

                    // Run normal Git hooks, identity checks and signing against the private HEAD/index.
                    // Unreviewed hook changes never get assigned to the actual checked-out branch.
                    run = await GitAsync(identity.Root, ["commit", "-m", plan.Message], token, gitDirectory);
                    commit = await OutputAsync(identity.Root, ["rev-parse", "--verify", transaction], CancellationToken.None);
                    if (run.ExitCode != 0 || !IsObjectId(commit)) return GitInitialCommitStatus.Failed;
                    if (await OutputAsync(identity.Root, ["rev-list", "--parents", "-1", commit!], token) != commit ||
                        await OutputAsync(identity.Root, ["rev-parse", commit + "^{tree}"], token) != tree ||
                        await OutputAsync(identity.Root, ["write-tree"], token, gitDirectory) != tree ||
                        await ReadIdentityAsync(identity.Root, token) != identity || File.Exists(index) ||
                        !await VerifyInputsAsync(plan, token) || !isCurrent())
                        return GitInitialCommitStatus.Stale;

                    await using (var privateIndex = File.OpenRead(Path.Combine(gitDirectory, "index")))
                        await privateIndex.CopyToAsync(indexLock, token);
                    await indexLock.FlushAsync(token);
                    if (!isCurrent() || await ReadIdentityAsync(identity.Root, token) != identity || File.Exists(index))
                        return GitInitialCommitStatus.Stale;

                    token.ThrowIfCancellationRequested();
                    // Once ref publication begins, complete the paired index install even on cancellation.
                    run = await GitAsync(identity.Root,
                        ["update-ref", identity.Branch, commit!, new string('0', commit!.Length)], CancellationToken.None);
                    if (run.ExitCode != 0) return GitInitialCommitStatus.Stale;
                    published = true;
                    indexLock.Dispose();
                    File.Move(lockPath, index);
                    moved = true;
                    return GitInitialCommitStatus.Committed;
                }
                finally
                {
                    try
                    {
                        commit ??= await OutputAsync(identity.Root, ["rev-parse", "--verify", transaction], CancellationToken.None);
                        if (IsObjectId(commit))
                            await GitAsync(identity.Root, ["update-ref", "-d", transaction, commit!], CancellationToken.None);
                    }
                    catch (Exception error) when (Expected(error)) { }
                    try { scratch.Delete(recursive: true); }
                    catch (Exception error) when (Expected(error)) { }
                }
            }
            finally
            {
                indexLock.Dispose();
                if (!moved)
                {
                    try { File.Delete(lockPath); }
                    catch (Exception error) when (Expected(error)) { }
                }
            }
        }
        catch (Exception error) when (Expected(error))
        {
            return published ? GitInitialCommitStatus.CommittedIndexUnconfirmed : GitInitialCommitStatus.Failed;
        }
    }

    private static async Task<bool> VerifyInputsAsync(GitInitialCommitPlan plan, CancellationToken ct)
    {
        var allowed = await ListUntrackedAsync(plan.Identity, ct);
        return allowed is not null && plan.Paths.All(path => allowed.Contains(path, StringComparer.Ordinal)) &&
            await ReadInputsAsync(plan.Identity, plan.Paths, ct) is { } current && current.SequenceEqual(plan.Inputs);
    }

    private static async Task<GitInitialCommitPlan.CheckoutIdentity?> ReadIdentityAsync(string root, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root) || root.IndexOfAny(['\n', '\r', '\0']) >= 0)
            return null;
        var gitDir = Path.Combine(root, ".git");
        if (!Directory.Exists(gitDir) || (File.GetAttributes(gitDir) & FileAttributes.ReparsePoint) != 0) return null;
        var paths = await OutputAsync(root, ["rev-parse", "--path-format=absolute", "--show-toplevel", "--absolute-git-dir", "--git-common-dir"], ct);
        if (paths is null) return null;
        var parts = paths.Split('\n').Select(p => p.TrimEnd('\r')).ToArray();
        if (parts is not [var actualRoot, var actualGitDirectory, var common] ||
            !ProjectMachine.Local.SamePath(root, actualRoot) || !ProjectMachine.Local.SamePath(gitDir, actualGitDirectory) ||
            !ProjectMachine.Local.SamePath(gitDir, common)) return null;
        var branch = await OutputAsync(root, ["symbolic-ref", "--quiet", "HEAD"], ct);
        if (branch is null || !branch.StartsWith("refs/heads/", StringComparison.Ordinal) ||
            branch.Any(char.IsControl) || (await GitAsync(root, ["show-ref", "--verify", "--quiet", branch], ct)).ExitCode != 1)
            return null;
        if ((await GitAsync(root, ["config", "--get-regexp", @"^filter\..*\.(clean|process)$"], ct)).ExitCode != 1)
            return null;
        var worktreeConfig = await GitAsync(root, ["config", "--type=bool", "--get", "extensions.worktreeConfig"], ct);
        if (worktreeConfig.ExitCode != 1 &&
            (worktreeConfig.ExitCode != 0 || worktreeConfig.StdOut.Trim() != "false")) return null;
        var rootId = await GitRollbackPreflight.ReadDirectoryIdentityAsync(actualRoot, ct);
        var gitId = await GitRollbackPreflight.ReadDirectoryIdentityAsync(actualGitDirectory, ct);
        return rootId is null || gitId is null ? null : new(actualRoot, actualGitDirectory, branch, rootId, gitId);
    }

    private static bool HasIndex(GitInitialCommitPlan.CheckoutIdentity id) =>
        File.Exists(Path.Combine(id.GitDirectory, "index")) || File.Exists(Path.Combine(id.GitDirectory, "index.lock"));

    private static async Task<string[]?> ListUntrackedAsync(GitInitialCommitPlan.CheckoutIdentity id, CancellationToken ct)
    {
        var raw = await GitAsync(id.Root, ["ls-files", "--others", "--exclude-standard", "-z"], ct);
        return raw.ExitCode == 0 && !raw.StdOut.Contains('\uFFFD')
            ? raw.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries) : null;
    }

    private static async Task<IReadOnlyList<GitInitialCommitPlan.InputFile>?> ReadInputsAsync(
        GitInitialCommitPlan.CheckoutIdentity id, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var files = new List<GitInitialCommitPlan.InputFile>(paths.Count);
        long bytes = 0;
        foreach (var path in paths)
        {
            var segments = path.Split('/');
            if (segments.Any(s => s is "" or "." or ".." || s.Contains('\\') || s.Any(char.IsControl))) return null;
            var absolute = id.Root;
            for (var i = 0; i < segments.Length; i++)
            {
                absolute = Path.Combine(absolute, segments[i]);
                var attr = File.GetAttributes(absolute);
                if ((attr & FileAttributes.ReparsePoint) != 0 ||
                    attr.HasFlag(FileAttributes.Directory) != (i < segments.Length - 1)) return null;
            }
            if (!await GitCommitPreparation.IsRegularFileAsync(absolute, ct)) return null;
            using var input = new FileStream(absolute, FileMode.Open, FileAccess.Read, FileShare.Read);
            bytes += input.Length;
            if (bytes > MaximumBytes) return null;
            var executable = !OperatingSystem.IsWindows() && File.GetUnixFileMode(absolute).HasFlag(UnixFileMode.UserExecute);
            files.Add(new(path, Convert.ToHexString(await SHA256.HashDataAsync(input, ct)), executable));
        }
        return files.AsReadOnly();
    }

    internal static async Task<string?> OutputAsync(string checkout, string[] args, CancellationToken ct, string? gitDir = null)
    {
        var raw = await GitAsync(checkout, args, ct, gitDir);
        return raw.ExitCode == 0 ? raw.StdOut.TrimEnd('\r', '\n') : null;
    }

    internal static Task<(int ExitCode, string StdOut, string StdErr)> GitAsync(string checkout,
        string[] args, CancellationToken ct, string? gitDir = null, string? input = null)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = checkout };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        foreach (var value in new[] { "--no-replace-objects", "-c", "core.fsmonitor=false", "-c", "maintenance.auto=false",
            "-c", "core.splitIndex=false", "-c", "index.sparse=false" })
            start.ArgumentList.Add(value);
        if (gitDir is not null)
        {
            start.ArgumentList.Add("--git-dir=" + gitDir);
            start.ArgumentList.Add("--work-tree=" + checkout);
        }
        foreach (var value in args) start.ArgumentList.Add(value);
        return ProjectMachine.RunProcessAsync(start, input, ct);
    }

    internal static bool ValidMessage(string message) => !string.IsNullOrWhiteSpace(message) && message.Length <= 4000 &&
        !message.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'));

    internal static bool IsObjectId(string? id) => id is { Length: 40 or 64 } && id.All(char.IsAsciiHexDigit);
    internal static bool Expected(Exception error) => error is IOException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception;
}
