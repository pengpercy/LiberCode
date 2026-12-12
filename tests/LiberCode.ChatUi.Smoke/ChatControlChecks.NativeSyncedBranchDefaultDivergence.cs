using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSyncedBranchDefaultDivergence()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-synced-branch-default-");
        var checkout = fixture.CreateSubdirectory("checkout").FullName;
        var remote = fixture.CreateSubdirectory("offline-origin.git").FullName;
        var readme = Path.Combine(checkout, "README.md");
        MainWindowViewModel? model = null;
        Window? window = null;
        var ghRepo = Environment.GetEnvironmentVariable("GH_REPO");
        Environment.SetEnvironmentVariable("GH_REPO", null);
        try
        {
            GitAt(remote, "init", "--bare", "-qb", "main");
            Git("init", "-qb", "main");
            File.WriteAllText(readme, "original\n");
            Git("add", "--", "README.md");
            Git("commit", "-qm", "base");
            Git("remote", "add", "origin", remote);
            Git("push", "-qu", "origin", "main");
            Git("switch", "-qc", "feature/synced");
            File.WriteAllText(Path.Combine(checkout, "feature.txt"), "feature\n");
            Git("add", "--", "feature.txt");
            Git("commit", "-qm", "feature");
            Git("push", "-qu", "origin", "feature/synced");
            File.WriteAllText(readme, "uncommitted\n");
            var head = Git("rev-parse", "HEAD");
            var index = Path.Combine(checkout, ".git", "index");
            var originalIndex = File.ReadAllBytes(index);
            var refs = Git("show-ref", "--head");
            Require(Git("rev-parse", "--abbrev-ref", "@{upstream}") == "origin/feature/synced" &&
                Git("rev-list", "--left-right", "--count", "HEAD...@{upstream}") == "0\t0" &&
                Git("rev-list", "--count", "refs/remotes/origin/main..HEAD") == "1" &&
                Git("for-each-ref", "--format=%(refname)", "refs/remotes/origin/HEAD").Length == 0 &&
                GitAt(remote, "rev-parse", "refs/heads/feature/synced") == head,
                "the real local pushes prove synced upstream and an independent default lag without origin/HEAD");

            var workspace = model = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(workspace.Settings, null);
            Require(AddLocalProjectFixture(workspace, checkout) is null, "the disposable checkout is admitted to native Thread Details");
            var details = new ThreadDetails { DataContext = workspace };
            window = new Window { Width = 620, Height = 680, Content = details };
            window.Show();
            workspace.IsThreadDetailsOpen = true;
            workspace.RefreshThreadDetails();
            Wait(() => workspace.IsDetailsGitAvailable && workspace.DetailsBranchName == "feature/synced" &&
                    workspace.DetailsCompareRefLabel.Contains("origin/feature/synced", StringComparison.Ordinal) &&
                    workspace.DetailsAddedLabel == "+1" && workspace.DetailsRemovedLabel == "-1",
                "the real visible details loaded the synced branch, its tracking ref and separate dirty line counts");
            Wait(() => details.FindControl<TextBlock>("ThreadDetailsTrackingStatus") is
                    { IsEffectivelyVisible: true, Text: "Local tracking info: ↑0 ↓0" or "本地上游记录：↑0 ↓0" } &&
                details.FindControl<TextBlock>("ThreadDetailsRepositoryDefaultStatus") is
                    { IsEffectivelyVisible: true, Text: "1 ahead of origin/main" or "比 origin/main 多 1 个提交" },
                "native details show zero ahead/behind for the tracked branch and one ahead of the default on separate rows");

            Require(Git("symbolic-ref", "HEAD") == "refs/heads/feature/synced" &&
                Git("rev-parse", "HEAD") == head && Git("show-ref", "--head") == refs &&
                File.ReadAllBytes(index).SequenceEqual(originalIndex) && File.ReadAllText(readme) == "uncommitted\n" &&
                !File.Exists(Path.Combine(checkout, ".git", "FETCH_HEAD")),
                "native observation cannot fetch or change branch, ref, staged index or unsaved worktree bytes");
        }
        finally
        {
            window?.Close();
            if (model is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, null);
            Environment.SetEnvironmentVariable("GH_REPO", ghRepo);
            fixture.Delete(recursive: true);
        }

        string Git(params string[] arguments) => GitAt(checkout, arguments);

        static string GitAt(string directory, params string[] arguments)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(directory, "git",
                ["-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                 "-c", "core.hooksPath=fixture-no-hooks", .. arguments], deadline.Token, environment:
                new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                    ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_TERMINAL_PROMPT"] = "0" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "local-only Git fixture: " + result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> condition, string message)
        {
            var timer = Stopwatch.StartNew();
            while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(8)) Pump(15);
            Require(condition(), message);
        }
    }
}
