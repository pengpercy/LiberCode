using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

public enum WorktreeDiscoveryFailure { NotARepository, Unavailable }
internal enum WorktreeRemovalStatus { Refused, Removed, ModifiedOrUntracked }

public sealed record WorktreeCreationResult(bool Success, string WorktreePath, string BranchName, string? ErrorMessage = null)
{
    public WorktreeDiscoveryFailure? DiscoveryFailure { get; init; }
    public string? ConflictingBranch { get; init; }
}

public sealed class WorktreeManager(ProjectMachine? machine = null)
{
    private readonly ProjectMachine _machine = machine ?? ProjectMachine.Local;
    private readonly GitWorkspaceService _git = new(machine);
    private static readonly WorktreeMutationQueue LocalMutations = new(ProjectWorkspace.PathComparer);

    internal static bool IsLocalRepositoryMutationActive(string commonDirectory) =>
        LocalMutations.IsActive(NormalizeLocalPath(commonDirectory));
    private static readonly IReadOnlyDictionary<string, string> ReadOnlyGitEnvironment =
        new Dictionary<string, string>(StringComparer.Ordinal) { ["GIT_OPTIONAL_LOCKS"] = "0" };

    public Task<IReadOnlyList<GitWorktreeEntry>> ListAsync(string repoRoot, CancellationToken ct = default) =>
        _git.ListCurrentWorktreesAsync(repoRoot, ct);

    public async Task<IReadOnlyList<GitWorktreeEntry>> ListForSettingsAsync(string repoRoot, CancellationToken ct)
    {
        if (_machine.IsRemote) return await _git.ListWorktreesAsync(repoRoot, ct);
        var omitted = new List<GitWorktreeEntry>();
        var current = await _git.ListCurrentWorktreesAsync(repoRoot, ct, omitted);
        // Confirmed missing branches remain visible for recovery, without an openable checkout path.
        var missing = ProjectCheckoutPresentation.ForSettings(omitted, isRemote: false)
            .Where(entry => entry.Path.Length == 0);
        return [.. current, .. missing];
    }

    internal const string MissingBaseMessage =
        "The worktree base is unavailable. Choose an existing branch, tag, or commit and try again.";
    internal const string InvalidBranchNameMessage = "Choose a valid Git branch name.";

