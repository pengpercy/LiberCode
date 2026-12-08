using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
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
            // An empty non-preview workspace automatically opens its default
            // conversation. Use the real local project entry to switch away
            // from that unrelated (unconfigured) checkout.
            var added = typeof(MainWindowViewModel).GetMethod("AddLocalProject",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(workspace, [checkout]);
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
            var published = Git(remote, "rev-parse", "refs/heads/review");
            Require(published != before && Git(remote, "show", $"{published}:file.txt") == "staged" &&
                    Git(remote, "diff-tree", "--no-commit-id", "--name-only", "-r", published) == "file.txt",
                "actual accepted dialog publishes only the staged file to the displayed ref");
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
