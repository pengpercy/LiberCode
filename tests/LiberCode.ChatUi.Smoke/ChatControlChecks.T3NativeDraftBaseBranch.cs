using System.Reflection;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeDraftBaseBranch()
    {
        var project = new ProjectOption("draft-branch-fixture", "Fixture", "offline", "/synthetic/draft-branch");
        var options = new WorktreeDraftOptions(project, () => null, () => null, _ => null);
        var submittedBranch = typeof(WorktreeDraftOptions).GetProperty("BaseBranchOverride",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        string? BranchOverride() => (string?)submittedBranch.GetValue(options);
        var worktree = options.WorkspaceModes.Single(mode => mode.Value == "worktree");
        options.WorkspaceMode = worktree;
        options.BaseBranch = "previous-fixture";
        Require(BranchOverride() == "previous-fixture", "synthetic worktree draft starts with its original branch");
        options.BaseBranch = "feature-fixture";
        Require(BranchOverride() == "feature-fixture" && ReferenceEquals(options.WorkspaceMode, worktree),
            "editing only the draft base branch preserves the selected worktree mode");

        options.WorkspaceMode = options.WorkspaceModes.Single(mode => mode.Value == "local");
        Require(BranchOverride() is null && options.BaseBranch == "feature-fixture",
            "local mode does not apply the pending worktree branch");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var scratch = Directory.CreateTempSubdirectory("libercode-new-thread-ref-");
        try
        {
            var checkout = scratch.CreateSubdirectory("private checkout root").FullName;
            Complete(Git(checkout, "init", "-b", "main"));
            Complete(Git(checkout, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "-c", $"core.hooksPath={Path.Combine(checkout, ".no-hooks")}",
                "commit", "-qm", "starter", "--allow-empty"));
            using var store = new LiberCode.Core.Persistence.SqliteOrchestrationEngine(Path.Combine(scratch.FullName, "workspace.sqlite"));
            var workspace = new MainWindowViewModel(store);
            var selected = new ProjectOption("fixture-local", "Selected fixture project", "local", checkout);
            var check = typeof(MainWindowViewModel).GetMethod("VerifyNewThreadBaseBranchAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            Task Verify(string branch) => (Task)check.Invoke(workspace, [selected, branch, Array.Empty<string>()])!;

            var beforeView = workspace.Threads.Select(thread => thread.ThreadId).ToArray();
            var beforeStore = store.ListThreads().Select(thread => thread.ThreadId).ToArray();
            const string missing = "fixture/deleted-source";
            string? error = null;
            try { Complete(Verify(missing)); }
            catch (InvalidOperationException ex) { error = ex.Message; }
            Require(error is not null && error.Contains(missing, StringComparison.Ordinal) &&
                error.Contains(selected.Name, StringComparison.Ordinal) && !error.Contains(checkout, StringComparison.Ordinal),
                "A restored missing base identifies its ref and selected project without leaking the checkout location.");
            Complete(Git(checkout, "update-ref", "refs/remotes/west/feature/queued", "HEAD"));
            Complete(Verify("feature/queued"));
            Require(workspace.Threads.Select(thread => thread.ThreadId).SequenceEqual(beforeView) &&
                store.ListThreads().Select(thread => thread.ThreadId).SequenceEqual(beforeStore) &&
                !File.Exists(Path.Combine(checkout, ".git", "FETCH_HEAD")),
                "Preflight validates the same short ref the managed worktree accepts without starting a conversation or fetching.");
        }
        finally { scratch.Delete(recursive: true); }

        async Task Git(string directory, params string[] args)
        {
            var result = await LiberCode.Core.Projects.ProjectMachine.Local.RunAsync(directory, "git", args, deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" });
            Require(result.ExitCode == 0, $"fixture Git command succeeds: {result.StdErr}");
        }

        static void Complete(Task task)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(10)) Pump(10);
            Require(task.IsCompleted, "the isolated draft preflight completed");
            task.GetAwaiter().GetResult();
        }
    }
}
