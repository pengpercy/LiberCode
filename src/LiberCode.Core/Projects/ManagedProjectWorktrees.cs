using System.Text.Json.Serialization;
using LiberCode.Core.Git;
using LiberCode.Core.Integrations;

namespace LiberCode.Core.Projects;

public sealed record ManagedCheckout(string Source, string Path, string BaseCommit, string Submodules, string? SparsePatterns);
public sealed record ManagedWorkspaceLink(string Source, string Path);
public sealed record ManagedProjectWorktree(string Root, string ProjectRoot, string ProjectPath,
    string Branch, string BaseRef, ManagedCheckout[] Checkouts, ManagedWorkspaceLink[] Links, bool UsesCustomLayout = false,
    string[]? LayoutRepositories = null, string? Host = null);

[JsonSerializable(typeof(ManagedProjectWorktree))]
internal sealed partial class ManagedWorkspaceJson : JsonSerializerContext;

public sealed partial class ManagedProjectWorktrees(string storage, ProjectMachine? machine = null)
{
    private readonly ProjectMachine _machine = machine ?? ProjectMachine.Local;
    private readonly WorktreeManager _git = new(machine);
    private readonly GitWorkspaceService _workspace = new(machine);
    private readonly GitHubSourceControlService _sourceControl = new(machine);
    private readonly string _storage = machine?.IsRemote == true ? machine.Resolve(storage, "/") : Path.GetFullPath(storage);
    public const int DefaultRepositoryLimit = 8;

    public async Task<ManagedProjectWorktree> CreateAsync(string project, ProjectConfiguration configuration,
        ProjectFile? file, string branch, string? baseRef, CancellationToken token, Action<ManagedProjectWorktree>? onPlanned = null,
        IReadOnlySet<string>? selectedRepositories = null)
    {
        project = _machine.Resolve(project, _machine.IsRemote ? "/" : Environment.CurrentDirectory);
        if (_machine.IsRemote)
            project = await ProjectWorkspace.ResolveFolderAsync(_machine, project, project, token)
                ?? throw new IOException($"Project folder is unavailable: {project}");
        var requestedProject = project;
        var prefix = await _workspace.GetRepositoryPrefixAsync(project, token);
        var projectRepository = prefix is null ? null : project;
        if (prefix is not null && file?.WorktreeLayout is null)
        {
            // Git reports a prefix in the physical checkout. The caller's
            // spelling could be a symlink at any nesting depth, not ancestors.
            var repository = await _workspace.GetRepositoryRootAsync(project, token);
            if (prefix.Length > 0 && !await _git.IsTrackedProjectDirectoryAsync(project, token))
                throw new IOException(WorktreeManager.UntrackedProjectDirectoryMessage(project, repository));
            if (repository is null)
                throw new IOException("Could not verify the project Git checkout.");
            projectRepository = repository;
            project = prefix.Length == 0 ? repository : _machine.Resolve(prefix, repository);
        }
        else if (prefix is { Length: > 0 })
        {
            // Explicit layouts are relative to their configured project path.
            foreach (var segment in prefix.Split('/', StringSplitOptions.RemoveEmptyEntries))
                projectRepository = _machine.Parent(projectRepository!)!;
        }
        var folders = (await ProjectWorkspace.ListFoldersAsync(_machine, project, configuration, file, token))
            .Where(folder => folder.Exists && folder.Source != "workspace").ToArray();
        var eligible = folders.Where(folder => folder.IsRepository && !_machine.PathComparer.Equals(folder.Path, projectRepository))
            .Select(folder => folder.Path).Distinct(_machine.PathComparer).ToArray();
        if (selectedRepositories is not null &&
            WorktreeRepositorySelection.HasMissingRepository(selectedRepositories, eligible, _machine.PathComparer))
            throw new IOException("A selected repository is no longer available. Review the repository selection.");
        var selected = selectedRepositories?.ToHashSet(_machine.PathComparer);
        var repositories = eligible.Where(path => selected?.Contains(path) ??
            !configuration.WorktreeExcludedRepositories.Contains(path, _machine.PathComparer)).ToArray();
        if (projectRepository is null && repositories.Length == 0 && file?.WorktreeLayout is null)
            throw new IOException("The project has no Git repository for a worktree.");
        if (repositories.Length > DefaultRepositoryLimit && file?.WorktreeLayout is null && selectedRepositories is null)
            throw new IOException($"Worktree creation supports up to {DefaultRepositoryLimit} tracked Git repositories per workspace.");

        var root = _machine.Resolve($"workspace-{Guid.NewGuid():N}", _storage);
        var checkoutSources = projectRepository is null ? repositories : [projectRepository, ..repositories];
        if (checkoutSources.FirstOrDefault() is { } branchRepository &&
            !await _git.IsExactBranchNameAsync(branchRepository, branch, token))
            throw new IOException(WorktreeManager.InvalidBranchNameMessage);
        await WorktreeRepositorySelection.VerifyIndependentCheckoutsAsync(checkoutSources, _machine, _workspace, token);
        var sharedFolders = checkoutSources.Concat(folders.Where(folder => !folder.IsRepository).Select(folder => folder.Path));
        var anchor = project;
        foreach (var folder in sharedFolders)
        {
            while (!_machine.Contains(anchor, folder))
                anchor = _machine.Parent(anchor) ?? throw new IOException($"The repository is on another volume: {folder}");
        }
        string Map(string source) => _machine.Resolve(_machine.Relative(anchor, source), root);
        var workspaceProject = Map(project);
        var checkouts = new List<ManagedCheckout>();
        var mode = file?.WorktreeSubmodules ?? "recursive";
        foreach (var repository in checkoutSources)
        {
            var requested = baseRef ?? "HEAD";
            var commit = baseRef is not null || repository == projectRepository
                ? await _git.ResolveWorktreeBaseCommitAsync(repository, requested, token) : null;
            if (commit is null && repository != projectRepository) commit = await DefaultCommitAsync(repository, token);
            if (commit is null)
                throw new IOException(WorktreeManager.MissingBaseMessage);
            var target = Map(repository);
            checkouts.Add(new(repository, target, commit, mode, repository == projectRepository ? file?.WorktreeSparsePatternsPath : null));
        }
        checkouts = checkouts.OrderBy(checkout => checkout.Path.Length).ToList();
        if (file?.WorktreeLayout is { } layout)
        {
            if (!configuration.IsLayoutApproved("create", layout.Create))
                throw new IOException("Approve this t3.json worktree layout command in Project settings.");
            var declared = new ManagedProjectWorktree(root, project, workspaceProject, branch, baseRef ?? "HEAD",
                checkouts.ToArray(), [], true, repositories, _machine.Host);
            onPlanned?.Invoke(declared);
            return await CreateCustomAsync(declared, configuration, layout, token);
        }

        await VerifyNestedLayoutAsync(checkouts, token);
        var links = new List<ManagedWorkspaceLink>();
        if (projectRepository is null)
            await PlanLinksAsync(project, workspaceProject, repositories, links, token);
        foreach (var folder in folders.Where(folder => !folder.IsRepository && !_machine.Contains(project, folder.Path)))
            links.Add(new(folder.Path, Map(folder.Path)));

        var record = new ManagedProjectWorktree(root, requestedProject, workspaceProject, branch, baseRef ?? "HEAD", checkouts.ToArray(), links.ToArray(), Host: _machine.Host);
        await ValidateAsync(record, token);
        onPlanned?.Invoke(record);
        var created = new List<ManagedCheckout>();
        try
        {
            foreach (var checkout in record.Checkouts)
            {
                await AddCheckoutAsync(record, checkout, existingBranch: false, token);
                created.Add(checkout);
            }
            await EnsureLinksAsync(record, token);
            if (!await _machine.DirectoryExistsAsync(workspaceProject, token)) throw new IOException($"Missing project folder: {workspaceProject}");
            if (baseRef is { } namedBase && projectRepository is not null && record.Checkouts is [var primary])
                await _workspace.RememberRemoteOnlyWorktreeBaseAsync(primary.Source, primary.Path, branch, namedBase,
                    primary.BaseCommit, token);
            return record;
        }
        catch
        {
            await RollBackAsync(record, created);
            throw;
        }
    }

