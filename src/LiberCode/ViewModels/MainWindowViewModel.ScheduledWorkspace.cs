using LiberCode.Core.Automation;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

internal sealed record ScheduledWorkspaceTarget(string Path, string? Branch, bool IsManagedWorktree);

public sealed partial class MainWindowViewModel
{
    private async Task<ScheduledWorkspaceTarget?> PrepareScheduledWorkspaceAsync(
        ScheduledTaskRecord task, ProjectOption project, CancellationToken token, Func<bool>? remainsAuthorized = null)
    {
        var configuration = project.Configuration;
        var projectPath = project.Location;
        bool StillApproved() => Projects.Contains(project) && !project.IsArchived && project.Id == task.ProjectId &&
            project.Configuration == configuration && project.Location == projectPath &&
            string.Equals(configuration.RemoteHost ?? "", task.EnvironmentHost ?? "", StringComparison.Ordinal) &&
            (remainsAuthorized?.Invoke() ?? true);

        if (!StillApproved()) throw new IOException("The scheduled project or its saved machine has changed.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var ct = timeout.Token;
        var machine = ProviderSetup.ProjectMachineFor(configuration.RemoteHost);

        if (task.WorkspaceMode != "worktree")
        {
            var target = await VerifyScheduledWorkspaceAsync(machine, projectPath, task.WorkspaceMode, task.WorkspaceCheckout, ct);
            if (!StillApproved()) throw new IOException("The scheduled project or its saved machine has changed.");
            return target;
        }

        if (task.WorkspaceCheckout is not null || string.IsNullOrEmpty(task.WorkspaceBaseBranch) || PersistentEngine is not { } store)
            throw new IOException("The scheduled managed worktree configuration is unavailable.");

        await _worktreeMaintenance.WaitAsync(ct);
        try
        {
            if (!StillApproved() || !machine.IsAbsolute(projectPath) ||
                !await machine.DirectoryExistsAsync(projectPath, ct) ||
                await new GitWorkspaceService(machine).GetRepositoryRootAsync(projectPath, ct) is null)
                throw new IOException("The scheduled project has no available Git checkout.");

            // Built-in isolated Git only: do not load repository layout commands, sparse
            // definitions, submodules, or setup actions for a scheduled run.
            var safeMachine = WithoutScheduledGitHooks(machine);
            var selectedRef = task.WorkspaceBaseBranch;
            var baseRef = selectedRef.StartsWith("refs/heads/", StringComparison.Ordinal) ||
                selectedRef.StartsWith("refs/remotes/", StringComparison.Ordinal)
                ? selectedRef : "refs/heads/" + selectedRef;
            if (await new WorktreeManager(safeMachine).ResolveCommitAsync(projectPath, baseRef, ct) is null)
                throw new IOException("The selected scheduled-worktree base branch is unavailable.");

            var manager = machine.IsRemote ? await WorktreeManagerForAsync(safeMachine, ct) :
                new ManagedProjectWorktrees(ManagedWorktreeDirectory, safeMachine);
            var plainLayout = new ProjectFile(null, null, "none", null, null, null);
            ManagedProjectWorktree? planned = null;
            try
            {
                var record = await manager.CreateAsync(projectPath, configuration with { Folders = [] }, plainLayout,
                    $"libercode/session-{Guid.NewGuid():N}", baseRef, ct,
                    pending =>
                    {
                        if (!StillApproved()) throw new IOException("The scheduled project or its saved machine has changed.");
                        ct.ThrowIfCancellationRequested();
                        store.WriteManagedWorktree(project.Id, pending);
                        planned = pending;
                    }, new HashSet<string>(machine.PathComparer));
                if (!StillApproved()) throw new IOException("The scheduled project or its saved machine has changed.");
                ct.ThrowIfCancellationRequested();
                return new(record.ProjectPath, record.Branch, true);
            }
            finally
            {
                if (planned is not null && !machine.IsRemote && !Directory.Exists(planned.Root))
                    store.ForgetManagedWorktree(planned.ProjectPath);
                Settings.RefreshManagedWorktrees();
            }
        }
        finally { _worktreeMaintenance.Release(); }
    }

    internal static ProjectMachine WithoutScheduledGitHooks(ProjectMachine machine) =>
        new(machine.Host, (directory, executable, args, input, environment, token) =>
            machine.RunAsync(directory, executable,
                executable == "git" ? ["-c", "core.hooksPath=/dev/null", .. args] : args,
                token, input, environment));

    internal static async Task<ScheduledWorkspaceTarget?> VerifyScheduledWorkspaceAsync(ProjectMachine machine,
        string projectPath, string? mode, string? checkout, CancellationToken token)
    {
        if (!machine.IsAbsolute(projectPath) || !await machine.DirectoryExistsAsync(projectPath, token))
            throw new IOException("The scheduled project folder is unavailable.");

        if (mode is null or "project")
        {
            if (checkout is not null) throw new IOException("The scheduled project target is invalid.");
            token.ThrowIfCancellationRequested();
            return null;
        }

        if (mode != "checkout" || string.IsNullOrEmpty(checkout) || !machine.IsAbsolute(checkout) ||
            !string.Equals(checkout, machine.Resolve(checkout, machine.IsRemote ? "/" : projectPath), StringComparison.Ordinal))
            throw new IOException("The scheduled checkout path is invalid.");

        if (await ScheduledCheckoutIdentity.FindAsync(machine, projectPath, checkout, token) is not { } known)
            throw new IOException("The scheduled checkout is not registered to this project.");

        token.ThrowIfCancellationRequested();
        return new(checkout, known.Branch, false);
    }
}