    public async Task<WorktreeCreationResult> CreateWorktreeAsync(
        string repoRoot,
        string branchName,
        string? baseRef = null,
        string? worktreesRoot = null,
        CancellationToken ct = default,
        string submodules = "none",
        string? sparsePatternsPath = null,
        string? destination = null,
        bool existingBranch = false)
    {
        const string verifyCheckout = "Could not verify the Git checkout. Check the folder and try again.";
        if (!_machine.IsRemote && !Directory.Exists(repoRoot))
            return new(false, repoRoot, branchName, verifyCheckout) { DiscoveryFailure = WorktreeDiscoveryFailure.Unavailable };
        var git = await _machine.RunAsync(repoRoot, "git", ["rev-parse", "--show-toplevel", "--show-prefix"], ct,
            environment: new Dictionary<string, string> { ["LC_ALL"] = "C", ["LANGUAGE"] = "C" });
        var location = git.StdOut.Split('\n');
        if (git.ExitCode != 0 || location.Length < 2)
        {
            var noRepository = git.ExitCode != 0 && git.StdErr.StartsWith("fatal: not a git repository", StringComparison.Ordinal);
            return new(false, repoRoot, branchName, noRepository
                ? "This folder is not a Git repository. Select a Git checkout and try again."
                : verifyCheckout)
            {
                DiscoveryFailure = noRepository ? WorktreeDiscoveryFailure.NotARepository : WorktreeDiscoveryFailure.Unavailable
            };
        }
        var gitRoot = location[0].TrimEnd('\r');
        var relativeProject = location[1].TrimEnd('\r');
        if (relativeProject.Length > 0 &&
            !await IsTrackedProjectDirectoryAsync(repoRoot, ct))
            return new(false, repoRoot, branchName, UntrackedProjectDirectoryMessage(repoRoot, gitRoot));
        // Linked checkouts share refs and registration metadata. Serialize the
        // whole validated add/initialization/rollback on that common directory.
        var admission = await AdmitMutationAsync(gitRoot, ct);
        using var mutation = admission.Lease;
        if (!admission.Allowed)
            return new(false, repoRoot, branchName, "Could not verify the local Git common directory.");
        ct.ThrowIfCancellationRequested();
        if (!await IsExactBranchNameAsync(gitRoot, branchName, ct))
            return new(false, repoRoot, branchName, InvalidBranchNameMessage);
        var safeBranch = branchName;
        var root = worktreesRoot ?? _machine.Resolve(".libercode/worktrees", await _machine.HomeAsync(ct));
        if (!_machine.IsAbsolute(root))
            return new(false, repoRoot, safeBranch, "The worktrees directory must be an absolute folder on this machine.");
        root = _machine.Resolve(root, root);
        if (_machine.Parent(root) is null)
            return new(false, repoRoot, safeBranch, "The worktrees directory must not be a drive root.");
        var targetPath = destination;
        if (targetPath is null)
        {
            var repository = GitNamingPolicy.FormatGeneratedBranchName(_machine.Name(gitRoot)).Replace('/', '-');
            if (OperatingSystem.IsWindows() && !_machine.IsRemote && IsWindowsDeviceName(repository))
                repository = "repo-" + repository;
            var branchSlug = GitNamingPolicy.FormatGeneratedBranchName(safeBranch).Replace('/', '-');
            var repositoryDirectory = _machine.Resolve(repository, root);
            targetPath = _machine.Resolve($"{branchSlug}-{Guid.NewGuid().ToString("N")[..16]}", repositoryDirectory);
        }
        if (!existingBranch)
        {
            const string heads = "refs/heads/";
            var slash = safeBranch.IndexOf('/');
            var top = slash < 0 ? safeBranch : safeBranch[..slash];
            var local = await ReadGitAsync(gitRoot,
                ["for-each-ref", "--sort=refname", "--format=%(refname)", heads + top], ct);
            if (local.ExitCode != 0)
                return new(false, targetPath, safeBranch, "Could not verify whether the requested Git branch exists.");
            var conflicting = local.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(name => name.TrimEnd('\r'))
                .Where(name => name.StartsWith(heads, StringComparison.Ordinal) && !name.Any(char.IsControl))
                .Select(name => name[heads.Length..])
                .FirstOrDefault(name => name.Length > 0 && (name == safeBranch ||
                    name.StartsWith(safeBranch + "/", StringComparison.Ordinal) ||
                    safeBranch.StartsWith(name + "/", StringComparison.Ordinal)));
            if (conflicting is not null)
            {
                var message = conflicting == safeBranch
                    ? $"Branch \"{safeBranch}\" already exists. Choose another name."
                    : $"Branch \"{safeBranch}\" conflicts with local branch \"{conflicting}\". Choose another name.";
                return new(false, targetPath, safeBranch, message) { ConflictingBranch = conflicting };
            }
        }
        await _machine.EnsureWorkspacePathAsync(root, targetPath, ct);
        if ((await _machine.EntryAsync(targetPath, ct)).Exists)
            return new(false, targetPath, safeBranch, $"The checkout path is occupied: {targetPath}");
        if (existingBranch)
            baseRef = safeBranch;
        else if (baseRef == "-")
            // Git's worktree checkout shorthand is not a revision for
            // rev-parse and show. Resolve the same previous checkout in both.
            baseRef = "@{-1}";
        var expectedTip = await ResolveCommitAsync(gitRoot, baseRef ?? "HEAD", ct);
        if (expectedTip is null)
            return new(false, targetPath, safeBranch, MissingBaseMessage);
        string? patterns = null;
        if (sparsePatternsPath is not null)
        {
            if (Path.IsPathRooted(sparsePatternsPath) || sparsePatternsPath.Replace('\\', '/').Split('/').Contains(".."))
                return new(false, targetPath, safeBranch, "The sparse checkout patterns path must be repository-relative.");
            var patternFile = await RunGitAsync(gitRoot, ["show", $"{baseRef ?? "HEAD"}:{sparsePatternsPath}"], ct);
            if (patternFile.ExitCode != 0)
                return new(false, targetPath, safeBranch, patternFile.StdErr.Trim());
            patterns = patternFile.StdOut;
        }
        var args = new List<string> { "worktree", "add" };
        if (patterns is not null) args.Add("--no-checkout");
        if (existingBranch)
        {
            var registered = await _git.ListWorktreesAsync(gitRoot, ct);
            foreach (var entry in registered.Where(entry => entry.Branch == safeBranch))
            {
                var present = await _machine.DirectoryExistsAsync(entry.Path, ct);
                if (!present && _machine.SamePath(entry.Path, targetPath)) continue;
                var primary = present && await IsPrimaryCheckoutAsync(gitRoot, entry.Path, ct);
                return new(false, targetPath, safeBranch, primary
                    ? $"Branch \"{safeBranch}\" is already checked out in the main repository."
                    : present ? $"Branch \"{safeBranch}\" is already checked out in another worktree."
                    : $"Branch \"{safeBranch}\" is still registered to another worktree.");
            }
            if (registered.Any(entry => _machine.SamePath(entry.Path, targetPath) && entry.Branch == safeBranch))
                args.Add("--force");
        }
        else
            args.AddRange(["-b", safeBranch]);
        args.Add("--");
        args.Add(targetPath);
        if (!string.IsNullOrWhiteSpace(baseRef))
            args.Add(baseRef);

        await _machine.MakeDirectoryAsync(root, ct);
        var (code, _, stderr) = await RunGitAsync(gitRoot, args, ct);
        // A failed add does not prove which process owns a newly observed
        // registration. Do not remove anything until our own add has succeeded.
        if (code != 0) return new(false, targetPath, safeBranch, stderr.Trim());

        var ready = false;
        try
        {
            // Git may have completed while the caller cancelled just before
            // receiving the checkout. We now own this add and may run the
            // existing ownership-checked rollback instead of claiming it.
            ct.ThrowIfCancellationRequested();
            if (patterns is not null)
            {
                var sparse = await RunGitAsync(targetPath, ["sparse-checkout", "set", "--no-cone", "--stdin"], ct, patterns);
                if (sparse.ExitCode == 0)
                    sparse = await RunGitAsync(targetPath, ["reset", "--hard", "HEAD"], ct);
                if (sparse.ExitCode != 0)
                    return new(false, targetPath, safeBranch, sparse.StdErr.Trim());
            }
            if (submodules != "none" && (await _machine.EntryAsync(_machine.Resolve(".gitmodules", targetPath), ct)).IsFile)
            {
                var submoduleArgs = submodules == "recursive"
                    ? new[] { "submodule", "update", "--init", "--recursive" }
                    : new[] { "submodule", "update", "--init" };
                var update = await RunGitAsync(targetPath, submoduleArgs, ct);
                if (update.ExitCode != 0)
                    return new(false, targetPath, safeBranch, update.StdErr.Trim());
            }
            var projectPath = _machine.Resolve(relativeProject, targetPath);
            if (!await _machine.DirectoryExistsAsync(projectPath, ct))
                return new(false, projectPath, safeBranch, "The selected branch does not contain the project folder.");
            ct.ThrowIfCancellationRequested();
            ready = true;
            return new(true, projectPath, safeBranch);
        }
        finally
        {
            if (!ready) await RollBackAsync();
        }

        async Task RollBackAsync()
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await _machine.EnsureWorkspacePathAsync(root, targetPath, cleanup.Token);
                var owner = await _git.ReadWorktreeOwnershipAsync(targetPath, cleanup.Token);
                var common = await _git.GetCommonGitDirectoryAsync(gitRoot, cleanup.Token);
                if (owner is null || common is null || !_machine.SamePath(targetPath, owner.Root) ||
                    !_machine.SamePath(common, owner.CommonDirectory) || owner.Reference != $"refs/heads/{safeBranch}" ||
                    !(await _git.ListWorktreesAsync(gitRoot, cleanup.Token)).Any(item =>
                        _machine.SamePath(item.Path, targetPath) && item.Branch == safeBranch) ||
                    await ResolveCommitAsync(targetPath, "HEAD", cleanup.Token) != expectedTip ||
                    await LocalCleanupBlockerAsync(targetPath, safeBranch, [], cleanup.Token, protectHiddenLocalFiles: true) is not null)
                    return;
                if (await RemoveWorktreeCoreAsync(gitRoot, targetPath, force: false, cleanup.Token) == WorktreeRemovalStatus.Removed &&
                    !existingBranch)
                    await DeleteNewBranchCoreAsync(gitRoot, safeBranch, expectedTip, cleanup.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
        }
    }

