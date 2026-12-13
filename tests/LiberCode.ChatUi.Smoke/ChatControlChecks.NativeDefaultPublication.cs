using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDefaultPublication()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        var sandbox = Directory.CreateTempSubdirectory("libercode-default-publication-");
        var checkout = sandbox.CreateSubdirectory("work").FullName;
        var endpoint = sandbox.CreateSubdirectory("offline").FullName;
        var other = sandbox.CreateSubdirectory("elsewhere").FullName;
        var path = Path.Combine(checkout, "draft.txt");
        MainWindowViewModel? vm = null;
        Window? owner = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "core.hooksPath", Path.Combine(sandbox.FullName, "no-hooks"));
            // Seed a fixed empty history directly. Never invoke commit, push, fetch or a hosting client.
            var tree = Seed("tree", "");
            const string who = "Fixture <fixture@example.invalid> 1700000000 +0000";
            var head = Seed("commit", $"tree {tree}\nauthor {who}\ncommitter {who}\n\nbase\n");
            var ahead = Seed("commit", $"tree {tree}\nparent {head}\nauthor {who}\ncommitter {who}\n\nupstream\n");
            Git("update-ref", "refs/heads/main", head);
            Git("remote", "add", "origin", endpoint);
            Git("update-ref", "refs/remotes/origin/main", head);
            Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
            Git("branch", "--set-upstream-to=origin/main");
            Git("update-ref", "refs/remotes/origin/feature", head);
            Git("branch", "--track", "feature", "origin/feature");
            vm = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, checkout) is null, "the disposable default checkout is selected");
            var details = new ThreadDetails { DataContext = vm };
            owner = new Window { Width = 790, Height = 790, Content = details };
            owner.Show();
            var primary = details.FindControl<Button>("DetailsCommitAndPushButton")!;
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" &&
                vm.DetailsCompareRefLabel.Contains("origin/main", StringComparison.Ordinal), "the synchronized main is loaded");
            primary.BringIntoView();
            Pump(100);
            Require(!primary.IsEffectivelyEnabled && OffersCommit(),
                "a clean default tip in sync with its upstream must not advertise an enabled Commit and Push");

            File.WriteAllText(path, "review me\n");
            Git("add", "draft.txt");
            File.WriteAllText(Path.Combine(checkout, "private.txt"), "exclude me\n");
            Refresh("staged");
            Require(primary.IsEffectivelyEnabled && OffersPublication() && vm.CurrentDetailsBranchPullRequest is null,
                "staged local edits on synchronized default main offer Commit and Push without an open PR");
            var stage = Git("ls-files", "--stage");
            var status = Git("status", "--porcelain=v1");
            var refs = Git("show-ref");
            Click(owner, primary);
            Wait(() => owner.OwnedWindows.Any(w => w.IsVisible), "the real default action opens explicit review");
            var review = owner.OwnedWindows.Single(w => w.IsVisible);
            var lines = review.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
            var files = review.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "GitPublicationStagedFiles");
            Require(files.Items.Cast<string>().SequenceEqual(["A  draft.txt"]) &&
                lines.Any(line => line.Contains(head, StringComparison.Ordinal)) &&
                lines.Any(line => line.Contains(endpoint, StringComparison.Ordinal)) &&
                lines.Count(line => line.Contains("refs/heads/main", StringComparison.Ordinal)) >= 2 &&
                !review.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("gitPublicationConfirm")).IsDefault,
                "exact staged file, tip, local branch, destination and endpoint are reviewed without default acceptance");
            Click(review, review.GetVisualDescendants().OfType<Button>().Single(b => b.IsCancel));
            Require(!review.IsVisible && Git("show-ref") == refs, "cancel leaves every reference alone");
            Unchanged();

            // Only the default marker moves; branch name, HEAD and both upstream tips still match.
            Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/feature");
            DeclineStale();
            Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
            Refresh("default-again");
            Git("remote", "set-url", "--push", "origin", other);
            DeclineStale();
            Git("remote", "set-url", "--push", "origin", endpoint);
            Refresh("restored");
            Require(primary.IsEffectivelyEnabled && OffersPublication(), "re-observing the destination restores review");
            Git("symbolic-ref", "HEAD", "refs/heads/feature");
            DeclineStale();
            Refresh("feature-ready");
            Require(vm.DetailsBranchName == "feature" && primary.IsEffectivelyEnabled && OffersPublication(),
                "the ordinary feature action is not disabled by the earlier default state");
            Git("symbolic-ref", "HEAD", "refs/heads/main");
            Git("restore", "--staged", "draft.txt");
            Refresh("unstaged");
            vm.DetailsGitFeedback = "";
            Click(owner, primary);
            Wait(() => vm.DetailsGitFeedback.Contains("staged", StringComparison.Ordinal) ||
                vm.DetailsGitFeedback.Contains("暂存", StringComparison.Ordinal), "unstaged edits require explicit staging");
            Require(Git("ls-files", "--stage") == "" && !owner.OwnedWindows.Any(w => w.IsVisible),
                "a dirty checkout alone does not authorize staging or publication");
            Git("add", "draft.txt");
            Git("update-ref", "refs/remotes/origin/main", ahead);
            Refresh("behind");
            Require(primary.IsEffectivelyEnabled && OffersCommit() && vm.DetailsBranchBehindUpstream,
                "a behind default checkout with local changes still offers only local commit review");
            Unchanged();

            bool OffersCommit() => primary.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text is "Commit" or "提交");
            bool OffersPublication() => primary.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text is "Commit & Push" or "提交并推送");
            void Refresh(string marker)
            {
                Git("branch", marker);
                vm.RefreshThreadDetails();
                Wait(() => vm.DetailsBranches.Contains(marker), "the details refresh arrived for " + marker);
                Pump(100);
            }
            void DeclineStale()
            {
                vm.DetailsGitFeedback = "";
                Click(owner, primary);
                Wait(() => vm.DetailsGitFeedback.Length > 0 || owner.OwnedWindows.Any(w => w.IsVisible),
                    "an identity change reaches a refusal rather than silently changing the reviewed target");
                Require(!owner.OwnedWindows.Any(w => w.IsVisible) &&
                    (vm.DetailsGitFeedback.Contains("changed", StringComparison.Ordinal) ||
                     vm.DetailsGitFeedback.Contains("已变更", StringComparison.Ordinal)), "stale primary cannot review a different target");
                Unchanged();
            }
            void Unchanged() => Require(Git("rev-parse", "HEAD") == head && Git("ls-files", "--stage") == stage &&
                Git("status", "--porcelain=v1") == status && !Directory.EnumerateFileSystemEntries(endpoint).Any() &&
                !Directory.EnumerateFileSystemEntries(other).Any(), "no staged, unstaged or destination change");
        }
        finally
        {
            owner?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(vm, []);
            sandbox.Delete(recursive: true);
        }

        string Seed(string type, string value)
        {
            var input = Path.Combine(sandbox.FullName, "seed");
            File.WriteAllText(input, value);
            return Git("hash-object", "-w", "-t", type, input);
        }

        string Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(checkout, "git", args, deadline.Token,
                environment: new Dictionary<string, string>
                {
                    ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                    ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_NO_LAZY_FETCH"] = "1"
                })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> ready, string description)
        {
            var timer = Stopwatch.StartNew();
            while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(12)) Pump(20);
            Require(ready(), description);
        }
    }
}