    internal async Task<ManagedProjectWorktree> CreateDelegationFromContainerAsync(ManagedProjectWorktree parent,
        string branch, CancellationToken token)
    {
        if (_machine.IsRemote || parent.UsesCustomLayout || parent.Host is not null || parent.Checkouts.Length is 0 or > DefaultRepositoryLimit ||
            !await IsPresentAsync(parent, token) || await _workspace.GetRepositoryRootAsync(parent.ProjectPath, token) is not null)
            throw new IOException("The parent managed workspace no longer has a supported local repository layout.");

        // Child paths are projected from the already verified repository registrations,
        // never from RPC fields, project scripts, or readonly links to nonselected folders.
        var root = _machine.Resolve($"workspace-{Guid.NewGuid():N}", _storage);
        var checkouts = new List<ManagedCheckout>();
        var sources = new HashSet<string>(_machine.PathComparer);
        foreach (var registered in parent.Checkouts)
        {
            if (_machine.SamePath(parent.ProjectRoot, registered.Source) ||
                !_machine.Contains(parent.ProjectRoot, registered.Source) || !sources.Add(registered.Source))
                throw new IOException("The parent workspace has a repository outside the delegated project layout.");
            await _machine.EnsureWorkspacePathAsync(parent.ProjectRoot, registered.Source, token);
            var relative = _machine.Relative(parent.ProjectRoot, registered.Source);
            if (!_machine.SamePath(_machine.Resolve(relative, parent.ProjectPath), registered.Path))
                throw new IOException("The parent workspace repository projection has changed.");
            var commit = await _git.ResolveWorktreeBaseCommitAsync(registered.Path, "HEAD", token);
            if (commit is null || commit != await _git.ResolveWorktreeBaseCommitAsync(registered.Source, "refs/heads/" + parent.Branch, token))
                throw new IOException("The parent branch changed while creating the child worktree.");
            checkouts.Add(new(registered.Source, _machine.Resolve(relative, root), commit, "none", null));
        }

        var child = new ManagedProjectWorktree(root, parent.ProjectRoot, root, branch, parent.Branch,
            checkouts.OrderBy(checkout => checkout.Path.Length).ToArray(), []);
        await WorktreeRepositorySelection.VerifyIndependentCheckoutsAsync(sources.ToArray(), _machine, _workspace, token);
        await VerifyNestedLayoutAsync(child.Checkouts, token);
        await ValidateAsync(child, token);
        var created = new List<ManagedCheckout>();
        try
        {
            foreach (var checkout in child.Checkouts)
            {
                await AddCheckoutAsync(child, checkout, existingBranch: false, token);
                created.Add(checkout);
            }

            foreach (var checkout in child.Checkouts)
            {
                var registered = parent.Checkouts.Single(item => _machine.SamePath(item.Source, checkout.Source));
                await VerifyCheckoutAsync(parent, registered, token);
                await VerifyCheckoutAsync(child, checkout, token);
                if (checkout.BaseCommit != await _git.ResolveWorktreeBaseCommitAsync(registered.Path, "HEAD", token) ||
                    checkout.BaseCommit != await _git.ResolveWorktreeBaseCommitAsync(checkout.Path, "HEAD", token))
                    throw new IOException("The exact parent branch changed before the delegated checkout was ready.");
            }
            return child;
        }
        catch
        {
            await RollBackAsync(child, created);
            throw;
        }
    }

