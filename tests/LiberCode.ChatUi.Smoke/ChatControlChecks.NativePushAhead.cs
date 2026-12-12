using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePushAhead()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var sandbox = Directory.CreateTempSubdirectory("libercode-ahead-pr-");
        var checkout = Directory.CreateDirectory(Path.Combine(sandbox.FullName, "work")).FullName;
        var endpoint = Directory.CreateDirectory(Path.Combine(sandbox.FullName, "offline-target")).FullName;
        MainWindowViewModel? vm = null;
        Window? owner = null;
        try
        {
            Git("init", "-qb", "fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "user.name", "Fixture");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(sandbox.FullName, ".no-hooks"));
            Git("commit", "--allow-empty", "-qm", "base");
            var upstream = Git("rev-parse", "HEAD");
            Git("remote", "add", "origin", endpoint);
            Git("update-ref", "refs/remotes/origin/fixture", upstream);
            Git("branch", "--set-upstream-to=origin/fixture");
            for (var i = 1; i <= 3; i++) Git("commit", "--allow-empty", "-qm", $"local {i}");
            var tip = Git("rev-parse", "HEAD");
            Require(Git("status", "--porcelain=v1") == "" && Git("rev-list", "--count", "@{upstream}..HEAD") == "3",
                "the offline checkout has three unpublished commits and nothing to stage");

            vm = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, checkout) is null, "the disposable project is selected");
            var details = new ThreadDetails { DataContext = vm };
            owner = new Window { Width = 720, Height = 740, Content = details };
            owner.Show();
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsTrackingStatusLabel.Contains("↑3", StringComparison.Ordinal),
                "the real details view displays the cached upstream delta");
            var primary = details.FindControl<Button>("DetailsCommitAndPushButton")!;
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            RefreshPicker("ready");
            Require(!OffersPush(), "an ahead count alone does not establish an open PR");
            // Only project the PR data. No host login, API request or remote operation.
            ProjectPr("other", "OPEN");
            Require(!OffersPush(), "a different branch's PR cannot take over the primary action");
            ProjectPr("fixture", "CLOSED");
            Require(!OffersPush(), "a closed PR is not an open destination");
            ProjectPr("fixture", "OPEN");
            Require(OffersPush() && primary.IsEffectivelyEnabled,
                "a clean ahead branch with an open PR offers Push as the native primary action");

            primary.BringIntoView();
            Pump(100);
            Click(owner, primary);
            Wait(() => owner.OwnedWindows.Any(window => window.IsVisible), "primary Push opens review before publishing");
            var review = owner.OwnedWindows.Single(window => window.IsVisible);
            var lines = review.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToArray();
            Require(lines.Any(line => line.Contains(tip, StringComparison.Ordinal)) &&
                lines.Any(line => line.Contains(endpoint, StringComparison.Ordinal)) &&
                lines.Any(line => line.Contains("refs/heads/fixture", StringComparison.Ordinal)) &&
                !review.GetVisualDescendants().OfType<ListBox>().Any(list => list.Name == "GitPublicationStagedFiles") &&
                !review.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("gitPublicationConfirm")).IsDefault,
                "review discloses the exact tip, destination and endpoint without preparing a new commit or defaulting to push");
            Click(review, review.GetVisualDescendants().OfType<Button>().Single(button => button.IsCancel));
            Require(!review.IsVisible && Git("rev-parse", "HEAD") == tip && Git("rev-parse", "@{upstream}") == upstream &&
                Git("status", "--porcelain=v1") == "" && !Directory.EnumerateFileSystemEntries(endpoint).Any(),
                "cancelling changes no commits, tracked references, files or destination");

            var path = Path.Combine(checkout, "draft.txt");
            File.WriteAllText(path, "do not stage or publish\n");
            RefreshPicker("untracked");
            Require(!OffersPush() && vm.CurrentDetailsBranchPullRequest?.Number == 13,
                "a new untracked file rules out clean Push even when the same PR remains open");
            Git("add", "draft.txt");
            RefreshPicker("staged");
            Require(!OffersPush() && Git("status", "--porcelain=v1") == "A  draft.txt",
                "refresh retains the staged change and does not skip commit review");
            Git("restore", "--staged", "draft.txt");
            File.Delete(path);
            RefreshPicker("clean");
            Require(OffersPush(), "returning to a clean checkout restores the existing PR's push review");
            Console.WriteLine("Native open PR: three ahead, exact push-only review, cancel, untracked and staged refresh.");

            bool OffersPush() => primary.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text is "Push" or "推送");
            void ProjectPr(string head, string state)
            {
                vm.CurrentDetailsBranchPullRequest = new(new PullRequestDetail(13, "Fixture PR", state,
                    "", "fixture/repository", head, "base", "", 0, 0, 0, "", null));
                Pump(80);
            }
            void RefreshPicker(string marker)
            {
                Git("branch", marker);
                picker.Flyout!.ShowAt(picker);
                Wait(() => vm.DetailsBranches.Contains(marker), "picker publishes the new local branch and workspace state");
                picker.Flyout.Hide();
                Pump(100);
            }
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
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(checkout, "git", args, limit.Token,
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
