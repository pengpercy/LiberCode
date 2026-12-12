using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDetachedGitSnapshot()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/git")) return;
        var fixture = Directory.CreateTempSubdirectory("libercode-native-detached-ref-");
        var root = fixture.FullName;
        var env = new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_OPTIONAL_LOCKS"] = "0",
            ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_TERMINAL_PROMPT"] = "0" };
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            File.WriteAllText(Path.Combine(root, "source.txt"), "tracked only\n");
            Git("add", "--", "source.txt");
            Commit("initial");
            Git("branch", "same-commit");
            Git("switch", "same-commit");
            var exactRefs = Git("show-ref", "--head");
            var first = Git("rev-parse", "HEAD");

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, root) is null, "the real Git checkout is admitted to Thread Details");
            var details = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 1020, Height = 690, Content = details };
            window.Show();
            vm.IsThreadDetailsOpen = true;
            vm.RefreshThreadDetails();
            Await(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "same-commit", "the attached sibling branch is settled");
            Git("switch", "--detach", first);
            Require(Git("show-ref", "--head") == exactRefs, "detaching at the same object preserves the full ref listing");
            var activeIndex = Git("rev-parse", "--path-format=absolute", "--git-path", "index");
            var index = File.ReadAllBytes(activeIndex);
            vm.RefreshThreadDetails();
            Await(() => VisibleDetached(first), "detached status shows the actual commit even with identical ref bytes");
            Require(vm.CurrentDetailsBranchPullRequest is null && vm.DetailsTrackingStatusLabel.Length == 0,
                "detached identity has no stale branch tracking or PR");
            Commit("detached other", allowEmpty: true);
            var second = Git("rev-parse", "HEAD");
            index = File.ReadAllBytes(activeIndex);
            vm.RefreshThreadDetails();
            Await(() => VisibleDetached(second), "the next detached commit refreshes to its exact new identity");
            Require(first != second && !VisibleDetached(first) && Git("status", "--porcelain=v1").Length == 0 &&
                File.ReadAllBytes(activeIndex).SequenceEqual(index) &&
                File.ReadAllText(Path.Combine(root, "source.txt")) == "tracked only\n",
                "the native observation keeps the real detached HEAD, index and work file unchanged");

            bool VisibleDetached(string commit) => details.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.IsEffectivelyVisible && (text.Text == $"Detached HEAD · {commit[..12]}" || text.Text == $"游离 HEAD · {commit[..12]}"));
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        void Commit(string message, bool allowEmpty = false)
        {
            string[] baseArgs = ["-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false", "commit"];
            Git(allowEmpty ? [.. baseArgs, "--allow-empty", "-qm", message] : [.. baseArgs, "-qm", message]);
        }

        string Git(params string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var operation = Task.Run(() => ProjectMachine.Local.RunAsync(root, "/usr/bin/git", args, timeout.Token, environment: env));
            Await(() => operation.IsCompleted, "the disposable Git command returned");
            var result = operation.GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "fixture Git uses only the disposable local checkout: " + result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Await(Func<bool> condition, string message)
        {
            var time = Stopwatch.StartNew();
            while (!condition() && time.ElapsedMilliseconds < 9000) Pump(15);
            Require(condition(), message);
        }
    }
}