    internal Task DiscardUnstartedDelegationAsync(ManagedProjectWorktree child) => RollBackAsync(child, child.Checkouts);

    private async Task<string?> DefaultCommitAsync(string repository, CancellationToken token)
    {
        // origin/HEAD tells us the default *branch*, not which tip to use.
        // Prefer the same local branch so work not yet pushed is not lost.
        const string origin = "refs/remotes/origin/";
        var (code, output, _) = await _machine.RunAsync(repository, "git",
            ["rev-parse", "--verify", "--quiet", "--symbolic-full-name", origin + "HEAD"], token,
            environment: new Dictionary<string, string> { ["GIT_OPTIONAL_LOCKS"] = "0",
                ["GIT_NO_LAZY_FETCH"] = "1", ["GIT_ALLOW_PROTOCOL"] = "" });
        var trackingRef = output.TrimEnd('\r', '\n');
        if (code == 0 && trackingRef.StartsWith(origin, StringComparison.Ordinal) &&
            trackingRef.Length > origin.Length && trackingRef != origin + "HEAD" && !trackingRef.Any(char.IsControl))
        {
            var localRef = "refs/heads/" + trackingRef[origin.Length..];
            if (await _git.ResolveWorktreeBaseCommitAsync(repository, localRef, token) is { } local) return local;
            if (await _git.ResolveWorktreeBaseCommitAsync(repository, trackingRef, token) is { } tracking) return tracking;
        }
        // With no valid default declaration, use what is actually checked out.
        return await _git.ResolveWorktreeBaseCommitAsync(repository, "HEAD", token);
    }

    public async Task<ManagedProjectWorktree?> AdoptSingleWorktreeAsync(string project, string path, string branch,
        CancellationToken token)
    {
        if (_machine.IsRemote || !branch.StartsWith("libercode/session-", StringComparison.Ordinal) ||
            !_machine.Contains(_storage, path) || !Directory.Exists(project)) return null;
        var prefix = await _workspace.GetRepositoryPrefixAsync(project, token);
        if (prefix is null) return null;
        var entries = await _workspace.ListWorktreesAsync(project, token);
        var checkout = entries.FirstOrDefault(item => item.Branch == branch &&
            WorktreeManager.PathsMatch(Path.Combine(item.Path, prefix), path));
        if (checkout is null || !_machine.Contains(_storage, checkout.Path) ||
            !IsLegacyCheckout(checkout.Path, branch)) return null;
        var baseCommit = await DefaultCommitAsync(project, token);
        if (baseCommit is null) return null;
        var repository = await _workspace.GetRepositoryRootAsync(project, token);
        if (repository is null) return null;
        var file = ProjectFileResult.Read(project).File;
        return new(checkout.Path, project, path, branch, "HEAD",
            [new(repository, checkout.Path, baseCommit, file?.WorktreeSubmodules ?? "none", file?.WorktreeSparsePatternsPath)], []);
    }

