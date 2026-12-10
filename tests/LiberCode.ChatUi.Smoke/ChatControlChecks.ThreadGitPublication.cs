using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ThreadGitPublication()
    {
        var sandbox = Directory.CreateTempSubdirectory("libercode-git-modal-");
        MainWindowViewModel? workspace = null;
        Window? owner = null;
        try
        {
            var checkout = Directory.CreateDirectory(Path.Combine(sandbox.FullName, "work")).FullName;
            var remote = Directory.CreateDirectory(Path.Combine(sandbox.FullName, "remote.git")).FullName;
            Git(checkout, "init", "-b", "fixture");
            Git(remote, "init", "--bare");
            checkout = Git(checkout, "rev-parse", "--show-toplevel");
            remote = Git(remote, "rev-parse", "--absolute-git-dir");
            Git(checkout, "config", "user.email", "fixture@example.invalid");
            Git(checkout, "config", "user.name", "Fixture");
            Git(checkout, "config", "commit.gpgsign", "false");
            Put("file.txt", "first");
            Git(checkout, "add", "file.txt");
            Git(checkout, "commit", "-m", "fixture");
            Git(checkout, "remote", "add", "disposable", remote);
            Git(checkout, "push", "-u", "disposable", "HEAD:refs/heads/review");
            var before = Git(checkout, "rev-parse", "HEAD");

            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            typeof(MainWindowViewModel).GetField("_detailsPublication",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(workspace, new GitQuickPublication(new GitPublicationJournal(Path.Combine(sandbox.FullName, "receipts"))));
            // An empty non-preview workspace automatically opens its default
            // conversation. Use the real local project entry to switch away
            // from that unrelated (unconfigured) checkout.
            var added = AddLocalProjectFixture(workspace, checkout);
            Require(added is null && workspace.ActiveThread is null && workspace.DraftProject?.Location == checkout,
                "the real project route selects the disposable checkout");
            var details = new ThreadDetails { DataContext = workspace };
            owner = new Window { Width = 660, Height = 640, Content = details };
            owner.Show();
            WaitUntil(() => workspace.IsDetailsGitAvailable, "the real Git controls loaded");
            var entry = details.FindControl<Button>("DetailsCommitAndPushButton")!;
            entry.BringIntoView();
            Pump(100);
            var clicks = 0;
            entry.Click += (_, _) => clicks++;
            Click(owner, entry);
            Require(clicks == 1, $"pointer invoked the real button; button={entry.Bounds}, center={Center(entry, owner)}, visible={entry.IsEffectivelyVisible}");
            WaitUntil(() => workspace.DetailsGitFeedback.Length > 0, "button produced publication feedback");
            WaitUntil(() => workspace.DetailsGitFeedback.Contains("暂存") ||
                workspace.DetailsGitFeedback.Contains("staged", StringComparison.Ordinal), "no staged changes yields actionable guidance");
            Require(owner.OwnedWindows.All(window => !window.IsVisible), "empty staging does not open confirmation");

            Put("file.txt", "staged");
            Git(checkout, "add", "file.txt");
            Put("private.txt", "unstaged");
            workspace.SelectInspectorTabCommand.Execute("Diff");
            WaitUntil(() => workspace.InspectorDiffFiles.Any(row => row.RelativePath == "file.txt") &&
                workspace.InspectorDiffFiles.Any(row => row.RelativePath == "private.txt"),
                "the open diff initially shows the staged and unrelated untracked files");

            Click(owner, entry, settleMs: 0);
            var review = FindReview();
            var visibleNames = review.GetVisualDescendants().OfType<ListBox>().Single(x => x.Name == "GitPublicationStagedFiles");
            Require(visibleNames.Items.Cast<string>().SequenceEqual(["M  file.txt"]), "review lists only staged files");
            var text = review.GetVisualDescendants().OfType<TextBlock>().Select(x => x.Text ?? "").ToArray();
            Require(text.Any(x => x.Contains(remote, StringComparison.Ordinal)) &&
                    text.Any(x => x.Contains("refs/heads/review", StringComparison.Ordinal)) &&
                    text.Any(x => x.Contains("chore: workspace update", StringComparison.Ordinal)),
                "review discloses exact endpoint, destination branch, and commit message");
            Require(Git(checkout, "rev-parse", "HEAD") == before, "opening review does not commit");
            var cancel = review.GetVisualDescendants().OfType<Button>().Single(x => x.IsCancel);
            Click(review, cancel);
            Require(Git(checkout, "rev-parse", "HEAD") == before && !review.IsVisible, "cancel leaves commit unchanged");

            Click(owner, entry, settleMs: 0);
            review = FindReview();
            Git(checkout, "checkout", "-qb", "another-branch");
            var wrongBranchAccept = review.GetVisualDescendants().OfType<Button>()
                .Single(x => x.Classes.Contains("gitPublicationConfirm"));
            Click(review, wrongBranchAccept, settleMs: 0);
            WaitUntil(() => workspace.DetailsGitFeedback is
                "分支“fixture”当前未检出，未推送。" or "Branch fixture is no longer checked out. Nothing was pushed.",
                "Stale push review names the branch it refused to publish.");
            Require(Git(checkout, "rev-parse", "HEAD") == before &&
                Git(checkout, "diff", "--cached", "--name-only") == "file.txt" &&
                Git(remote, "rev-parse", "refs/heads/review") == before &&
                Git(remote, "for-each-ref", "refs/heads/another-branch") == "",
                "the stale review leaves staged files, commits and the disposable remote untouched");
            Git(checkout, "checkout", "-q", "fixture");

            Click(owner, entry, settleMs: 0);
            review = FindReview();
            Git(checkout, "config", "branch.fixture.merge", "refs/heads/changed");
            var accept = review.GetVisualDescendants().OfType<Button>().Single(x => x.Classes.Contains("gitPublicationConfirm"));
            Click(review, accept, settleMs: 0);
            WaitUntil(() => workspace.DetailsGitFeedback.Contains("已变更") ||
                workspace.DetailsGitFeedback.Contains("changed", StringComparison.Ordinal), "stale target is explained");
            Require(Git(checkout, "rev-parse", "HEAD") == before &&
                    Git(remote, "rev-parse", "refs/heads/review") == before &&
                    Git(remote, "for-each-ref", "refs/heads/changed") == "",
                "stale confirmation does not commit or push");
            Git(checkout, "config", "branch.fixture.merge", "refs/heads/review");
            Click(owner, entry, settleMs: 0);
            review = FindReview();
            accept = review.GetVisualDescendants().OfType<Button>().Single(x => x.Classes.Contains("gitPublicationConfirm"));
            Click(review, accept, settleMs: 0);
            WaitUntil(() => workspace.DetailsGitFeedback.Contains("推送成功") ||
                workspace.DetailsGitFeedback.Contains("Pushed", StringComparison.OrdinalIgnoreCase) ||
                workspace.DetailsGitFeedback.Contains("Push succeeded", StringComparison.OrdinalIgnoreCase), "accepted review reports completed push");
            Require(workspace.DetailsGitFeedback is "推送成功：fixture → disposable/review。" or
                "Push succeeded: fixture → disposable/review.", "Successful push names the reviewed local and remote branches.");
            var published = Git(remote, "rev-parse", "refs/heads/review");
            Require(published != before && Git(remote, "show", $"{published}:file.txt") == "staged" &&
                    Git(remote, "diff-tree", "--no-commit-id", "--name-only", "-r", published) == "file.txt",
                "actual accepted dialog publishes only the staged file to the displayed ref");
            WaitUntil(() => workspace.InspectorDiffFiles.All(row => row.RelativePath != "file.txt") &&
                workspace.InspectorDiffFiles.Any(row => row.RelativePath == "private.txt"),
                "the open diff removes only the committed file without a manual refresh");
            ClickMenu("DetailsResumePushButton");
            WaitUntil(() => workspace.DetailsGitFeedback.Contains("未重复推送") ||
                workspace.DetailsGitFeedback.Contains("nothing was sent again", StringComparison.Ordinal),
                "the already confirmed push is not presented as a new upload");
            Require(workspace.DetailsGitFeedback is "已确认远端收到此提交，未重复推送：fixture → disposable/review。" or
                "This commit is already confirmed as pushed; nothing was sent again: fixture → disposable/review.",
                "Duplicate push feedback names the exact same local and remote branches.");
            Require(Git(remote, "rev-parse", "refs/heads/review") == published,
                "already confirmed publication keeps its bare destination at the same commit");
            Git(remote, "update-ref", "-d", "refs/heads/review");
            ClickMenu("DetailsResumePushButton");
            WaitUntil(() => workspace.DetailsGitFeedback is
                "远端已没有此前确认的分支：fixture → disposable/review。未重新推送。" or
                "The previously confirmed remote branch is gone: fixture → disposable/review. Nothing was pushed.",
                "removed confirmed destination is reported instead of claiming the branch is current");
            Require(Git(remote, "for-each-ref", "refs/heads/review") == "" &&
                Git(checkout, "rev-parse", "HEAD") == published, "checking the saved publication never re-creates the removed branch");
            Git(remote, "update-ref", "refs/heads/review", published);
            if (!OperatingSystem.IsWindows())
            {
                var hook = Path.Combine(checkout, ".git", "hooks", "pre-push");
                File.WriteAllText(hook, "#!/bin/sh\nexit 1\n");
                File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                Put("file.txt", "continuation content");
                Git(checkout, "add", "file.txt");
                Click(owner, entry, settleMs: 0);
                review = FindReview();
                Click(review, review.GetVisualDescendants().OfType<Button>().Single(x => x.Classes.Contains("gitPublicationConfirm")), settleMs: 0);
                WaitUntil(() => workspace.DetailsGitFeedback.Contains("无法确认推送") ||
                    workspace.DetailsGitFeedback.Contains("push could not be confirmed", StringComparison.Ordinal), "partial commit reports uncertain push");
                var retained = Git(checkout, "rev-parse", "HEAD");
                Require(retained != published && Git(remote, "rev-parse", "refs/heads/review") == published,
                    "the fixture has one durable committed-but-not-pushed step");
                ClickMenu("DetailsResumePushButton");
                review = FindReview();
                Require(review.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text?.Contains(retained, StringComparison.Ordinal) == true),
                    "resume confirmation discloses the exact original committed object");
                Click(review, review.GetVisualDescendants().OfType<Button>().Single(x => x.IsCancel));
                Require(Git(remote, "rev-parse", "refs/heads/review") == published, "cancelling resume never touches the remote");
                File.Delete(hook);
                ClickMenu("DetailsResumePushButton");
                review = FindReview();
                Click(review, review.GetVisualDescendants().OfType<Button>().Single(x => x.Classes.Contains("gitPublicationContinuationConfirm")), settleMs: 0);
                WaitUntil(() => Git(remote, "rev-parse", "refs/heads/review") == retained, "confirmed resume pushes only the existing commit");
                Require(Git(checkout, "rev-parse", "HEAD") == retained, "resume never commits again");
                WaitUntil(() => workspace.DetailsGitFeedback.Contains("推送成功") ||
                    workspace.DetailsGitFeedback.Contains("Push succeeded", StringComparison.Ordinal), "resume reports verified push");
                published = retained;
                // A bare fixture is explicitly not a GitHub repository. The
                // same real menu entry must refuse before any PR write/dialog.
                ClickMenu("DetailsCreatePullRequestButton");
                WaitUntil(() => workspace.DetailsGitFeedback.Contains("同仓库") ||
                    workspace.DetailsGitFeedback.Contains("same GitHub repository", StringComparison.Ordinal), "local bare endpoint cannot create GitHub PR");
            }

            void ClickMenu(string itemName)
            {
                var dropdown = details.FindControl<Button>("GitActionsDropdownButton")!;
                dropdown.BringIntoView();
                Pump(100);
                Click(owner, dropdown);
                var item = ((StackPanel)((Flyout)dropdown.Flyout!).Content!).Children.OfType<Button>().Single(button => button.Name == itemName);
                WaitUntil(() => item.IsEffectivelyVisible, "publication action is visible in the real flyout");
                Click(owner, item, settleMs: 0);
            }

            Put("file.txt", "popup staged");
            Git(checkout, "add", "file.txt");
            // The narrow MainWindow route uses ThreadDetails in an overlay-layer Popup.
            var anchor = new Button { Width = 32, Height = 32, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
            var popupDetails = new ThreadDetails { DataContext = workspace, Width = 280, MaxHeight = 580 };
            var popup = new Popup { PlacementTarget = anchor, Child = popupDetails, ShouldUseOverlayLayer = true };
            owner.Content = new Grid { Children = { anchor, popup } };
            Pump(100);
            popup.IsOpen = true;
            Pump(200);
            var popupEntry = popupDetails.FindControl<Button>("DetailsCommitAndPushButton")!;
            popupEntry.BringIntoView();
            Pump(100);
            Click(owner, popupEntry, settleMs: 0);
            review = FindReview();
            Click(review, review.GetVisualDescendants().OfType<Button>().Single(x => x.IsCancel));
            popup.IsOpen = false;
            Require(Git(remote, "rev-parse", "refs/heads/review") == published,
                "popup modal belongs to the owner and cancelling does not republish");
            Console.WriteLine("Thread details Git: no-change guidance, inline/popup staged review, cancel, stale rejection and confirmed push.");

            void Put(string path, string text) => File.WriteAllText(Path.Combine(checkout, path), text);
            Window FindReview()
            {
                WaitUntil(() => owner.OwnedWindows.Any(window => window.IsVisible), "the actual button opened a review");
                return owner.OwnedWindows.Single(window => window.IsVisible);
            }
        }
        finally
        {
            if (owner is not null)
            {
                foreach (var owned in owner.OwnedWindows.ToArray()) owned.Close();
                owner.Close();
            }
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(workspace, null);
            sandbox.Delete(recursive: true);
        }

        static void WaitUntil(Func<bool> condition, string failure)
        {
            var watch = Stopwatch.StartNew();
            while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(6)) Pump(20);
            Require(condition(), failure);
            Pump(100);
        }

        static string Git(string cwd, params string[] args)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = cwd, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
            Require(process.ExitCode == 0, "fixture Git command succeeded: " + error.GetAwaiter().GetResult());
            return output.GetAwaiter().GetResult().TrimEnd('\r', '\n');
        }
    }
}
