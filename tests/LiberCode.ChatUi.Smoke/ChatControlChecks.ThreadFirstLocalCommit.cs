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
    internal static void ThreadFirstLocalCommit()
    {
        var sandbox = Directory.CreateTempSubdirectory("libercode-first-local-commit-ui-");
        MainWindowViewModel? workspace = null;
        Window? owner = null;
        var checkout = sandbox.FullName;
        try
        {
            Git("init", "-qb", "fixture");
            checkout = Git("rev-parse", "--show-toplevel");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "user.name", "Fixture");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(checkout, ".no-hooks"));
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
            var entry = owner.GetVisualDescendants().OfType<Button>().FirstOrDefault(x => x.Name == "DetailsInitialCommitButton");
            if (entry is null && dropdown.Flyout is Flyout { Content: Panel menu })
                entry = menu.Children.OfType<Button>().FirstOrDefault(x => x.Name == "DetailsInitialCommitButton");
            Require(entry is not null, "Git details offers a first local commit without a remote or existing branch tip.");
            entry!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Window? review = null;
            Wait(() => (review = owner.OwnedWindows.FirstOrDefault(x => x.IsVisible)) is not null,
                "the actual entry opens local commit review");
            Require(!File.Exists(Path.Combine(checkout, ".git", "index")), "review does not create the real staging index");
            var commitReview = review ?? throw new InvalidOperationException("The commit review window did not open.");
            var files = commitReview.GetVisualDescendants().OfType<CheckBox>().Where(x => x.Classes.Contains("gitInitialCommitFile")).ToArray();
            Require(files.Length == 2, "the UI initially presents both untracked files");
            files.Single(x => x.Content as string == "keep-private.txt").IsChecked = false;
            var accept = commitReview.GetVisualDescendants().OfType<Button>().Single(x => x.Classes.Contains("gitInitialCommitConfirm"));
            accept.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Wait(() => Git("status", "--porcelain") == "?? keep-private.txt", "confirmation commits only selected files");
            Require(Git("show", "HEAD:initial.txt") == "first local revision" &&
                Git("rev-list", "--parents", "-1", "HEAD").Split(' ').Length == 1 &&
                Git("remote") == "",
                "the real Git result is an initial commit of selected files, without a push destination");
        }
        finally
        {
            owner?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(workspace, null);
            sandbox.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(checkout, "git", args, limit.Token,
                environment: new Dictionary<string, string>
                {
                    ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                    ["GIT_ALLOW_PROTOCOL"] = ""
                })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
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