    public async Task<bool> MeetsGitCleanupRuleAsync(ManagedProjectWorktree record, bool unchanged, bool integrated, CancellationToken token)
    {
        await ValidateAsync(record, token);
        var checkouts = await PresentCheckoutsAsync(record, token);
        if (checkouts.Length == 0) return unchanged;
        var allUnchanged = unchanged;
        var allIntegrated = integrated;
        var someCommitChanged = false;
        foreach (var checkout in checkouts)
        {
            await VerifyCheckoutAsync(record, checkout, token);
            var tip = await _git.ResolveCommitAsync(checkout.Source, $"refs/heads/{record.Branch}", token);
            if (tip is null) return false;
            someCommitChanged |= tip != checkout.BaseCommit;
            // An old captured base is not enough if the project is detached
            // or has switched to a branch that does not retain that commit.
            allUnchanged = allUnchanged && tip == checkout.BaseCommit &&
                await CurrentProjectBranchRetainsCommitAsync(checkout.Source, tip, token);
            if (allIntegrated)
            {
                var upstream = await DefaultCommitAsync(checkout.Source, token);
                allIntegrated = upstream is not null && await _git.IsAncestorAsync(checkout.Source, tip, upstream, token) ||
                    await _sourceControl.HasMergedHeadAsync(checkout.Path, record.Branch, tip, token);
            }
        }
        return allUnchanged || allIntegrated && someCommitChanged;
    }

    private async Task<bool> CurrentProjectBranchRetainsCommitAsync(string checkout, string tip, CancellationToken token)
    {
        var (code, output, _) = await _machine.RunAsync(checkout, "git", ["symbolic-ref", "--quiet", "HEAD"], token);
        var reference = output.TrimEnd('\r', '\n');
        if (code != 0 || !reference.StartsWith("refs/heads/", StringComparison.Ordinal) || reference.Any(char.IsControl))
            return false;
        if (await _git.ResolveWorktreeBaseCommitAsync(checkout, reference, token) is not { } projectHead)
            return false;
        var comparison = await _machine.RunAsync(checkout, "git", ["merge-base", "--is-ancestor", tip, projectHead],
            token, environment: new Dictionary<string, string> { ["GIT_NO_LAZY_FETCH"] = "1", ["GIT_ALLOW_PROTOCOL"] = "" });
        return comparison.ExitCode == 0;
    }

    /// <summary>Verifies live Git ownership before reusing a workspace. An occupied but
    /// unverified path is not a missing workspace and must not trigger restoration.</summary>
    public async Task<bool> IsPresentAsync(ManagedProjectWorktree record, CancellationToken token)
    {
        await ValidateAsync(record, token);
        var projectEntry = await _machine.EntryAsync(record.ProjectPath, token);
        if (projectEntry.Exists && !projectEntry.IsDirectory)
            throw new IOException($"The project folder path is occupied: {record.ProjectPath}");
        var present = projectEntry.IsDirectory;
        foreach (var checkout in record.Checkouts)
        {
            await _machine.EnsureWorkspacePathAsync(record.Root, checkout.Path, token);
            var entry = await _machine.EntryAsync(checkout.Path, token);
            if (entry.IsDirectory)
                await VerifyRegisteredCheckoutAsync(record, checkout, token);
            else if (entry.Exists)
                throw new IOException($"The checkout path is occupied: {checkout.Path}");
            else
                present = false;
        }
        return present;
    }

    public async Task<bool> IsOnDiskAsync(ManagedProjectWorktree record, CancellationToken token)
    {
        await ValidateAsync(record, token);
        return await _machine.DirectoryExistsAsync(record.Root, token);
    }

    private async Task<ManagedCheckout[]> PresentCheckoutsAsync(ManagedProjectWorktree record, CancellationToken token)
    {
        var present = new List<ManagedCheckout>();
        foreach (var checkout in record.Checkouts)
            if (await _machine.DirectoryExistsAsync(checkout.Path, token)) present.Add(checkout);
        return present.ToArray();
    }

