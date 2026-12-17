using System.Security.Cryptography;
using static LiberCode.Core.Git.GitInitialCommit;

namespace LiberCode.Core.Git;

public enum GitSelectedCommitStatus { Ready, Unavailable, NoChanges, Stale, IndexBusy, Rejected, Committed, CommittedIndexUnconfirmed, RetryableRejection }

public sealed record GitSelectedCommitResult(GitSelectedCommitStatus Status, GitSelectedCommitPlan? Plan = null);

public sealed class GitSelectedCommitPlan
{
    internal sealed record FileSnapshot(string Path, string? Hash, bool Executable);
    internal GitRollbackExpectation Checkout { get; }
    internal string IndexHash { get; }
    internal IReadOnlyList<FileSnapshot> Snapshots { get; }
    internal int Used;
    public IReadOnlyList<string> Paths { get; }
    public string Branch => Checkout.BranchReference;
    public string Message { get; }

    internal GitSelectedCommitPlan(GitRollbackExpectation checkout, string indexHash, string message, IReadOnlyList<FileSnapshot> files)
    {
        Checkout = checkout;
        IndexHash = indexHash;
        Message = message;
        Snapshots = files;
        Paths = Array.AsReadOnly(files.Select(file => file.Path).ToArray());
    }

    public bool MatchesSnapshot(GitSelectedCommitPlan prior) =>
        Checkout == prior.Checkout && IndexHash == prior.IndexHash && Snapshots.SequenceEqual(prior.Snapshots);

    public GitSelectedCommitPlan? Select(IReadOnlyList<string> paths, string message)
    {
        var chosen = paths.ToHashSet(StringComparer.Ordinal);
        if (chosen.Count == 0 || !ValidMessage(message)) return null;
        var files = Snapshots.Where(file => chosen.Contains(file.Path)).ToArray();
        return files.Length == chosen.Count ? new(Checkout, IndexHash, message, files) : null;
    }
}

/// <summary>Commits selected worktree files locally without resolving or resetting unrelated index entries.</summary>
public sealed class GitSelectedCommit
{
    private const long Limit = 32L * 1024 * 1024;
    private const int MaximumFiles = 256;
    private readonly GitRollbackPreflight _identity = new();

    public async Task<GitSelectedCommitResult> PrepareAsync(string workingDirectory, string message,
        IReadOnlyList<string>? paths = null, CancellationToken token = default)
    {
        if (!ValidMessage(message)) return new(GitSelectedCommitStatus.Unavailable);
        try
        {
            if (await _identity.CaptureCurrentAsync(workingDirectory, token) is not { } identity ||
                identity.DirectoryIdentity is not { } directory)
                return new(GitSelectedCommitStatus.Unavailable);
            if (GitCommitPreparation.HasOperationInProgress(directory.WorktreeDirectoryPath))
                return new(GitSelectedCommitStatus.Unavailable);
            var index = Path.Combine(directory.WorktreeDirectoryPath, "index");
            if (File.Exists(index + ".lock")) return new(GitSelectedCommitStatus.IndexBusy);
            if (!await IsOrdinaryIndexAsync(identity, index, token) || await HashAsync(index, token) is not { } hash)
                return new(GitSelectedCommitStatus.Unavailable);

            var observed = await ReadPathsAsync(identity, paths, token);
            if (observed is null) return new(GitSelectedCommitStatus.Unavailable);
            if (observed.Length == 0) return new(GitSelectedCommitStatus.NoChanges);
            if (observed.Length > MaximumFiles || paths is not null &&
                observed.Length != paths.Distinct(StringComparer.Ordinal).Count() ||
                await ReadFilesAsync(identity.CheckoutRoot, observed, token) is not { } files)
                return new(GitSelectedCommitStatus.Unavailable);
            if (await _identity.CaptureCurrentAsync(identity.CheckoutRoot, token) != identity ||
                GitCommitPreparation.HasOperationInProgress(directory.WorktreeDirectoryPath) ||
                File.Exists(index + ".lock") || await HashAsync(index, token) != hash)
                return new(GitSelectedCommitStatus.Stale);
            return new(GitSelectedCommitStatus.Ready, new(identity, hash, message, files));
        }
        catch (Exception error) when (Expected(error)) { return new(GitSelectedCommitStatus.Unavailable); }
    }

