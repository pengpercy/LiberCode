using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Integrations;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCommitBehind()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var sandbox = Directory.CreateTempSubdirectory("libercode-behind-local-commit-");
        MainWindowViewModel? vm = null;
        Window? owner = null;
        try
        {
            Git("init", "-qb", "fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "user.name", "Fixture");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(sandbox.FullName, ".no-hooks"));
            File.WriteAllText(Path.Combine(sandbox.FullName, "README.md"), "base\n");
            Git("add", "README.md");
            Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD");
            Git("switch", "-qc", "fixture-upstream");
            File.WriteAllText(Path.Combine(sandbox.FullName, "upstream.txt"), "only at upstream\n");
            Git("add", "upstream.txt");
            Git("commit", "-qm", "upstream");
            var upstream = Git("rev-parse", "HEAD");
            Git("switch", "-q", "fixture");
            Git("remote", "add", "origin", Path.Combine(sandbox.FullName, "never-contacted"));
            Git("update-ref", "refs/remotes/origin/fixture", upstream);
            Git("branch", "--set-upstream-to=origin/fixture");
            File.WriteAllText(Path.Combine(sandbox.FullName, "README.md"), "my actual uncommitted edit\n");
            var status = Git("status", "--porcelain=v1");
            Require(status == " M README.md" && Git("rev-list", "--count", "HEAD..@{upstream}") == "1",
                "the inert Git fixture has real local changes and is behind its cached upstream");

            vm = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, sandbox.FullName) is null, "the real behind checkout is selected");
            var details = new ThreadDetails { DataContext = vm };
            owner = new Window { Width = 720, Height = 740, Content = details };
            owner.Show();
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsTrackingStatusLabel.Contains("↓1", StringComparison.Ordinal),
                "native details observes the actual cached behind commit");
            var primary = details.FindControl<Button>("DetailsCommitAndPushButton")!;
            primary.BringIntoView();
            Pump(100);
            Require(primary.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text is "Commit" or "提交"),
                "dirty checkout behind upstream offers a native primary Commit action rather than Commit and Push");
            Require(primary.IsEffectivelyEnabled, "the local Commit action stays available");
            // Use a local view projection for the already-open PR variant: no API or provider.
            vm.CurrentDetailsBranchPullRequest = new(new PullRequestDetail(13, "Fixture open PR", "OPEN",
                "", "fixture/repository", "fixture", "base", "", 0, 0, 0, "", null));
            Pump(100);
            Require(vm.CurrentDetailsBranchPullRequest?.Number == 13 && primary.IsEffectivelyEnabled &&
                    primary.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text is "Commit" or "提交"),
                "a projected open PR does not replace the behind checkout's local Commit action");
            var overflow = details.FindControl<Button>("GitActionsDropdownButton")!;
            overflow.Flyout!.ShowAt(overflow);
            Pump(120);
            var actions = (Panel)((Flyout)overflow.Flyout).Content!;
            var push = actions.Children.OfType<Button>().Single(button => button.Name == "DetailsPushOnlyButton");
            Require(!push.IsEffectivelyEnabled && ToolTip.GetTip(push) is string { Length: > 0 },
                "the disabled direct push control explains that the branch must first integrate upstream");
            overflow.Flyout.Hide();
            Pump(120);
            Click(owner, primary);
            Window? review = null;
            Wait(() => (review = owner.OwnedWindows.FirstOrDefault(window => window.IsVisible)) is not null,
                "the actual primary button opens local-only review, not a publication confirmation");
            var reviewWindow = review ?? throw new InvalidOperationException("Missing local review window.");
            Require(reviewWindow.GetVisualDescendants().OfType<CheckBox>().Any(item => item.Classes.Contains("gitSelectedCommitFile") &&
                    item.Content as string == "README.md"),
                "the existing native commit review offers the exact edited file");
            reviewWindow.Close();
            Pump(160);
            Require(Git("rev-parse", "HEAD") == head && Git("rev-parse", "@{upstream}") == upstream &&
                    Git("status", "--porcelain=v1") == status,
                "opening and declining local review preserves HEAD, cached upstream, index and worktree");
        }
        finally
        {
            owner?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(vm, []);
            sandbox.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(sandbox.FullName, "git", args, limit.Token,
                environment: new Dictionary<string, string>
                {
                    ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                    ["GIT_ALLOW_PROTOCOL"] = "",
                    ["GIT_OPTIONAL_LOCKS"] = "0"
                })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> done, string description)
        {
            var timer = Stopwatch.StartNew();
            while (!done() && timer.Elapsed < TimeSpan.FromSeconds(10)) Pump(20);
            Require(done(), description);
        }
    }
}