    public async Task RestoreAsync(ManagedProjectWorktree record, ProjectConfiguration settings, CancellationToken token)
    {
        await ValidateAsync(record, token);
        if (record.UsesCustomLayout && !await IsPresentAsync(record, token))
        {
            var layout = (await ProjectFileResult.ReadAsync(_machine, record.ProjectRoot, token)).File?.WorktreeLayout;
            if (layout is null || !settings.IsLayoutApproved("create", layout.Create))
                throw new IOException("Approve the current t3.json create command before restoring this worktree.");
            record = await CreateCustomAsync(record, settings, layout, token, restoring: true);
        }

        // Validate every existing checkout and missing checkout's branch ownership
        // before restoring the first one. A stale path in the last repository
        // should never leave the first repository newly checked out.
        var missing = new List<(ManagedCheckout Checkout, string? ExistingTip)>();
        foreach (var checkout in record.Checkouts)
        {
            var entry = await _machine.EntryAsync(checkout.Path, token);
            if (entry.IsDirectory)
            {
                await VerifyCheckoutAsync(record, checkout, token);
                continue;
            }
            if (entry.Exists) throw new IOException($"The checkout path is occupied: {checkout.Path}");
            await WorktreeRepositorySelection.VerifyIndependentCheckoutsAsync([checkout.Source], _machine, _workspace, token);
            var existingTip = await _git.ResolveCommitAsync(checkout.Source, $"refs/heads/{record.Branch}", token);
            if (existingTip is not null && (await _workspace.ListWorktreesAsync(checkout.Source, token))
                    .Any(item => item.Branch == record.Branch && !_machine.SamePath(item.Path, checkout.Path)))
                throw new IOException($"Branch {record.Branch} is already checked out in another worktree.");
            if (existingTip is null && await _git.ResolveCommitAsync(checkout.Source, checkout.BaseCommit, token) != checkout.BaseCommit)
                throw new IOException($"Cannot restore the recorded base commit of {checkout.Source}.");
            missing.Add((checkout, existingTip));
        }

        await VerifyNestedLayoutAsync(missing.Select(item =>
            item.Checkout with { BaseCommit = item.ExistingTip ?? item.Checkout.BaseCommit }).ToArray(), token);
        var restored = new List<ManagedCheckout>();
        var preservedBranches = new HashSet<string>(_machine.PathComparer);
        try
        {
            foreach (var (checkout, existingTip) in missing.OrderBy(item => item.Checkout.Path.Length))
            {
                if (await _git.ResolveCommitAsync(checkout.Source, $"refs/heads/{record.Branch}", token) != existingTip)
                    throw new IOException($"The branch changed during restoration: {checkout.Source}");
                await AddCheckoutAsync(record, checkout, existingTip is not null, token);
                if (existingTip is not null) preservedBranches.Add(checkout.Source);
                restored.Add(checkout with { BaseCommit = existingTip ?? checkout.BaseCommit });
            }
            await EnsureLinksAsync(record, token);
            if (!await _machine.DirectoryExistsAsync(record.ProjectPath, token))
                throw new IOException($"Missing project folder: {record.ProjectPath}");
        }
        catch
        {
            await RollBackAsync(record, restored, preservedBranches, removeLayout: false);
            throw;
        }
    }

    public async Task RemoveAsync(ManagedProjectWorktree record, ProjectConfiguration settings,
        bool allowCustomCommand, CancellationToken token, bool automatic = false,
        Func<CancellationToken, Task>? validateBeforeRemoval = null)
    {
        await ValidateAsync(record, token);
        var present = (await PresentCheckoutsAsync(record, token)).OrderByDescending(checkout => checkout.Path.Length).ToArray();
        var safeHeads = new Dictionary<string, string>(_machine.PathComparer);
        foreach (var checkout in present)
        {
            await VerifyCheckoutAsync(record, checkout, token);
            var tip = await _git.ResolveCommitAsync(checkout.Path, "HEAD", token)
                ?? throw new IOException($"Could not resolve HEAD in {checkout.Path}.");

            var defaultCommit = await DefaultCommitAsync(checkout.Source, token);
            if (await _git.CleanupBlockerAsync(checkout.Path, record.Branch, checkout.BaseCommit, defaultCommit, NestedUnder(checkout), token,
                    (head, ct) => _sourceControl.HasMergedHeadAsync(checkout.Path, record.Branch, head, ct),
                    protectHiddenLocalFiles: true) is { } reason)
                throw new IOException(reason);
            safeHeads.Add(checkout.Path, tip);
        }

        if (record.UsesCustomLayout && await _machine.DirectoryExistsAsync(record.Root, token))
        {
            if (!allowCustomCommand)
                throw new IOException("This workspace uses a custom layout. Remove it manually in Project settings.");
            var file = await ProjectFileResult.ReadAsync(_machine, record.ProjectRoot, token);
            if (file.Error is { } error) throw new IOException(error);
            var command = file.File?.WorktreeLayout?.Remove;
            if (command is not null)
            {
                if (!settings.IsLayoutApproved("remove", command))
                    throw new IOException("Approve the current t3.json remove command before removing this workspace.");
                if (validateBeforeRemoval is not null) await validateBeforeRemoval(token);
                await RunLayoutAsync(record, command, token);
            }
        }

        foreach (var checkout in present)
        {
            if (!await _machine.DirectoryExistsAsync(checkout.Path, token)) continue;
            // Acquiring a local repo lease can wait behind another mutation.
            // Recheck ownership and hidden files only after that wait.
            var removal = await _git.RemoveValidatedWorktreeWithStatusAsync(checkout.Source, checkout.Path, force: false, async validationToken =>
                {
                    await VerifyCheckoutAsync(record, checkout, validationToken);
                    if (await _git.ResolveCommitAsync(checkout.Path, "HEAD", validationToken) != safeHeads[checkout.Path])
                        throw new IOException($"The branch changed during cleanup: {checkout.Path}");
                    // Recheck facts that Git's non-force removal cannot see, including
                    // overlooked files that appeared after whole-workspace preflight.
                    // Descendants were already processed in deepest-first order. Do not
                    // exclude their old paths: a separate checkout or data may now be there.
                    foreach (var nested in record.Checkouts.Where(item => !_machine.SamePath(item.Path, checkout.Path) &&
                                 _machine.Contains(checkout.Path, item.Path)))
                        if ((await _machine.EntryAsync(nested.Path, validationToken)).Exists)
                            throw new IOException($"The nested checkout path still contains local data: {nested.Path}");
                    if (await _git.LocalCleanupBlockerAsync(checkout.Path, record.Branch, [], validationToken,
                            protectHiddenLocalFiles: true) is { } reason)
                        throw new IOException(reason);
                    if (validateBeforeRemoval is not null) await validateBeforeRemoval(validationToken);
                    return true;
                }, token);
            if (removal == WorktreeRemovalStatus.ModifiedOrUntracked)
                throw new IOException($"Git kept the worktree at {checkout.Path} because it contains modified or untracked files.");
            if (removal != WorktreeRemovalStatus.Removed)
                throw new IOException($"Git kept the worktree at {checkout.Path}. Check its local files and submodules.");
        }
        if (!record.UsesCustomLayout)
        {
            foreach (var missing in record.Checkouts.Except(present))
                await RemoveMissingRegistrationAsync(record, missing, validateBeforeRemoval, token);
        }
        if (validateBeforeRemoval is not null) await validateBeforeRemoval(token);
        await RemoveEmptyLayoutAsync(record, token);
        if (await _machine.DirectoryExistsAsync(record.Root, token))
            throw new IOException($"The workspace still contains files: {record.Root}");

        string[] NestedUnder(ManagedCheckout checkout) => present
            .Where(item => item != checkout && _machine.Contains(checkout.Path, item.Path))
            .Select(item => _machine.Relative(checkout.Path, item.Path).Replace(Path.DirectorySeparatorChar, '/')).ToArray();
    }

