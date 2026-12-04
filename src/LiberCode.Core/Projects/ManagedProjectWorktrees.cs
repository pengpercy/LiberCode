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

public sealed class ManagedProjectWorktrees(string storage, ProjectMachine? machine = null)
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
        var prefix = await _workspace.GetRepositoryPrefixAsync(project, token);
        var projectRepository = prefix is null ? null : project;
        if (prefix is { Length: > 0 })
            foreach (var segment in prefix.Split('/', StringSplitOptions.RemoveEmptyEntries))
                projectRepository = _machine.Parent(projectRepository!)!;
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
        if (selected is not null && checkoutSources.Length > 0)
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
                ? await _git.ResolveCommitAsync(repository, requested, token) : null;
            if (commit is null && repository != projectRepository) commit = await DefaultCommitAsync(repository, token);
            if (commit is null)
                throw new IOException($"Cannot resolve {requested} in {repository}.");
            var target = Map(repository);
            checkouts.Add(new(repository, target, commit, mode, repository == projectRepository ? file?.WorktreeSparsePatternsPath : null));
        }
        if (file?.WorktreeLayout is { } layout)
        {
            if (!configuration.IsLayoutApproved("create", layout.Create))
                throw new IOException("Approve this t3.json worktree layout command in Project settings.");
            var declared = new ManagedProjectWorktree(root, project, workspaceProject, branch, baseRef ?? "HEAD",
                checkouts.ToArray(), [], true, repositories, _machine.Host);
            onPlanned?.Invoke(declared);
            return await CreateCustomAsync(declared, configuration, layout, token);
        }

        var links = new List<ManagedWorkspaceLink>();
        if (projectRepository is null)
            await PlanLinksAsync(project, workspaceProject, repositories, links, token);
        foreach (var folder in folders.Where(folder => !folder.IsRepository && !_machine.Contains(project, folder.Path)))
            links.Add(new(folder.Path, Map(folder.Path)));

        var record = new ManagedProjectWorktree(root, project, workspaceProject, branch, baseRef ?? "HEAD", checkouts.ToArray(), links.ToArray(), Host: _machine.Host);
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
            return record;
        }
        catch
        {
            await RollBackAsync(record, created);
            throw;
        }
    }

    private async Task<string?> DefaultCommitAsync(string repository, CancellationToken token)
    {
        foreach (var candidate in new[] { "refs/remotes/origin/HEAD", "refs/heads/main", "refs/heads/master", "HEAD" })
            if (await _git.ResolveCommitAsync(repository, candidate, token) is { } commit) return commit;
        return null;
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
            allUnchanged &= tip == checkout.BaseCommit;
            if (allIntegrated)
            {
                var upstream = await DefaultCommitAsync(checkout.Source, token);
                allIntegrated = upstream is not null && await _git.IsAncestorAsync(checkout.Source, tip, upstream, token) ||
                    await _sourceControl.HasMergedHeadAsync(checkout.Path, record.Branch, tip, token);
            }
        }
        return allUnchanged || allIntegrated && someCommitChanged;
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

        foreach (var checkout in record.Checkouts)
        {
            if (await _machine.DirectoryExistsAsync(checkout.Path, token))
            {
                await VerifyCheckoutAsync(record, checkout, token);
                continue;
            }
            var exists = await _git.ResolveCommitAsync(checkout.Source, $"refs/heads/{record.Branch}", token) is not null;
            await AddCheckoutAsync(record, checkout, exists, token);
        }
        await EnsureLinksAsync(record, token);
        if (!await _machine.DirectoryExistsAsync(record.ProjectPath, token))
            throw new IOException($"Missing project folder: {record.ProjectPath}");
    }

    public async Task RemoveAsync(ManagedProjectWorktree record, ProjectConfiguration settings,
        bool allowCustomCommand, CancellationToken token, bool automatic = false)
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
                    protectHiddenLocalFiles: automatic) is { } reason)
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
                await RunLayoutAsync(record, command, token);
            }
        }

        foreach (var checkout in present)
        {
            if (!await _machine.DirectoryExistsAsync(checkout.Path, token)) continue;
            await VerifyCheckoutAsync(record, checkout, token);
            if (await _git.ResolveCommitAsync(checkout.Path, "HEAD", token) != safeHeads[checkout.Path])
                throw new IOException($"The branch changed during cleanup: {checkout.Path}");
            // Recheck facts that Git's non-force removal cannot see, including
            // overlooked files that appeared after whole-workspace preflight.
            // Descendants were already processed in deepest-first order. Do not
            // exclude their old paths: a separate checkout or data may now be there.
            foreach (var nested in record.Checkouts.Where(item => !_machine.SamePath(item.Path, checkout.Path) &&
                         _machine.Contains(checkout.Path, item.Path)))
                if ((await _machine.EntryAsync(nested.Path, token)).Exists)
                    throw new IOException($"The nested checkout path still contains local data: {nested.Path}");
            if (automatic && await _git.LocalCleanupBlockerAsync(checkout.Path, record.Branch, [], token,
                    protectHiddenLocalFiles: true) is { } reason)
                throw new IOException(reason);
            // Git's non-force removal is the final check for ordinary concurrent modifications.
            if (!await _git.RemoveWorktreeAsync(checkout.Source, checkout.Path, force: false, token))
                throw new IOException($"Git kept the worktree at {checkout.Path}. Check its local files and submodules.");
        }
        await RemoveEmptyLayoutAsync(record, token);
        if (await _machine.DirectoryExistsAsync(record.Root, token))
            throw new IOException($"The workspace still contains files: {record.Root}");

        string[] NestedUnder(ManagedCheckout checkout) => present
            .Where(item => item != checkout && _machine.Contains(checkout.Path, item.Path))
            .Select(item => _machine.Relative(checkout.Path, item.Path).Replace(Path.DirectorySeparatorChar, '/')).ToArray();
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
        HashSet<string>? existingBranches = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        foreach (var checkout in checkouts.Reverse())
        {
            try
            {
                await VerifyCheckoutAsync(record, checkout, timeout.Token);
                if (await _git.RemoveWorktreeAsync(checkout.Source, checkout.Path, force: true, timeout.Token) &&
                    existingBranches?.Contains(checkout.Source) != true)
                    await _git.DeleteBranchAsync(checkout.Source, record.Branch, timeout.Token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
        }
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
                await PlanLinksAsync(entry, path, repositories, links, token);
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
        await _machine.EnsureWorkspacePathAsync(_storage, record.ProjectPath, token);
    }
}