    private async Task<bool> IsPrimaryCheckoutAsync(string repository, string checkout, CancellationToken token)
    {
        try
        {
            if (await _git.GetCommonGitDirectoryAsync(repository, token) is not { } expectedCommon)
                return false;
            var result = await ReadGitAsync(checkout,
                ["rev-parse", "--path-format=absolute", "--git-common-dir", "--absolute-git-dir"], token);
            var paths = result.StdOut.TrimEnd('\r', '\n').Split('\n').Select(path => path.TrimEnd('\r')).ToArray();
            return result.ExitCode == 0 && paths.Length == 2 && paths.All(_machine.IsAbsolute) &&
                _machine.SamePath(paths[0], paths[1]) && _machine.SamePath(paths[0], expectedCommon);
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is (IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception))
        {
            return false;
        }
    }

    private static string NormalizeLocalPath(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (OperatingSystem.IsMacOS() && (path.StartsWith("/var/", StringComparison.Ordinal) ||
            path.StartsWith("/tmp/", StringComparison.Ordinal))) return "/private" + path;
        return path;
    }

    internal static bool PathsMatch(string first, string second) =>
        ProjectWorkspace.PathComparer.Equals(NormalizeLocalPath(first), NormalizeLocalPath(second));

    internal async Task DeleteNewBranchAsync(string repository, string branch, string expectedTip, CancellationToken token)
    {
        var admission = await AdmitMutationAsync(repository, token);
        using var mutation = admission.Lease;
        if (!admission.Allowed) return;
        token.ThrowIfCancellationRequested();
        await DeleteNewBranchCoreAsync(repository, branch, expectedTip, token);
    }