    private async Task RemoveMissingRegistrationAsync(ManagedProjectWorktree record, ManagedCheckout checkout,
        Func<CancellationToken, Task>? validateBeforeRemoval, CancellationToken token)
    {
        await _machine.EnsureWorkspacePathAsync(record.Root, checkout.Path, token);
        if ((await _machine.EntryAsync(checkout.Path, token)).Exists) return;
        async Task<GitWorktreeEntry?> Registration(CancellationToken ct) =>
            (await _workspace.ListWorktreesAsync(checkout.Source, ct))
                .FirstOrDefault(item => _machine.SamePath(item.Path, checkout.Path));
        if (await Registration(token) is not { } expected) return;
        if (expected.Branch != record.Branch)
            throw new IOException($"Git does not own the expected checkout at {checkout.Path}.");

        // Remove only this recorded path, never prune every missing path in the repository.
        var removed = await _git.RemoveValidatedWorktreeAsync(checkout.Source, checkout.Path, force: false, async ct =>
        {
            if (validateBeforeRemoval is not null) await validateBeforeRemoval(ct);
            await _machine.EnsureWorkspacePathAsync(record.Root, checkout.Path, ct);
            return !(await _machine.EntryAsync(checkout.Path, ct)).Exists && await Registration(ct) == expected;
        }, token);
        if (!removed)
            throw new IOException($"Git kept the missing worktree registration at {checkout.Path}.");
    }

