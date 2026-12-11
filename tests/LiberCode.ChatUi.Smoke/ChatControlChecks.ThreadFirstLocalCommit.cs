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
    internal static void ThreadFirstLocalCommit(bool existingCommit = false)
    {
        var sandbox = Directory.CreateTempSubdirectory("libercode-first-local-commit-ui-");
        MainWindowViewModel? workspace = null;
        Window? owner = null;
        var checkout = sandbox.FullName;
        var priorGhRepo = Environment.GetEnvironmentVariable("GH_REPO");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Git("init", "-qb", "fixture");
            checkout = Git("rev-parse", "--show-toplevel");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "user.name", "Fixture");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(checkout, ".no-hooks"));
            string? previous = null;
            string? conflicts = null;
            var index = Path.Combine(checkout, ".git", "index");
            byte[]? before = null;
            if (existingCommit)
            {
                var readme = Path.Combine(checkout, "README.md");
                File.WriteAllText(readme, "base\n");
                Git("add", "--", "README.md");
                Git("commit", "-qm", "base");
                File.WriteAllText(readme, "stashed\n");
                Git("stash", "push", "-m", "fixture");
                File.WriteAllText(readme, "other\n");
                Git("commit", "-qam", "other");
                GitWithStatus(1, "stash", "pop");
                previous = Git("rev-parse", "HEAD");
                conflicts = Git("ls-files", "-u", "-z");
                before = File.ReadAllBytes(index);
                Require(conflicts.Count(c => c == '\0') == 3 && !File.Exists(Path.Combine(checkout, ".git", "MERGE_HEAD")),
                    "a normal stash pop left unrelated unmerged entries without an active merge");
            }
            File.WriteAllText(Path.Combine(checkout, "keep-private.txt"), "unselected\n");
            File.WriteAllText(Path.Combine(checkout, "initial.txt"), "first local revision\n");

            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(workspace, checkout) is null, "the real unborn Git project is selected");
            var details = new ThreadDetails { DataContext = workspace };
            owner = new Window { Width = 680, Height = 680, Content = details };
            owner.Show();
            Wait(() => workspace.IsDetailsGitAvailable, "the real Git details loaded");
            var dropdown = details.FindControl<Button>("GitActionsDropdownButton")!;
            dropdown.BringIntoView();
            Pump(90);
            dropdown.Flyout!.ShowAt(dropdown);
            Pump(120);
            var entryName = existingCommit ? "DetailsSelectedCommitButton" : "DetailsInitialCommitButton";
            var entry = owner.GetVisualDescendants().OfType<Button>().FirstOrDefault(x => x.Name == entryName);
            if (entry is null && dropdown.Flyout is Flyout { Content: Panel menu })
                entry = menu.Children.OfType<Button>().FirstOrDefault(x => x.Name == entryName);
            Require(entry is not null, existingCommit
                ? "Git details offers a local commit of selected files even with an unrelated stash conflict."
                : "Git details offers a first local commit without a remote or existing branch tip.");
            entry!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Window? review = null;
            Wait(() => (review = owner.OwnedWindows.FirstOrDefault(x => x.IsVisible)) is not null,
                "the actual entry opens local commit review");
            Require(existingCommit ? before!.AsSpan().SequenceEqual(File.ReadAllBytes(index)) : !File.Exists(index),
                "opening review does not change the real staging index");
            var commitReview = review ?? throw new InvalidOperationException("The commit review window did not open.");
            var item = existingCommit ? "gitSelectedCommitFile" : "gitInitialCommitFile";
            var files = commitReview.GetVisualDescendants().OfType<CheckBox>().Where(x => x.Classes.Contains(item)).ToArray();
            Require(files.Length == 2, "the UI presents both untracked files and never offers an unresolved file");
            files.Single(x => x.Content as string == "initial.txt").IsChecked = true;
            files.Single(x => x.Content as string == "keep-private.txt").IsChecked = false;
            var confirm = existingCommit ? "gitSelectedCommitConfirm" : "gitInitialCommitConfirm";
            var accept = commitReview.GetVisualDescendants().OfType<Button>().Single(x => x.Classes.Contains(confirm));
            accept.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Wait(() => Git("status", "--porcelain") == (existingCommit ? "UU README.md\n?? keep-private.txt" : "?? keep-private.txt"),
                "confirmation commits only selected files");
            var parents = Git("rev-list", "--parents", "-1", "HEAD").Split(' ');
            Require(Git("show", "HEAD:initial.txt") == "first local revision" &&
                (existingCommit ? parents is [_, var parent] && parent == previous && conflicts == Git("ls-files", "-u", "-z")
                    : parents.Length == 1) && Git("remote") == "",
                "the real Git commit contains the selected file without resolving a conflict or adding a push destination");
        }
        finally
        {
            owner?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("GH_REPO", priorGhRepo);
            sandbox.Delete(recursive: true);
        }

        string Git(params string[] args) => GitWithStatus(0, args);

        string GitWithStatus(int expectedExit, params string[] args)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(checkout, "git", args, limit.Token,
                environment: new Dictionary<string, string>
                {
                    ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                    ["GIT_ALLOW_PROTOCOL"] = "",
                    ["GIT_OPTIONAL_LOCKS"] = "0"
                })).GetAwaiter().GetResult();
            Require(result.ExitCode == expectedExit, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> done, string description)
        {
            var timer = Stopwatch.StartNew();
            while (!done() && timer.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(done(), description);
        }
    }
}
