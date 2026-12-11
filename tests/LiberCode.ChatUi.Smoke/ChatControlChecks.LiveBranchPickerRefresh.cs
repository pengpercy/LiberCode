using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void RefreshSharedWorktreeBranchMetadata()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-picker-shared-worktree-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        SqliteOrchestrationEngine? store = null;
        try
        {
            var project = directory.CreateSubdirectory("source").FullName;
            var linked = Path.Combine(directory.FullName, "linked checkout");
            var sibling = Path.Combine(directory.FullName, "separate checkout");
            Git(project, "init", "-qb", "fixture-main");
            Git(project, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c",
                "commit.gpgsign=false", "commit", "-qm", "fixture", "--allow-empty");
            Git(project, "worktree", "add", "-qb", "before-sync", "--", linked);
            Git(project, "worktree", "add", "-qb", "sibling-branch", "--", sibling);

            store = new SqliteOrchestrationEngine(Path.Combine(directory.FullName, "fixture.sqlite"));
            const string projectId = "branch-sync-fixture";
            store.WriteSetting("project.location:" + projectId, project);
            var focused = store.CreateThread(projectId, "Git fixture", "Focused linked thread", Selection);
            var activePeer = store.CreateThread(projectId, "Git fixture", "Shared live thread", Selection);
            var archived = store.CreateThread(projectId, "Git fixture", "Shared archived thread", Selection);
            var moved = store.CreateThread(projectId, "Git fixture", "Shared thread concurrently moved", Selection);
            var primary = store.CreateThread(projectId, "Git fixture", "Primary checkout thread", Selection);
            var other = store.CreateThread(projectId, "Git fixture", "Sibling checkout thread", Selection);
            var archivedState = new ThreadUiState(false, true, true, null, false, 7, "other-old-label", linked);
            store.WriteThreadUiStates([
                new(focused.ThreadId, new(false, false, false, null, true, null, "before-sync", linked)),
                new(activePeer.ThreadId, new(false, false, false, null, true, null, "before-sync", linked)),
                new(archived.ThreadId, archivedState),
                new(moved.ThreadId, new(false, false, false, null, true, null, "before-sync", linked)),
                new(primary.ThreadId, new(false, false, false, null, true, null, "fixture-main", null)),
                new(other.ThreadId, new(false, false, false, null, true, null, "sibling-branch", sibling))
            ]);

            workspace = new MainWindowViewModel(store) { ActiveThread = focused };
            var details = new ThreadDetails { DataContext = workspace };
            window = new Window { Width = 450, Height = 720, Content = details };
            window.Show();
            Wait(() => workspace.IsDetailsGitAvailable && workspace.DetailsBranchName == "before-sync",
                "the initial linked branch is visible");
            var movedState = new ThreadUiState(false, false, false, null, true, null, "sibling-branch", sibling);
            store.WriteThreadUiStates([new(moved.ThreadId, movedState)]);
            Git(linked, "branch", "-m", "after-sync");
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            picker.Flyout!.ShowAt(picker);
            Wait(() => workspace.DetailsBranchName == "after-sync", "the picker reads the externally renamed worktree branch");
            var states = store.ReadThreadUiStates();
            Require(states[focused.ThreadId].Branch == "after-sync" && states[activePeer.ThreadId].Branch == "after-sync" &&
                    states[archived.ThreadId] == (archivedState with { Branch = "after-sync" }),
                "Shared live and archived worktree threads adopt the new branch without rewriting their preferences.");
            Require(states[primary.ThreadId].Branch == "fixture-main" && states[other.ThreadId].Branch == "sibling-branch",
                "Root and sibling checkout thread metadata is unchanged.");
            Require(states[moved.ThreadId] == movedState, "A stale observation cannot overwrite a persisted move.");
            picker.Flyout.Hide();

            ChangingBranchDuringRefresh(workspace, store, picker, linked, focused.ThreadId, activePeer.ThreadId,
                previous: "after-sync", observed: "first-rename", newest: "second-rename", fromPicker: false);
            ChangingBranchDuringRefresh(workspace, store, picker, linked, focused.ThreadId, activePeer.ThreadId,
                previous: "second-rename", observed: "first-picker-rename", newest: "second-picker-rename", fromPicker: true);

            Git(linked, "switch", "--detach");
            workspace.RefreshThreadDetails();
            Wait(() => workspace.DetailsBranchName == "HEAD", "the details observe that the linked checkout is detached");
            Require(store.ReadThreadUiStates()[focused.ThreadId].Branch == "second-picker-rename",
                "A detached checkout does not overwrite the last known thread branch.");
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            store?.Dispose();
            directory.Delete(recursive: true);
        }

        static void Git(string directory, params string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var task = ProjectMachine.Local.RunAsync(directory, "git", args, timeout.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file",
                    ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" });
            Wait(() => task.IsCompleted, "local Git fixture completes");
            Require(task.GetAwaiter().GetResult().ExitCode == 0, "local Git fixture succeeds");
        }

        static void Wait(Func<bool> condition, string description)
        {
            var timer = Stopwatch.StartNew();
            while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5)) Pump(15);
            Require(condition(), description);
        }
    }

    private static void ChangingBranchDuringRefresh(MainWindowViewModel workspace, SqliteOrchestrationEngine store,
        Button picker, string linked, string focusedId, string peerId, string previous, string observed, string newest,
        bool fromPicker)
    {
        var renameInjected = 0;
        var backend = new GitWorkspaceService(new ProjectMachine(command: async (at, executable, args, input, environment, token) =>
        {
            var result = await ProjectMachine.Local.RunAsync(at, executable, args, token, input, environment);
            if (args.SequenceEqual(new[] { "rev-parse", "--abbrev-ref", "HEAD" }) && result.ExitCode == 0 &&
                result.StdOut.TrimEnd('\r', '\n') == observed && ProjectMachine.Local.SamePath(at, linked) &&
                Interlocked.Exchange(ref renameInjected, 1) == 0)
            {
                // The initial branch value came from real Git. Rename it again
                // before returning that observation so refresh cannot rely on a sleep or fake result.
                var rename = await ProjectMachine.Local.RunAsync(linked, "git", ["branch", "-m", newest], token,
                    environment: OfflineGit);
                Require(rename.ExitCode == 0, $"second fixture rename succeeds: {rename.StdErr}");
            }
            return result;
        }));
        var gitField = typeof(MainWindowViewModel).GetField("_gitWorkspace", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var original = gitField.GetValue(workspace);
        gitField.SetValue(workspace, backend);
        try
        {
            RunGit("branch", "-m", observed);
            if (fromPicker) picker.Flyout!.ShowAt(picker);
            else workspace.RefreshThreadDetails();
            Wait(() => workspace.DetailsBranchName == observed, "the initial details snapshot reached the presenter");
            Require(Volatile.Read(ref renameInjected) == 1 && RunGit("branch", "--show-current") == newest,
                "the disposable worktree had a second branch rename after the initial observation");
            var state = store.ReadThreadUiStates();
            Require(state[focusedId].Branch == previous && state[peerId].Branch == previous,
                "An obsolete Git branch observation cannot be persisted after a second rename.");
        }
        finally
        {
            if (fromPicker) picker.Flyout?.Hide();
            gitField.SetValue(workspace, original);
        }

        workspace.RefreshThreadDetails();
        Wait(() => workspace.DetailsBranchName == newest &&
            store.ReadThreadUiStates()[focusedId].Branch == newest &&
            store.ReadThreadUiStates()[peerId].Branch == newest,
            "the next stable observation correctly updates both shared threads");

        string RunGit(params string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var task = ProjectMachine.Local.RunAsync(linked, "git", args, timeout.Token, environment: OfflineGit);
            Wait(() => task.IsCompleted, "local fixture Git command completes");
            var result = task.GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> condition, string description)
        {
            var timer = Stopwatch.StartNew();
            while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5)) Pump(15);
            Require(condition(), description);
        }
    }

    private static readonly IReadOnlyDictionary<string, string> OfflineGit = new Dictionary<string, string>
    {
        ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_NOSYSTEM"] = "1",
        ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null"
    };

    internal static void LiveBranchPickerRefresh()
    {
        var checkout = Directory.CreateTempSubdirectory("libercode-live-branch-picker-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        var previous = Environment.GetEnvironmentVariable("GH_REPO");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            RefreshSharedWorktreeBranchMetadata();
            Git("init", "-qb", "fixture-main");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c",
                "commit.gpgsign=false", "commit", "-qm", "fixture", "--allow-empty");
            Git("branch", "feature/ΟΣΑ");

            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(workspace, checkout.FullName) is null, "local fixture is selected");
            var details = new ThreadDetails { DataContext = workspace };
            window = new Window { Width = 450, Height = 720, Content = details };
            window.Show();
            Await(() => workspace.IsDetailsGitAvailable && workspace.DetailsBranches.Contains("fixture-main"),
                "the real branch picker displays its initial local checkout");

            Git("switch", "-qc", "fixture-external");
            var branch = details.FindControl<Button>("BranchDropdownButton")!;
            branch.Flyout!.ShowAt(branch);
            Await(() => workspace.DetailsBranchName == "fixture-external" &&
                workspace.DetailsBranches.Contains("fixture-external"),
                "Opening the branch picker refreshes the checkout changed outside the app.");
            Require(workspace.DetailsBranches.Contains("fixture-main"), "the previous branch remains selectable");
            var picker = (branch.Flyout as Flyout)?.Content as StackPanel;
            var search = picker?.Children.OfType<TextBox>().SingleOrDefault();
            var choices = picker?.Children.OfType<ScrollViewer>().SingleOrDefault()?.Content as ItemsControl;
            Require(search is not null && choices is not null,
                "The native branch picker exposes a search box for exact local branch identities.");
            foreach (var query in new[] { "feature/ΟΣ", "feature/οσ", "feature/ος" })
            {
                search!.Text = query;
                Await(() => choices!.Items.Cast<string>().SequenceEqual(new[] { "feature/ΟΣΑ" }),
                    "The actual picker finds the Greek branch with uppercase, ordinary and final sigma.");
            }
            search!.Text = "";
            Await(() => choices!.Items.Cast<string>().Contains("fixture-main"), "clearing the query shows the full local list");
            branch.Flyout.Hide();
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("GH_REPO", previous);
            checkout.Delete(recursive: true);
        }

        void Git(params string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var task = ProjectMachine.Local.RunAsync(checkout.FullName, "git", args, timeout.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file",
                    ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" });
            Await(() => task.IsCompleted, "local Git fixture completes");
            var result = task.GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "local Git fixture succeeds");
        }

        static void Await(Func<bool> condition, string description)
        {
            var timer = Stopwatch.StartNew();
            while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5)) Pump(15);
            Require(condition(), description);
        }
    }
}
