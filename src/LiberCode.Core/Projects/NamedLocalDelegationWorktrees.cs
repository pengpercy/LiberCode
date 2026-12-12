using LiberCode.Core.Git;

namespace LiberCode.Core.Projects;

public sealed partial class ManagedProjectWorktrees
{
    /// <summary>Builds a named local child only from explicitly registered repositories inside the parent project.</summary>
    internal async Task<ManagedProjectWorktree?> TryCreateNamedLocalDelegationAsync(string directory, ProjectConfiguration configuration,
        string? expectedParentBranch, string childBranch, CancellationToken token)
    {
        if (_machine.IsRemote || configuration.Archived || !string.IsNullOrEmpty(configuration.RemoteHost) ||
            !_machine.IsAbsolute(directory)) return null;
        var parent = await _workspace.ReadWorktreeOwnershipAsync(directory, token);
        if (parent is null || !_machine.SamePath(parent.Root, directory)) return null;
        const string heads = "refs/heads/";
        if (!parent.Reference.StartsWith(heads, StringComparison.Ordinal)) return null;
        var branch = parent.Reference[heads.Length..];
        var companions = new HashSet<string>(_machine.PathComparer);
        foreach (var folder in configuration.Folders.Take(ProjectWorkspace.MaximumTrackedFolders))
        {
            var candidate = await ProjectWorkspace.ResolveFolderAsync(_machine, parent.Root, folder.Path, token);
            if (candidate is null || _machine.SamePath(parent.Root, candidate) || !_machine.Contains(parent.Root, candidate) ||
                (configuration.WorktreeExcludedRepositories ?? []).Any(excluded => _machine.SamePath(excluded, candidate)))
                continue;
            if (await _workspace.GetRepositoryRootAsync(candidate, token) is { } actual && _machine.SamePath(actual, candidate))
            {
                await _machine.EnsureWorkspacePathAsync(parent.Root, candidate, token);
                companions.Add(actual);
            }
        }
        if (companions.Count == 0) return null;
        if (companions.Count >= DefaultRepositoryLimit ||
            expectedParentBranch is not null && expectedParentBranch != branch ||
            !await _git.IsExactBranchNameAsync(parent.Root, branch, token))
            throw new IOException("The parent branch or the explicitly registered repository set cannot be verified.");

        var emptyHooks = Directory.CreateTempSubdirectory("libercode-named-delegation-hooks-");
        try
        {
            var safeMachine = CreateRestrictedDelegateMachine(emptyHooks.FullName);
            var safe = new ManagedProjectWorktrees(_storage, safeMachine);
            var sources = new[] { parent.Root }.Concat(companions).ToArray();
            await WorktreeRepositorySelection.VerifyIndependentCheckoutsAsync(sources, safeMachine, safe._workspace, token);
            var root = _machine.Resolve($"workspace-{Guid.NewGuid():N}", _storage);
            var identities = new Dictionary<string, (string Common, string Tip)>(_machine.PathComparer);
            var mapped = new List<ManagedCheckout>();
            foreach (var source in sources)
            {
                var common = await safe._workspace.GetCommonGitDirectoryAsync(source, token)
                    ?? throw new IOException("The registered repository no longer has a common Git directory.");
                var revision = await safe._git.ResolveWorktreeBaseCommitAsync(source, parent.Reference, token)
                    ?? throw new IOException("The parent's named branch is missing from a registered repository.");
                var target = _machine.SamePath(source, parent.Root) ? root :
                    _machine.Resolve(_machine.Relative(parent.Root, source), root);
                identities.Add(source, (common, revision));
                mapped.Add(new(source, target, revision, "none", null));
            }

            var child = new ManagedProjectWorktree(root, parent.Root, root, childBranch, branch,
                mapped.OrderBy(checkout => checkout.Path.Length).ToArray(), []);
            await safe.VerifyNestedLayoutAsync(child.Checkouts, token);
            await safe.ValidateAsync(child, token);
            await RecheckAsync(token);
            var created = new List<ManagedCheckout>();
            try
            {
                foreach (var checkout in child.Checkouts)
                {
                    await safe.AddCheckoutAsync(child, checkout, existingBranch: false, token);
                    created.Add(checkout);
                }
                await RecheckAsync(token);
                foreach (var checkout in child.Checkouts)
                {
                    await safe.VerifyCheckoutAsync(child, checkout, token);
                    if (await safe._git.ResolveWorktreeBaseCommitAsync(checkout.Path, "HEAD", token) != checkout.BaseCommit)
                        throw new IOException("A delegated checkout no longer matches its pinned start commit.");
                }
                return child;
            }
            catch
            {
                await safe.RollBackAsync(child, created);
                throw;
            }

            async Task RecheckAsync(CancellationToken ct)
            {
                if (await safe._workspace.ReadWorktreeOwnershipAsync(parent.Root, ct) != parent ||
                    await safe._git.ResolveWorktreeBaseCommitAsync(parent.Root, "HEAD", ct) != identities[parent.Root].Tip)
                    throw new IOException("The parent branch changed before the delegated worktree was ready.");
                foreach (var (source, identity) in identities)
                {
                    var currentRoot = await safe._workspace.GetRepositoryRootAsync(source, ct);
                    var currentCommon = await safe._workspace.GetCommonGitDirectoryAsync(source, ct);
                    if (currentRoot is null || !_machine.SamePath(currentRoot, source) || currentCommon is null ||
                        !_machine.SamePath(currentCommon, identity.Common) ||
                        await safe._git.ResolveWorktreeBaseCommitAsync(source, parent.Reference, ct) != identity.Tip)
                        throw new IOException("A registered repository's named branch changed during delegation.");
                }
            }
        }
        finally { RemoveEmptyHooksDirectory(emptyHooks); }
    }