    public async Task<GitSelectedCommitStatus> ExecuteAsync(GitSelectedCommitPlan plan, Func<bool> isCurrent,
        CancellationToken token = default)
    {
        if (Interlocked.Exchange(ref plan.Used, 1) != 0 || !isCurrent() ||
            plan.Checkout.DirectoryIdentity is not { } directory)
            return GitSelectedCommitStatus.Stale;
        var root = plan.Checkout.CheckoutRoot;
        var admin = directory.WorktreeDirectoryPath;
        var index = Path.Combine(admin, "index");
        var lockPath = index + ".lock";
        var published = false;
        var installed = false;
        async Task<bool> StillCurrent() => isCurrent() &&
            !GitCommitPreparation.HasOperationInProgress(admin) &&
            await _identity.CaptureCurrentAsync(root, token) == plan.Checkout &&
            await GitCommitPreparation.IsRegularFileAsync(index, token) &&
            await HashAsync(index, token) == plan.IndexHash;
        try
        {
            if (!await StillCurrent() || !await IsOrdinaryIndexAsync(plan.Checkout, index, token))
                return GitSelectedCommitStatus.Stale;
            FileStream indexLock;
            try { indexLock = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (IOException) when (File.Exists(lockPath)) { return GitSelectedCommitStatus.IndexBusy; }
            try
            {
                if (!await StillCurrent() || !await FilesMatchAsync(plan, token) ||
                    await ReadPathsAsync(plan.Checkout, plan.Paths, token) is not { } eligible)
                    return GitSelectedCommitStatus.Stale;
                if (eligible.Length == 0) return GitSelectedCommitStatus.NoChanges;
                var scratch = Directory.CreateTempSubdirectory("libercode-selected-commit-");
                var scratchPath = scratch.FullName;
                var privateIndex = Path.Combine(scratchPath, "index");
                var transactionRef = "refs/libercode/selected/" + Guid.NewGuid().ToString("N");
                var parent = plan.Checkout.Tip;
                var refCreated = false;
                string? transactionTip = null;
                try
                {
                    await File.WriteAllTextAsync(Path.Combine(scratchPath, "commondir"), plan.Checkout.CommonGitDirectory + "\n", token);
                    await File.WriteAllTextAsync(Path.Combine(scratchPath, "HEAD"), "ref: " + transactionRef + "\n", token);
                    if ((await GitAsync(root, ["update-ref", transactionRef, parent, new string('0', parent.Length)], token)).ExitCode != 0)
                        return GitSelectedCommitStatus.Stale;
                    refCreated = true;
                    File.Copy(index, privateIndex);
                    File.SetLastWriteTimeUtc(privateIndex, File.GetLastWriteTimeUtc(index));
                    if (await HashAsync(privateIndex, token) != plan.IndexHash) return GitSelectedCommitStatus.Stale;

                    var selection = plan.Paths.ToHashSet(StringComparer.Ordinal);
                    var before = await IndexEntriesAsync(root, token, scratchPath);
                    if (before is null || before.Any(entry => selection.Contains(entry.Path) && entry.Stage != "0"))
                        return GitSelectedCommitStatus.Stale;
                    var stage = await GitAsync(root, ["--literal-pathspecs", "add", "-A", "--", .. plan.Paths], token, scratchPath);
                    if (stage.ExitCode != 0 || !await StillCurrent() || !await FilesMatchAsync(plan, token))
                        return GitSelectedCommitStatus.Stale;
                    var staged = await GitAsync(root,
                        ["--literal-pathspecs", "diff", "--cached", "--quiet", "--no-ext-diff", "--no-textconv", parent, "--", .. plan.Paths],
                        token, scratchPath);
                    if (staged.ExitCode == 0) return GitSelectedCommitStatus.NoChanges;
                    if (staged.ExitCode != 1) return GitSelectedCommitStatus.Rejected;

                    // A normal Git commit runs the user's hooks. The scratch
                    // ref is not the real branch until both tree and index pass.
                    var result = await GitAsync(root,
                        ["--literal-pathspecs", "commit", "--only", "-m", plan.Message, "--", .. plan.Paths], token, scratchPath);
                    transactionTip = await OutputAsync(root, ["rev-parse", "--verify", transactionRef], CancellationToken.None);
                    if (result.ExitCode != 0 && transactionTip == parent && await StillCurrent() &&
                        (await GitAsync(root, ["update-ref", "-d", transactionRef, parent], token)).ExitCode == 0)
                    {
                        refCreated = false;
                        return GitSelectedCommitStatus.RetryableRejection;
                    }
                    if (result.ExitCode != 0 || !IsObjectId(transactionTip) || transactionTip == parent)
                        return GitSelectedCommitStatus.Rejected;
                    var commit = transactionTip!;
                    var changed = await GitAsync(root, ["diff-tree", "--no-commit-id", "--no-renames", "--name-only", "-z", "-r",
                        parent, commit, "--"], token);
                    var after = await IndexEntriesAsync(root, token, scratchPath);
                    var tree = await GitAsync(root,
                        ["--literal-pathspecs", "ls-tree", "-r", "-z", "--full-tree", commit, "--", .. plan.Paths], token);
                    var unselected = before.Where(entry => !selection.Contains(entry.Path)).ToArray();
                    if (await OutputAsync(root, ["rev-list", "--parents", "-1", commit], token) != $"{commit} {parent}" ||
                        changed.ExitCode != 0 || SplitNul(changed.StdOut) is not { Length: > 0 } changedPaths ||
                        changedPaths.Any(path => !selection.Contains(path)) || after is null ||
                        !unselected.SequenceEqual(after.Where(entry => !selection.Contains(entry.Path))) ||
                        tree.ExitCode != 0 || ReadSelectedTree(tree.StdOut, selection) is not { } selectedTree ||
                        !await StillCurrent())
                        return GitSelectedCommitStatus.Rejected;

                    // Git commit --only gives its hooks a separate commit index.
                    // If a hook stages formatting for a selected file, that blob
                    // reaches the commit but not necessarily our outer scratch
                    // index. Copy only verified selected entries from that tree.
                    if (!SameSelectedIndex(after, selection, selectedTree))
                    {
                        var zero = new string('0', commit.Length);
                        var updates = string.Concat(plan.Paths.Select(path => $"0 {zero}\t{path}\0")) +
                            string.Concat(selectedTree.Select(entry => $"{entry.Mode} {entry.ObjectId}\t{entry.Path}\0"));
                        if ((await GitAsync(root, ["update-index", "-z", "--index-info"], token, scratchPath, input: updates)).ExitCode != 0 ||
                            await IndexEntriesAsync(root, token, scratchPath) is not { } synced ||
                            !unselected.SequenceEqual(synced.Where(entry => !selection.Contains(entry.Path))) ||
                            !SameSelectedIndex(synced, selection, selectedTree))
                            return GitSelectedCommitStatus.Rejected;
                    }

                    await using (var preparedIndex = File.OpenRead(privateIndex))
                        await preparedIndex.CopyToAsync(indexLock, token);
                    await indexLock.FlushAsync(token);
                    if (!await StillCurrent()) return GitSelectedCommitStatus.Stale;
                    token.ThrowIfCancellationRequested();
                    var publish = await GitAsync(root, ["update-ref", plan.Branch, commit, parent], CancellationToken.None);
                    if (publish.ExitCode != 0) return GitSelectedCommitStatus.Stale;
                    published = true;
                    indexLock.Dispose();
                    File.Move(lockPath, index, overwrite: true);
                    installed = true;
                    return GitSelectedCommitStatus.Committed;
                }
                finally
                {
                    try
                    {
                        if (refCreated)
                        {
                            transactionTip ??= await OutputAsync(root, ["rev-parse", "--verify", transactionRef], CancellationToken.None);
                            if (IsObjectId(transactionTip))
                                await GitAsync(root, ["update-ref", "-d", transactionRef, transactionTip!], CancellationToken.None);
                        }
                    }
                    catch (Exception error) when (Expected(error)) { }
                    DeleteBestEffort(() => scratch.Delete(recursive: true));
                }
            }
            finally
            {
                indexLock.Dispose();
                if (!installed) DeleteBestEffort(() => File.Delete(lockPath));
            }
        }
        catch (Exception error) when (Expected(error))
        {
            return published ? GitSelectedCommitStatus.CommittedIndexUnconfirmed : GitSelectedCommitStatus.Rejected;
        }
    }

    private static async Task<string[]?> ReadPathsAsync(GitRollbackExpectation checkout, IReadOnlyList<string>? paths, CancellationToken token)
    {
        if (paths is { Count: 0 } || paths is { Count: > MaximumFiles } ||
            paths is not null && paths.Any(path => !SafePath(path))) return paths is { Count: 0 } ? [] : null;
        var root = checkout.CheckoutRoot;
        var scope = paths?.Distinct(StringComparer.Ordinal).ToArray() ?? [];
        var conflicted = await GitAsync(root, ["--literal-pathspecs", "ls-files", "--unmerged", "-z", "--", .. scope], token);
        var conflicts = ParseIndex(conflicted);
        if (conflicts is null || paths is not null && conflicts.Length != 0) return null;
        var excluded = conflicts.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        var tracked = await GitAsync(root, ["--literal-pathspecs", "diff", "--name-only", "-z", "--no-renames", "--no-ext-diff",
            "--no-textconv", "--no-relative", checkout.Tip, "--", .. scope], token);
        var others = await GitAsync(root, ["--literal-pathspecs", "ls-files", "--others", "--exclude-standard", "-z", "--", .. scope], token);
        if (tracked.ExitCode != 0 || others.ExitCode != 0 || SplitNul(tracked.StdOut) is not { } trackedPaths ||
            SplitNul(others.StdOut) is not { } untrackedPaths) return null;
        var candidates = trackedPaths.Concat(untrackedPaths).Where(path => !excluded.Contains(path)).Distinct(StringComparer.Ordinal);
        return candidates.Where(path => SafePath(path) && (paths is null || scope.Contains(path, StringComparer.Ordinal)))
            .Order(StringComparer.Ordinal).ToArray();
    }

    private static async Task<bool> IsOrdinaryIndexAsync(GitRollbackExpectation checkout, string index, CancellationToken token)
    {
        if (!await GitCommitPreparation.IsRegularFileAsync(index, token)) return false;
        var root = checkout.CheckoutRoot;
        if ((await GitAsync(root, ["config", "--get-regexp", @"^filter\..*\.(clean|process)$"], token)).ExitCode != 1)
            return false;
        foreach (var key in new[] { "extensions.worktreeConfig", "core.sparseCheckout" })
        {
            var setting = await GitAsync(root, ["config", "--type=bool", "--get", key], token);
            if (setting.ExitCode != 1 && (setting.ExitCode != 0 || setting.StdOut.Trim() != "false")) return false;
        }
        return await OutputAsync(root, ["rev-parse", "--shared-index-path"], token) == "";
    }

    private static async Task<string?> HashAsync(string path, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        return stream.Length is > 0 and <= Limit ? Convert.ToHexString(await SHA256.HashDataAsync(stream, token)) : null;
    }

    private static bool SafePath(string path) => !string.IsNullOrEmpty(path) && path.Split('/').All(part =>
        part is not ("" or "." or "..") && !part.Equals(".git", StringComparison.OrdinalIgnoreCase) &&
        !part.Contains('\\') && !part.Contains(':') && !part.Any(char.IsControl));

    private static async Task<IReadOnlyList<GitSelectedCommitPlan.FileSnapshot>?> ReadFilesAsync(
        string root, IReadOnlyList<string> paths, CancellationToken token)
    {
        var files = new List<GitSelectedCommitPlan.FileSnapshot>();
        long bytes = 0;
        foreach (var path in paths)
        {
            if (!SafePath(path)) return null;
            var parts = path.Split('/');
            var full = root;
            FileAttributes attributes = default;
            var missing = false;
            for (var i = 0; i < parts.Length; i++)
            {
                full = Path.Combine(full, parts[i]);
                try { attributes = File.GetAttributes(full); }
                catch (FileNotFoundException) { missing = true; break; }
                catch (DirectoryNotFoundException) { missing = true; break; }
                if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                    attributes.HasFlag(FileAttributes.Directory) != (i < parts.Length - 1)) return null;
            }
            if (missing) { files.Add(new(path, null, false)); continue; }
            if (!await GitCommitPreparation.IsRegularFileAsync(full, token)) return null;
            using var stream = File.OpenRead(full);
            bytes += stream.Length;
            if (bytes > Limit) return null;
            var executable = !OperatingSystem.IsWindows() && File.GetUnixFileMode(full).HasFlag(UnixFileMode.UserExecute);
            files.Add(new(path, Convert.ToHexString(await SHA256.HashDataAsync(stream, token)), executable));
        }
        return files.AsReadOnly();
    }