    private async Task DeleteNewBranchCoreAsync(string repository, string branch, string expectedTip, CancellationToken token)
    {
        // Non-force branch deletion retains a branch someone has already checked
        // out elsewhere, or whose new tip is not merged into the source.
        if (await ResolveCommitAsync(repository, $"refs/heads/{branch}", token) == expectedTip)
            await RunGitAsync(repository, ["branch", "-d", "--", branch], token);
    }

    public async Task<(int ExitCode, string StdOut, string StdErr)> DeleteBranchAsync(string repoRoot, string branch, CancellationToken ct)
    {
        var admission = await AdmitMutationAsync(repoRoot, ct);
        using var mutation = admission.Lease;
        if (!admission.Allowed) return (1, "", "Could not verify the local Git common directory.");
        ct.ThrowIfCancellationRequested();
        return await RunGitAsync(repoRoot, ["branch", "-D", "--", branch], ct);
    }

    internal async Task<bool> IsTrackedProjectDirectoryAsync(string directory, CancellationToken ct)
    {
        // Git interprets ./ relative to the physical working directory, including symlink aliases.
        var result = await RunGitAsync(directory, ["cat-file", "-t", "HEAD:./"], ct);
        return result.ExitCode == 0 && result.StdOut.Trim() == "tree";
    }

    internal static string UntrackedProjectDirectoryMessage(string directory, string? repository) =>
        $"Cannot create a worktree from '{directory}': it is not tracked by Git repository '{repository ?? "an ancestor folder"}'.";

    public async Task<string?> ResolveCommitAsync(string repoRoot, string reference, CancellationToken ct)
    {
        var result = await RunGitAsync(repoRoot, ["rev-parse", "--verify", "--end-of-options", reference + "^{commit}"], ct);
        return result.ExitCode == 0 ? result.StdOut.Trim() : null;
    }

    public async Task<string?> ResolveWorktreeBaseCommitAsync(string repository, string reference, CancellationToken ct)
    {
        // Prefer a revision Git already understands. The fallback is for visible short names
        // from an exact, unique ref in an alternate namespace, not revision expressions.
        var env = new Dictionary<string, string>
        {
            ["GIT_OPTIONAL_LOCKS"] = "0",
            ["GIT_NO_LAZY_FETCH"] = "1",
            ["GIT_ALLOW_PROTOCOL"] = ""
        };
        async Task<string?> ResolveAsync(string name)
        {
            var result = await _machine.RunAsync(repository, "git",
                ["rev-parse", "--verify", "--end-of-options", name + "^{commit}"], ct, environment: env);
            var id = result.StdOut.TrimEnd('\r', '\n');
            return result.ExitCode == 0 && IsObjectId(id) ? id : null;
        }
        static bool IsObjectId(string value) => value.Length is 40 or 64 && value.All(char.IsAsciiHexDigit);

        if (string.IsNullOrWhiteSpace(reference) || reference.Any(char.IsControl)) return null;
        if (await ResolveAsync(reference == "-" ? "@{-1}" : reference) is { } exact) return exact;
        if (reference.StartsWith("refs/", StringComparison.Ordinal) || reference.StartsWith('-') ||
            IsObjectId(reference) || reference == "HEAD") return null;
        var validName = await _machine.RunAsync(repository, "git",
            ["check-ref-format", "refs/heads/" + reference], ct, environment: env);
        if (validName.ExitCode != 0) return null;

        var listed = await _machine.RunAsync(repository, "git", ["for-each-ref", "--format=%(refname)"], ct,
            environment: env);
        if (listed.ExitCode != 0) return null;
        var suffix = "/" + reference;
        var matches = listed.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(name => name.TrimEnd('\r'))
            .Where(name => name.StartsWith("refs/", StringComparison.Ordinal) &&
                name.EndsWith(suffix, StringComparison.Ordinal) && !name.Any(char.IsControl))
            .Take(2).ToArray();
        return matches.Length == 1 ? await ResolveAsync(matches[0]) : null;
    }