    private async Task<ManagedProjectWorktree> CreateCustomAsync(ManagedProjectWorktree record, ProjectConfiguration settings,
        ProjectWorktreeLayout layout, CancellationToken token, bool restoring = false)
    {
        await ValidateAsync(record, token);
        var existingBranches = new HashSet<string>(_machine.PathComparer);
        if (!restoring)
            foreach (var checkout in record.Checkouts)
                if (await _git.ResolveCommitAsync(checkout.Source, $"refs/heads/{record.Branch}", token) is not null)
                    existingBranches.Add(checkout.Source);
        await _machine.MakeDirectoryAsync(record.Root, token);
        try
        {
            await RunLayoutAsync(record, layout.Create, token);
            if (!await _machine.DirectoryExistsAsync(record.ProjectPath, token)) throw new IOException($"Missing project folder: {record.ProjectPath}");
            var checkouts = new List<ManagedCheckout>();
            foreach (var checkout in record.Checkouts)
                if ((await _machine.EntryAsync(_machine.Resolve(".git", checkout.Path), token)).Exists) checkouts.Add(checkout);
            if (restoring && checkouts.Count != record.Checkouts.Length)
                throw new IOException("The custom layout did not restore every recorded checkout.");
            foreach (var checkout in checkouts)
                await VerifyCheckoutAsync(record, checkout, token);
            return record with { Checkouts = checkouts.ToArray() };
        }
        catch when (!restoring)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            if (layout.Remove is { } command && settings.IsLayoutApproved("remove", command))
            {
                try { await RunLayoutAsync(record, command, timeout.Token); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
            }
            var registered = new List<ManagedCheckout>();
            foreach (var checkout in record.Checkouts)
            {
                try
                {
                    if (await _machine.DirectoryExistsAsync(checkout.Path, timeout.Token))
                    {
                        await VerifyCheckoutAsync(record, checkout, timeout.Token);
                        registered.Add(checkout);
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
            }
            await RollBackAsync(record, registered, existingBranches);
            throw;
        }
    }

    private async Task RunLayoutAsync(ManagedProjectWorktree record, string command, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var variables = new Dictionary<string, string>
        {
            ["T3_WORKTREE_ROOT"] = record.Root,
            ["T3_WORKTREE_PROJECT_PATH"] = record.ProjectPath,
            ["T3_WORKTREE_BRANCH"] = record.Branch,
            ["T3_WORKTREE_BASE"] = record.BaseRef,
            ["T3_WORKTREE_REPOSITORIES"] = string.Join('\n', record.LayoutRepositories ?? []),
            ["T3_PROJECT_ROOT"] = record.ProjectRoot
        };
        var result = await _machine.RunScriptAsync(record.ProjectRoot, command, variables, timeout.Token);
        if (result.ExitCode != 0) throw new IOException($"Worktree layout failed ({result.ExitCode}). {result.Output}");
    }

    private async Task VerifyNestedLayoutAsync(IReadOnlyList<ManagedCheckout> checkouts, CancellationToken token)
    {
        foreach (var child in checkouts)
        {
            var parent = checkouts.Where(item => !_machine.SamePath(item.Path, child.Path) &&
                _machine.Contains(item.Path, child.Path)).MaxBy(item => item.Path.Length);
            if (parent is null) continue;
            var relative = _machine.Relative(parent.Path, child.Path).Replace(Path.DirectorySeparatorChar, '/');
            if (!await _git.IsNestedPathUnoccupiedAsync(parent.Source, parent.BaseCommit, relative, token))
                throw new IOException($"A selected nested checkout overlaps tracked data or a submodule: {child.Source}");
        }
    }

    private async Task AddCheckoutAsync(ManagedProjectWorktree record, ManagedCheckout checkout, bool existingBranch, CancellationToken token)
    {
        await _machine.EnsureWorkspacePathAsync(record.Root, checkout.Path, token);
        if ((await _machine.EntryAsync(checkout.Path, token)).Exists) throw new IOException($"The checkout path is occupied: {checkout.Path}");
        await _machine.MakeDirectoryAsync(_machine.Parent(checkout.Path)!, token);
        var result = await _git.CreateWorktreeAsync(checkout.Source, record.Branch, checkout.BaseCommit, record.Root, token,
            checkout.Submodules, checkout.SparsePatterns, checkout.Path, existingBranch);
        if (!result.Success) throw new IOException($"{checkout.Source}: {result.ErrorMessage}");
    }

    private async Task VerifyCheckoutAsync(ManagedProjectWorktree record, ManagedCheckout checkout, CancellationToken token)
    {
        await _machine.EnsureWorkspacePathAsync(record.Root, checkout.Path, token);
        await VerifyRegisteredCheckoutAsync(record, checkout, token);
    }

    private async Task VerifyRegisteredCheckoutAsync(ManagedProjectWorktree record, ManagedCheckout checkout, CancellationToken token)
    {
        var entries = await _workspace.ListWorktreesAsync(checkout.Source, token);
        if (!entries.Any(entry => _machine.SamePath(entry.Path, checkout.Path) && entry.Branch == record.Branch))
            throw new IOException($"Git does not own the expected checkout at {checkout.Path}.");

        // Registration can outlive a directory that has moved or been replaced.
        // Compare the live checkout from Git itself, not just its recorded path.
        var owner = await _workspace.ReadWorktreeOwnershipAsync(checkout.Path, token);
        var sourceDirectory = await _workspace.GetCommonGitDirectoryAsync(checkout.Source, token);
        if (owner is null || sourceDirectory is null || !_machine.SamePath(owner.Root, checkout.Path) ||
            !_machine.SamePath(owner.CommonDirectory, sourceDirectory) || owner.Reference != $"refs/heads/{record.Branch}")
            throw new IOException($"The registered worktree no longer matches the live repository and branch at {checkout.Path}.");
    }

    private async Task RollBackAsync(ManagedProjectWorktree record, IEnumerable<ManagedCheckout> checkouts,
        HashSet<string>? existingBranches = null, bool removeLayout = true)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        foreach (var checkout in checkouts.Reverse())
        {
            try
            {
                if (await _git.RemoveValidatedWorktreeAsync(checkout.Source, checkout.Path, force: false, async validationToken =>
                    {
                        await VerifyCheckoutAsync(record, checkout, validationToken);
                        return await _git.ResolveCommitAsync(checkout.Path, "HEAD", validationToken) == checkout.BaseCommit &&
                            await _git.LocalCleanupBlockerAsync(checkout.Path, record.Branch, [], validationToken,
                                protectHiddenLocalFiles: true) is null;
                    }, timeout.Token) && existingBranches?.Contains(checkout.Source) != true)
                    await _git.DeleteNewBranchAsync(checkout.Source, record.Branch, checkout.BaseCommit, timeout.Token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
        }
        if (!removeLayout) return;
        try { await RemoveEmptyLayoutAsync(record, timeout.Token); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { }
    }

    private async Task PlanLinksAsync(string source, string destination, string[] repositories,
        List<ManagedWorkspaceLink> links, CancellationToken token)
    {
        foreach (var entry in await _machine.EntriesAsync(source, token))
        {
            var name = _machine.Name(entry);
            if (name == ".git" || repositories.Contains(entry, _machine.PathComparer)) continue;
            var path = _machine.Resolve(name, destination);
            if (repositories.Any(repository => _machine.Contains(entry, repository)))
            {
                await _machine.EnsureWorkspacePathAsync(source, entry, token);
                await PlanLinksAsync(entry, path, repositories, links, token);
            }
            else
                links.Add(new(entry, path));
        }
    }

    private async Task EnsureLinksAsync(ManagedProjectWorktree record, CancellationToken token)
    {
        await _machine.EnsureWorkspacePathAsync(record.Root, record.ProjectPath, token);
        if (record.Checkouts.All(item => !_machine.Contains(item.Path, record.ProjectPath)))
            await _machine.MakeDirectoryAsync(record.ProjectPath, token);
        foreach (var link in record.Links)
        {
            var parent = _machine.Parent(link.Path)!;
            await _machine.EnsureWorkspacePathAsync(record.Root, parent, token);
            if ((await _machine.EntryAsync(link.Path, token)).Exists) continue;
            await _machine.MakeDirectoryAsync(parent, token);
            await _machine.LinkAsync(link.Source, link.Path, token);
        }
    }

    private async Task RemoveEmptyLayoutAsync(ManagedProjectWorktree record, CancellationToken token)
    {
        foreach (var link in record.Links)
        {
            await _machine.EnsureWorkspacePathAsync(record.Root, _machine.Parent(link.Path)!, token);
            await _machine.RemoveLinkAsync(link.Source, link.Path, token);
        }
        var parents = new HashSet<string>(_machine.PathComparer);
        foreach (var path in record.Checkouts.Select(item => _machine.Parent(item.Path)!)
                     .Concat(record.Links.Select(item => _machine.Parent(item.Path)!)).Append(record.ProjectPath))
            for (var parent = path; parent != record.Root && _machine.Contains(record.Root, parent); parent = _machine.Parent(parent)!)
                parents.Add(parent);
        foreach (var parent in parents.OrderByDescending(path => path.Length))
            await _machine.RemoveEmptyDirectoryAsync(parent, token);
        await _machine.RemoveEmptyDirectoryAsync(record.Root, token);
    }

    private bool IsLegacyCheckout(string checkout, string branch)
    {
        var stem = _machine.Resolve(branch, _storage) + "-";
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return checkout.StartsWith(stem, comparison) && checkout.Length == stem.Length + 8 &&
            checkout[stem.Length..].All(char.IsAsciiHexDigit);
    }

    private async Task ValidateAsync(ManagedProjectWorktree record, CancellationToken token)
    {
        if (record.Host != _machine.Host ||
            !(_machine.PathComparer.Equals(_machine.Parent(record.Root), _storage) &&
                _machine.Name(record.Root).StartsWith("workspace-", StringComparison.Ordinal)) &&
            (_machine.IsRemote || !IsLegacyCheckout(record.Root, record.Branch)))
            throw new IOException("This workspace does not belong to the managed worktree directory.");
        await _machine.EnsureWorkspacePathAsync(record.Root, record.ProjectPath, token);
        await _machine.EnsureWorkspacePathAsync(_storage, record.Root, token);
        var destinations = new HashSet<string>(_machine.PathComparer);
        foreach (var checkout in record.Checkouts)
        {
            await _machine.EnsureWorkspacePathAsync(record.Root, checkout.Path, token);
            if (!destinations.Add(checkout.Path))
                throw new IOException($"The workspace contains a duplicate checkout path: {checkout.Path}");
        }
        foreach (var link in record.Links)
        {
            if (_machine.SamePath(link.Path, record.Root) || !destinations.Add(link.Path))
                throw new IOException($"The workspace contains a conflicting link path: {link.Path}");
            await _machine.EnsureWorkspacePathAsync(record.Root, _machine.Parent(link.Path)!, token);
        }
    }
}