    private static async Task<bool> FilesMatchAsync(GitSelectedCommitPlan plan, CancellationToken token) =>
        await ReadFilesAsync(plan.Checkout.CheckoutRoot, plan.Paths, token) is { } current && current.SequenceEqual(plan.Snapshots);

    private sealed record IndexEntry(string Path, string Mode, string ObjectId, string Stage);

    private static async Task<IndexEntry[]?> IndexEntriesAsync(string root, CancellationToken token, string scratch) =>
        ParseIndex(await GitAsync(root, ["ls-files", "--stage", "-z"], token, scratch));

    private static string[]? SplitNul(string raw) => raw.Length == 0 ? [] :
        raw.Length > Limit || raw[^1] != '\0' || raw.Contains('\uFFFD') ? null :
        raw[..^1].Split('\0');

    private static IndexEntry[]? ParseIndex((int ExitCode, string StdOut, string StdErr) result)
    {
        if (result.ExitCode != 0 || SplitNul(result.StdOut) is not { } rows) return null;
        var entries = new List<IndexEntry>();
        foreach (var row in rows)
        {
            var tab = row.IndexOf('\t');
            if (tab < 0 || row[..tab].Split(' ') is not [var mode, var id, var stage] || !IsObjectId(id)) return null;
            entries.Add(new(row[(tab + 1)..], mode, id, stage));
        }
        return entries.ToArray();
    }

    private static IndexEntry[]? ReadSelectedTree(string rawTree, HashSet<string> selection)
    {
        if (SplitNul(rawTree) is not { } rows) return null;
        var tree = new List<IndexEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var tab = row.IndexOf('\t');
            if (tab < 0 || row[..tab].Split(' ') is not [var mode, "blob", var id] ||
                mode is not ("100644" or "100755") || !IsObjectId(id)) return null;
            var path = row[(tab + 1)..];
            if (!selection.Contains(path) || !seen.Add(path)) return null;
            tree.Add(new(path, mode, id, "0"));
        }
        return tree.OrderBy(entry => entry.Path, StringComparer.Ordinal).ToArray();
    }

    private static bool SameSelectedIndex(IEnumerable<IndexEntry> entries, HashSet<string> selection, IndexEntry[] tree) =>
        tree.SequenceEqual(entries.Where(entry => selection.Contains(entry.Path)).OrderBy(entry => entry.Path, StringComparer.Ordinal));

    private static void DeleteBestEffort(Action delete)
    {
        try { delete(); }
        catch (Exception error) when (Expected(error)) { }
    }
}
