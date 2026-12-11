using System.Diagnostics;
using System.Reflection;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void PullKeepsSelectedBranch()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/git") || !File.Exists("/bin/sh")) return;
        var fixture = Directory.CreateTempSubdirectory("libercode-local-pull-branch-");
        var root = fixture.FullName;
        var checkout = Path.Combine(root, "checkout");
        var remote = Path.Combine(root, "remote");
        var maker = Path.Combine(root, "maker");
        var signal = Path.Combine(root, "pull-entered");
        var release = Path.Combine(root, "pull-release");
        var switchSignal = Path.Combine(root, "switch-entered");
        var switchRelease = Path.Combine(root, "switch-release");
        var holdSwitch = Path.Combine(root, "hold-switch");
        var bin = fixture.CreateSubdirectory("bin").FullName;
        var vars = new Dictionary<string, string?>
        {
            ["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
            ["LIBERCODE_FIXTURE_PULL_ENTERED"] = signal,
            ["LIBERCODE_FIXTURE_PULL_RELEASE"] = release,
            ["LIBERCODE_FIXTURE_SWITCH_ENTERED"] = switchSignal,
            ["LIBERCODE_FIXTURE_SWITCH_RELEASE"] = switchRelease,
            ["LIBERCODE_FIXTURE_HOLD_SWITCH"] = holdSwitch,
            ["GH_REPO"] = null,
        };
        var saved = vars.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        var gitEnvironment = new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file",
            ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_NOSYSTEM"] = "1" };
        MainWindowViewModel? workspace = null;
        Task? pull = null;
        Task? delayedSwitch = null;
        Task? switchedViewPull = null;
        try
        {
            Git(root, "init", "--bare", "-qb", "main", remote);
            Git(root, "init", "-qb", "main", maker);
            Commit("first");
            Git(maker, "remote", "add", "origin", remote);
            Git(maker, "push", "origin", "main");
            Git(root, "clone", "-q", remote, checkout);
            Git(checkout, "branch", "separate");
            var original = Git(checkout, "rev-parse", "HEAD");
            Commit("next");
            Git(maker, "push", "origin", "main");
            var target = Git(maker, "rev-parse", "HEAD");

            var shim = Path.Combine(bin, "git");
            File.WriteAllText(shim, """
                #!/bin/sh
                if [ "$1" = "pull" ]; then
                    : > "$LIBERCODE_FIXTURE_PULL_ENTERED"
                    while [ ! -f "$LIBERCODE_FIXTURE_PULL_RELEASE" ]; do /bin/sleep 0.02; done
                fi
                if [ "$1" = "switch" ] && [ -f "$LIBERCODE_FIXTURE_HOLD_SWITCH" ]; then
                    : > "$LIBERCODE_FIXTURE_SWITCH_ENTERED"
                    while [ ! -f "$LIBERCODE_FIXTURE_SWITCH_RELEASE" ]; do /bin/sleep 0.02; done
                fi
                export GIT_ALLOW_PROTOCOL=file GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
                exec /usr/bin/git "$@"
                """ + Environment.NewLine);
            File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (var (key, value) in vars) Environment.SetEnvironmentVariable(key, value);
            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(workspace, checkout) is null, "scoped checkout selected");
            pull = workspace.GitPullDetailsCommand.ExecuteAsync(null);
            Await(() => File.Exists(signal), "a real local pull is waiting before starting Git");
            var attempt = workspace.SwitchDetailsBranchCommand.ExecuteAsync("separate");
            Await(() => attempt.IsCompleted, "the first branch selection resolved without waiting for the transfer");
            attempt.GetAwaiter().GetResult();
            Require(Git(checkout, "branch", "--show-current") == "main" && Git(checkout, "rev-parse", "HEAD") == original,
                "The same-checkout branch selector cannot redirect an in-flight local pull.");
            File.WriteAllText(release, "resume");
            Await(() => pull.IsCompleted, "the original pull finished");
            pull.GetAwaiter().GetResult();
            Require(Git(checkout, "rev-parse", "HEAD") == target, "only the original local branch advanced");
            var retry = workspace.SwitchDetailsBranchCommand.ExecuteAsync("separate");
            Await(() => retry.IsCompleted, "the branch selector is released after the pull");
            retry.GetAwaiter().GetResult();
            Require(Git(checkout, "branch", "--show-current") == "separate" &&
                Git(checkout, "rev-parse", "HEAD") == original, "another branch can be selected without changing its commit");

            File.Delete(signal);
            File.WriteAllText(holdSwitch, "wait");
            delayedSwitch = workspace.SwitchDetailsBranchCommand.ExecuteAsync("main");
            Await(() => File.Exists(switchSignal), "a real local branch switch is waiting before starting Git");
            var prematurePull = workspace.GitPullDetailsCommand.ExecuteAsync(null);
            Await(() => prematurePull.IsCompleted, "the pull request does not wait behind branch selection");
            prematurePull.GetAwaiter().GetResult();
            Require(!File.Exists(signal), "A pull does not start while the same checkout is switching branches.");
            File.WriteAllText(switchRelease, "resume");
            Await(() => delayedSwitch.IsCompleted, "the intended branch switch completed");
            delayedSwitch.GetAwaiter().GetResult();
            Require(Git(checkout, "branch", "--show-current") == "main", "the command selected the intended branch");
            var acceptedPull = workspace.GitPullDetailsCommand.ExecuteAsync(null);
            Await(() => acceptedPull.IsCompleted, "the pull is admitted once the branch switch finishes");
            acceptedPull.GetAwaiter().GetResult();
            Require(File.Exists(signal) && Git(checkout, "rev-parse", "HEAD") == target,
                "after branch selection the local pull uses the selected branch without changing its confirmed commit");

            File.Delete(signal);
            File.Delete(release);
            switchedViewPull = workspace.GitPullDetailsCommand.ExecuteAsync(null);
            Await(() => File.Exists(signal), "the second observed pull is running");
            Require(workspace.DetailsGitFeedback is "正在拉取…" or "Pulling…",
                "the owner sees its own in-progress pull");
            Require(AddLocalProjectFixture(workspace, maker) is null, "a different local checkout is selected");
            Require(!workspace.IsDetailsGitAvailable && !workspace.DetailsBranches.Contains("separate"),
                "switching checkouts drops the old Git projection before opening details");
            workspace.RefreshThreadDetails();
            Await(() => workspace.DraftProject?.Location == maker && workspace.IsDetailsGitAvailable &&
                workspace.DetailsBranches.Contains("main") && !workspace.DetailsBranches.Contains("separate"),
                "the refreshed details belong to the other local checkout");
            Pump(100);
            Require(workspace.DetailsGitFeedback == "",
                "Switching local checkouts clears the previous checkout's Git feedback.");
            File.WriteAllText(release, "resume");
            Await(() => switchedViewPull.IsCompleted, "the old checkout pull safely finishes after changing views");
            switchedViewPull.GetAwaiter().GetResult();
            Require(workspace.DetailsGitFeedback == "", "another checkout never inherits the old checkout's completion");
        }
        finally
        {
            File.WriteAllText(release, "resume");
            File.WriteAllText(switchRelease, "resume");
            if (delayedSwitch is not null) Await(() => delayedSwitch.IsCompleted, "the fixture branch switch releases before temporary cleanup");
            if (pull is not null) Await(() => pull.IsCompleted, "the fixture pull releases before temporary cleanup");
            if (switchedViewPull is not null) Await(() => switchedViewPull.IsCompleted, "the second fixture pull releases before cleanup");
            foreach (var (key, value) in saved) Environment.SetEnvironmentVariable(key, value);
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        void Commit(string message) => Git(maker, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgsign=false", "commit", "-qm", message, "--allow-empty");

        string Git(string directory, params string[] args)
        {
            using var localTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var process = ProjectMachine.Local.RunAsync(directory, "/usr/bin/git", args, localTimeout.Token, environment: gitEnvironment);
            Await(() => process.IsCompleted, "the fixture Git command completed");
            var outcome = process.GetAwaiter().GetResult();
            Require(outcome.ExitCode == 0, "temporary Git command succeeded");
            return outcome.StdOut.Trim();
        }

        static void Await(Func<bool> condition, string description)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(8)) Pump(10);
            Require(condition(), description);
        }
    }
}