    internal async Task DiscardUnstartedNamedDelegationAsync(ManagedProjectWorktree child)
    {
        var emptyHooks = Directory.CreateTempSubdirectory("libercode-named-delegation-hooks-");
        try
        {
            var safe = new ManagedProjectWorktrees(_storage, CreateRestrictedDelegateMachine(emptyHooks.FullName));
            await safe.RollBackAsync(child, child.Checkouts);
        }
        finally { RemoveEmptyHooksDirectory(emptyHooks); }
    }

    private ProjectMachine CreateRestrictedDelegateMachine(string emptyHooks) => new(command: async (directory, executable, arguments,
        input, inherited, token) =>
    {
        if (executable != "git") throw new IOException("Named delegation preparation only runs the local Git executable.");
        var options = inherited?.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal) ?? [];
        options["GIT_ALLOW_PROTOCOL"] = "";
        options["GIT_NO_LAZY_FETCH"] = "1";
        options["GIT_OPTIONAL_LOCKS"] = "0";
        options["GIT_CONFIG_NOSYSTEM"] = "1";
        options["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        options["GIT_CONFIG_COUNT"] = "0";
        options["GIT_CONFIG_PARAMETERS"] = "";
        foreach (var key in Environment.GetEnvironmentVariables().Keys.Cast<object>().OfType<string>()
            .Concat(options.Keys).Where(key => key.StartsWith("GIT_TRACE", StringComparison.Ordinal)).ToArray())
            options[key] = "0";
        string[] guards = ["-c", $"core.hooksPath={emptyHooks}", "-c", "core.fsmonitor=false", "-c", "submodule.recurse=false",
            "-c", "trace2.normalTarget=", "-c", "trace2.perfTarget=", "-c", "trace2.eventTarget="];
        if (arguments.Count < 2 || arguments[0] != "worktree" || arguments[1] != "add")
            return await _machine.RunAsync(directory, "git", [..guards, ..arguments], token, input, options);

        // Hold Git's ordinary configuration write lock across a restricted
        // checkout. Reject includes, checkout-specific configuration, and any
        // external filter before reading the repository's working files.
        var common = await _machine.RunAsync(directory, "git",
            [..guards, "rev-parse", "--path-format=absolute", "--git-common-dir"], token, environment: options);
        var commonPath = common.StdOut.TrimEnd('\r', '\n');
        if (common.ExitCode != 0 || !Path.IsPathFullyQualified(commonPath) || commonPath.Any(char.IsControl))
            throw new IOException("Cannot verify the ordinary repository's Git configuration.");
        var config = Path.Combine(commonPath, "config");
        if ((File.GetAttributes(config) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("A linked Git configuration cannot be verified for named delegation.");
        var lockPath = config + ".lock";
        var proof = Guid.NewGuid().ToString("N");
        try
        {
            await using (var lease = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            {
                var bytes = System.Text.Encoding.ASCII.GetBytes(proof);
                await lease.WriteAsync(bytes, CancellationToken.None);
                await lease.FlushAsync(CancellationToken.None);
                token.ThrowIfCancellationRequested();
                var forbidden = await _machine.RunAsync(directory, "git",
                    [..guards, "config", "--local", "--no-includes", "--get-regexp", @"^(filter\.|include\.|includeif\.|extensions\.worktreeconfig$)"],
                    token, environment: options);
                if (forbidden.ExitCode != 1)
                    throw new IOException("Named delegation requires Git configuration without includes, checkout filters, or per-worktree overrides.");
                return await _machine.RunAsync(directory, "git", [..guards, ..arguments], token, input, options);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(lockPath) && new FileInfo(lockPath).Length == proof.Length && File.ReadAllText(lockPath) == proof)
                    File.Delete(lockPath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    });

    private static void RemoveEmptyHooksDirectory(DirectoryInfo directory)
    {
        try { directory.Delete(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