    internal async Task<bool> IsNestedPathUnoccupiedAsync(string repository, string commit,
        string relative, CancellationToken token)
    {
        // Inspect the selected Git tree, not the source's dirty or sparse working
        // directory. A gitlink, file or symlink cannot host another managed checkout.
        var parts = relative.Split('/');
        if (parts.Length > 128 || parts.Any(part => part is "" or "." or "..")) return false;
        var parents = Enumerable.Range(1, parts.Length)
            .Select(length => ":(literal)" + string.Join('/', parts.Take(length)));
        var result = await ReadGitAsync(repository, ["ls-tree", "--full-tree", "-z", commit, "--", .. parents], token);
        if (result.ExitCode != 0) return false;
        foreach (var entry in result.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t');
            if (tab < 0 || entry[(tab + 1)..] == relative || !entry.StartsWith("040000 ", StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    public async Task<bool> IsAncestorAsync(string repository, string commit, string descendant, CancellationToken ct)
    {
        var result = await RunGitAsync(repository, ["merge-base", "--is-ancestor", commit, descendant], ct);
        return result.ExitCode == 0;
    }

    internal async Task<string?> LocalCleanupBlockerAsync(string checkout, string branch,
        IReadOnlyList<string> nestedCheckouts, CancellationToken ct, bool protectHiddenLocalFiles)
    {
        var current = await RunGitAsync(checkout, ["symbolic-ref", "--quiet", "--short", "HEAD"], ct);
        if (current.ExitCode != 0 || current.StdOut.Trim() != branch) return $"Unexpected branch in {checkout}.";
        // Even status with optional writes disabled can run clean filters.
        // Treat a writer's per-checkout index lock as a busy checkout.
        var indexLocation = await ReadGitAsync(checkout, ["rev-parse", "--path-format=absolute", "--git-path", "index"], ct);
        var indexPath = indexLocation.StdOut.TrimEnd('\r', '\n');
        if (indexLocation.ExitCode != 0 || !_machine.IsAbsolute(indexPath) || indexPath.Any(char.IsControl))
            return $"Could not verify the Git index: {checkout}";
        if ((await _machine.EntryAsync(indexPath + ".lock", ct)).Exists)
            return $"The Git index is locked: {checkout}";
        string[] paths = ["--", ".", .. nestedCheckouts.Select(path => ":(exclude,literal)" + path)];
        if (!_machine.IsRemote && await LocalSubmoduleCleanupBlockerAsync(checkout, paths, ct) is { } submodule)
            return submodule;
        var status = await ReadGitAsync(checkout, ["status", "--porcelain", "-z", "--untracked-files=all", "--ignore-submodules=none",
            .. paths], ct);
        if (status.ExitCode != 0) return $"Could not inspect local changes: {checkout}";
        if (status.StdOut.Length != 0)
            return CountPorcelainChanges(status.StdOut) is { } files
                ? $"Has uncommitted changes ({files} {(files == 1 ? "file" : "files")}): {checkout}"
                : $"The worktree contains local changes: {checkout}";
        if (!protectHiddenLocalFiles) return null;

        // Git status and even non-forced worktree remove can both overlook
        // ignored paths and tracked paths hidden by index flags.
        var ignored = await ReadGitAsync(checkout, ["ls-files", "--others", "--ignored", "--exclude-standard",
            "--directory", "--no-empty-directory", "-z", .. paths], ct);
        if (ignored.ExitCode != 0) return $"Could not inspect ignored worktree files: {checkout}";
        if (ignored.StdOut.Length > 0) return $"The worktree contains ignored local files: {checkout}";

        var index = await ReadGitAsync(checkout, ["ls-files", "-v", "-z", .. paths], ct);
        if (index.ExitCode != 0) return $"Could not inspect hidden tracked files: {checkout}";
        var sparsePaths = new List<string>();
        bool? sparseCheckout = null;
        foreach (var entry in index.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry.Length < 3 || entry[1] != ' ' || char.IsAsciiLetterLower(entry[0]))
                return $"The worktree contains tracked files hidden from Git status: {checkout}";
            if (entry[0] != 'S') continue;
            // Only an actual sparse checkout explains an absent excluded path.
            // A manual index flag may conceal either a changed or a removed file.
            if (sparseCheckout is null)
            {
                var sparse = await ReadGitAsync(checkout, ["config", "--type=bool", "--default=false", "--get",
                    "core.sparseCheckout"], ct);
                if (sparse.ExitCode != 0) return $"Could not inspect hidden tracked files: {checkout}";
                sparseCheckout = sparse.StdOut.Trim() == "true";
            }
            if (sparseCheckout is not true) return $"The worktree contains tracked files hidden from Git status: {checkout}";

            var relative = entry[2..];
            if (sparsePaths.Count == 1_024 || !TryResolveIndexPath(checkout, relative, out var path))
                return $"Could not inspect hidden tracked files: {checkout}";
            if ((await _machine.EntryAsync(path, ct)).Exists)
                return $"The worktree contains tracked files hidden from Git status: {checkout}";
            sparsePaths.Add(relative);
        }
        if (!_machine.IsRemote && sparsePaths.Count > 0)
        {
            // core.sparseCheckout alone does not prove why this flag was set.
            // Check the actual rules with NUL-framed names. Do not reapply the
            // checkout: a path manually hidden inside the sparse spec is local data.
            var included = await ReadGitAsync(checkout, ["sparse-checkout", "check-rules", "-z"], ct,
                string.Join('\0', sparsePaths) + '\0');
            if (included.ExitCode != 0) return $"Could not verify sparse checkout rules: {checkout}";
            if (included.StdOut.Length != 0)
                return $"The worktree contains tracked files hidden from Git status: {checkout}";
        }
        return null;
    }

    private static int? CountPorcelainChanges(string raw)
    {
        // Porcelain v1 -z emits one status/path record per change,
        // plus the source path of a rename or copy as its own NUL field.
        if (raw.Length == 0 || raw.Length > 2 * 1024 * 1024 || raw[^1] != '\0') return null;
        const string codes = " MADRCUT?!";
        var entries = raw.Split('\0');
        var count = 0;
        for (var i = 0; i < entries.Length - 1; i++)
        {
            var entry = entries[i];
            if (entry.Length < 4 || entry[2] != ' ' || !codes.Contains(entry[0]) || !codes.Contains(entry[1]))
                return null;
            if (entry[0] is 'R' or 'C' || entry[1] is 'R' or 'C')
                if (++i >= entries.Length - 1 || entries[i].Length == 0) return null;
            count++;
        }
        return count;
    }

    private async Task<string?> LocalSubmoduleCleanupBlockerAsync(string checkout, string[] paths, CancellationToken ct)
    {
        var index = await ReadGitAsync(checkout, ["ls-files", "--stage", "-z", .. paths], ct);
        if (index.ExitCode != 0) return $"Could not inspect submodules: {checkout}";
        var inspected = 0;
        foreach (var item in index.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!item.StartsWith("160000 ", StringComparison.Ordinal)) continue;
            var separator = item.IndexOf('\t');
            if (++inspected > 1_024 || separator < 0 || !TryResolveIndexPath(checkout, item[(separator + 1)..], out var path))
                return $"Could not inspect submodules: {checkout}";

            // Do not enumerate a replacement symlink or another filesystem
            // tree beyond the worktree boundary.
            await _machine.EnsureWorkspacePathAsync(checkout, path, ct);
            var entry = await _machine.EntryAsync(path, ct);
            if (entry.Link is not null || entry.IsFile ||
                (entry.IsDirectory && Directory.EnumerateFileSystemEntries(path).Any()))
                return $"The worktree contains a populated submodule: {checkout}";
        }
        if (inspected == 0) return null;

        // A normal submodule deinit empties its checkout but retains the
        // repository inside this worktree's Git directory. Removing the
        // worktree would discard those local refs even when git status is clean.
        var metadata = await ReadGitAsync(checkout,
            ["rev-parse", "--path-format=absolute", "--absolute-git-dir", "--git-path", "modules"], ct);
        var locations = metadata.StdOut.TrimEnd('\r', '\n').Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        if (metadata.ExitCode != 0 || locations.Length != 2 ||
            locations.Any(path => !_machine.IsAbsolute(path) || path.Any(char.IsControl)) ||
            !_machine.SamePath(locations[1], _machine.Resolve("modules", locations[0])))
            return $"Could not inspect retained submodule metadata: {checkout}";

        var modules = await _machine.EntryAsync(locations[1], ct);
        if (modules.Link is not null || modules.IsFile)
            return $"Could not inspect retained submodule metadata: {checkout}";
        try
        {
            return modules.IsDirectory && Directory.EnumerateFileSystemEntries(locations[1]).Any()
                ? $"The worktree retains deinitialized submodule history: {checkout}" : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"Could not inspect retained submodule metadata: {checkout}";
        }
    }

    private bool TryResolveIndexPath(string checkout, string relative, out string resolved)
    {
        resolved = "";
        if (relative.Length == 0 || relative.Contains('\uFFFD') || _machine.IsAbsolute(relative) ||
            relative.Split('/').Any(part => part is "" or "." or ".."))
            return false;
        try
        {
            resolved = _machine.Resolve(relative, checkout);
            return !_machine.SamePath(checkout, resolved) && _machine.Contains(checkout, resolved);
        }
        catch (ArgumentException) { return false; }
    }

    private Task<(int ExitCode, string StdOut, string StdErr)> ReadGitAsync(
        string checkout, string[] args, CancellationToken ct, string? input = null) =>
        _machine.RunAsync(checkout, "git", args, ct, input, ReadOnlyGitEnvironment);

    public async Task<string?> CleanupBlockerAsync(string checkout, string branch, string baseCommit, string? defaultCommit,
        IReadOnlyList<string> nestedCheckouts, CancellationToken ct,
        Func<string, CancellationToken, Task<bool>>? merged = null, bool protectHiddenLocalFiles = false)
    {
        if (await LocalCleanupBlockerAsync(checkout, branch, nestedCheckouts, ct, protectHiddenLocalFiles) is { } local)
            return local;
        if (await IsAncestorAsync(checkout, "HEAD", baseCommit, ct) ||
            defaultCommit is not null && defaultCommit != baseCommit && await IsAncestorAsync(checkout, "HEAD", defaultCommit, ct))
            return null;
        var pushed = await RunGitAsync(checkout, ["for-each-ref", "--contains=HEAD", "--format=%(refname)", "refs/remotes"], ct);
        if (pushed.ExitCode == 0 && pushed.StdOut.Length > 0) return null;
        if (merged is not null && await ResolveCommitAsync(checkout, "HEAD", ct) is { } head && await merged(head, ct))
            return null;
        return $"The worktree contains unpushed commits: {checkout}";
    }

    public Task<bool> RemoveWorktreeAsync(string repoRoot, string worktreePath, bool force = true, CancellationToken ct = default) =>
        RemoveValidatedWorktreeAsync(repoRoot, worktreePath, force, null, ct);

    internal async Task<bool> RemoveValidatedWorktreeAsync(string repoRoot, string worktreePath, bool force,
        Func<CancellationToken, Task<bool>>? validateBeforeGit, CancellationToken ct) =>
        await RemoveValidatedWorktreeWithStatusAsync(repoRoot, worktreePath, force, validateBeforeGit, ct) ==
            WorktreeRemovalStatus.Removed;

    internal async Task<WorktreeRemovalStatus> RemoveValidatedWorktreeWithStatusAsync(
        string repoRoot, string worktreePath, bool force, Func<CancellationToken, Task<bool>>? validateBeforeGit, CancellationToken ct)
    {
        var admission = await AdmitMutationAsync(repoRoot, ct);
        using var mutation = admission.Lease;
        if (!admission.Allowed) return WorktreeRemovalStatus.Refused;
        ct.ThrowIfCancellationRequested();
        if (!await IsRegisteredCheckoutForRemovalAsync(repoRoot, worktreePath, ct)) return WorktreeRemovalStatus.Refused;
        // A Git process launched inside the target can hold its directory open.
        // Move only the command's cwd, not the caller's, to a verified checkout
        // of this repository before asking Git to unregister the original path.
        var removalDirectory = repoRoot;
        if (_machine.Contains(worktreePath, repoRoot) ||
            await _git.GetRepositoryRootAsync(repoRoot, ct) is { } discoveredRoot &&
            _machine.Contains(worktreePath, discoveredRoot))
        {
            var outside = (await _git.ListCurrentWorktreesAsync(repoRoot, ct))
                .FirstOrDefault(entry => !_machine.Contains(worktreePath, entry.Path));
            if (outside is not null)
                removalDirectory = outside.Path;
            else
            {
                // A bare primary is also a valid anchor, but is omitted from the
                // current-checkout display list. Require its registered path to
                // equal the independently resolved common directory.
                var common = await _git.GetCommonGitDirectoryAsync(repoRoot, ct);
                if (common is null || _machine.Contains(worktreePath, common) ||
                    !(await _git.ListWorktreesAsync(repoRoot, ct)).Any(entry => _machine.SamePath(entry.Path, common)))
                    return WorktreeRemovalStatus.Refused;
                removalDirectory = common;
            }
            if (!await IsRegisteredCheckoutForRemovalAsync(removalDirectory, worktreePath, ct))
                return WorktreeRemovalStatus.Refused;
        }
        if (validateBeforeGit is not null && !await validateBeforeGit(ct)) return WorktreeRemovalStatus.Refused;
        ct.ThrowIfCancellationRequested();
        return await RemoveWorktreeCoreAsync(removalDirectory, worktreePath, force, ct);
    }

    private async Task<bool> IsRegisteredCheckoutForRemovalAsync(string repository, string checkout, CancellationToken token)
    {
        if (!_machine.IsAbsolute(checkout)) return false;
        if (!(await _git.ListWorktreesAsync(repository, token)).Any(entry => _machine.SamePath(entry.Path, checkout)))
            return false;
        var target = await _machine.EntryAsync(checkout, token);
        if (target.Link is not null) return false;
        // A missing checkout may still legitimately own a stale registration.
        if (!target.Exists) return true;
        if (!target.IsDirectory || await _git.GetRepositoryRootAsync(checkout, token) is not { } root ||
            !_machine.SamePath(root, checkout))
            return false;
        var expected = await _git.GetCommonGitDirectoryAsync(repository, token);
        var actual = await _git.GetCommonGitDirectoryAsync(checkout, token);
        return expected is not null && actual is not null && _machine.SamePath(expected, actual);
    }

    private static bool IsWindowsDeviceName(string name) =>
        name is "con" or "prn" or "aux" or "nul" ||
        name.Length == 4 && (name.StartsWith("com", StringComparison.Ordinal) || name.StartsWith("lpt", StringComparison.Ordinal)) &&
        name[3] is >= '1' and <= '9';

    private async Task<WorktreeRemovalStatus> RemoveWorktreeCoreAsync(string repoRoot, string worktreePath, bool force, CancellationToken ct)
    {
        var args = force
            ? new[] { "worktree", "remove", "--force", "--", worktreePath }
            : new[] { "worktree", "remove", "--", worktreePath };
        var (code, _, error) = await _machine.RunAsync(repoRoot, "git", args, ct, environment:
            new Dictionary<string, string> { ["LC_ALL"] = "C", ["LANGUAGE"] = "C" });
        if (code == 0) return WorktreeRemovalStatus.Removed;
        if (!force && error.Split('\n').Any(line => line.StartsWith("fatal: ", StringComparison.Ordinal) &&
            line.TrimEnd('\r').EndsWith(" contains modified or untracked files, use --force to delete it", StringComparison.Ordinal)))
            return WorktreeRemovalStatus.ModifiedOrUntracked;
        return WorktreeRemovalStatus.Refused;
    }

    internal async Task<(bool Allowed, IDisposable? Lease)> AdmitMutationAsync(string repository, CancellationToken token)
    {
        if (_machine.IsRemote) return (true, null);
        var common = await _git.GetCommonGitDirectoryAsync(repository, token);
        if (common is null) return (false, null);
        var lease = await LocalMutations.AcquireAsync(NormalizeLocalPath(common), token);
        try
        {
            token.ThrowIfCancellationRequested();
            // A caller may have waited behind an entire worktree operation.
            // Check that its path still belongs to the key it acquired.
            var verified = await _git.GetCommonGitDirectoryAsync(repository, token);
            if (verified is not null && PathsMatch(common, verified)) return (true, lease);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
        lease.Dispose();
        return (false, null);
    }

    internal async Task<bool> IsExactBranchNameAsync(string repository, string branch, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(branch) || branch.StartsWith('-') || branch.Any(char.IsControl)) return false;
        var verified = await RunGitAsync(repository, ["check-ref-format", "--branch", branch], token);
        return verified.ExitCode == 0 && verified.StdOut.TrimEnd('\r', '\n') == branch;
    }

    private Task<(int ExitCode, string StdOut, string StdErr)> RunGitAsync(
        string workingDirectory, IReadOnlyList<string> args, CancellationToken ct, string? standardInput = null) =>
        _machine.RunAsync(workingDirectory, "git", args, ct, standardInput);
}
