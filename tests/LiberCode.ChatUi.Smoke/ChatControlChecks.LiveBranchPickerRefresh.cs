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
    internal static void LiveBranchPickerRefresh()
    {
        var checkout = Directory.CreateTempSubdirectory("libercode-live-branch-picker-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        var previous = Environment.GetEnvironmentVariable("GH_REPO");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Git("init", "-qb", "fixture-main");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c",
                "commit.gpgsign=false", "commit", "-qm", "fixture", "--allow-empty");
            Git("branch", "feature/ΟΣΑ");

            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(workspace, checkout.FullName) is null, "local fixture is selected");
            var details = new ThreadDetails { DataContext = workspace };
            window = new Window { Width = 450, Height = 720, Content = details };
            window.Show();
            Await(() => workspace.IsDetailsGitAvailable && workspace.DetailsBranches.Contains("fixture-main"),
                "the real branch picker displays its initial local checkout");

            Git("switch", "-qc", "fixture-external");
            var branch = details.FindControl<Button>("BranchDropdownButton")!;
            branch.Flyout!.ShowAt(branch);
            Await(() => workspace.DetailsBranchName == "fixture-external" &&
                workspace.DetailsBranches.Contains("fixture-external"),
                "Opening the branch picker refreshes the checkout changed outside the app.");
            Require(workspace.DetailsBranches.Contains("fixture-main"), "the previous branch remains selectable");
            var picker = (branch.Flyout as Flyout)?.Content as StackPanel;
            var search = picker?.Children.OfType<TextBox>().SingleOrDefault();
            var choices = picker?.Children.OfType<ScrollViewer>().SingleOrDefault()?.Content as ItemsControl;
            Require(search is not null && choices is not null,
                "The native branch picker exposes a search box for exact local branch identities.");
            foreach (var query in new[] { "feature/ΟΣ", "feature/οσ", "feature/ος" })
            {
                search!.Text = query;
                Await(() => choices!.Items.Cast<string>().SequenceEqual(new[] { "feature/ΟΣΑ" }),
                    "The actual picker finds the Greek branch with uppercase, ordinary and final sigma.");
            }
            search!.Text = "";
            Await(() => choices!.Items.Cast<string>().Contains("fixture-main"), "clearing the query shows the full local list");
            branch.Flyout.Hide();
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("GH_REPO", previous);
            checkout.Delete(recursive: true);
        }

        void Git(params string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var task = ProjectMachine.Local.RunAsync(checkout.FullName, "git", args, timeout.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file",
                    ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" });
            Await(() => task.IsCompleted, "local Git fixture completes");
            var result = task.GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "local Git fixture succeeds");
        }

        static void Await(Func<bool> condition, string description)
        {
            var timer = Stopwatch.StartNew();
            while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5)) Pump(15);
            Require(condition(), description);
        }
    }
}
