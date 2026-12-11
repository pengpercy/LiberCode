using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void DiffBaseSearch()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var repo = Directory.CreateTempSubdirectory("libercode-diff-base-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "base");
            Commit("base");
            Git("remote", "add", "origin", Path.Combine(repo.FullName, ".no-remote"));
            Git("update-ref", "refs/remotes/origin/orphan", "HEAD");
            Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/orphan");
            Git("switch", "-qc", "work");
            File.WriteAllText(Path.Combine(repo.FullName, "committed.txt"), "committed change");
            Git("add", "--", "committed.txt");
            Commit("work");
            File.WriteAllText(Path.Combine(repo.FullName, "untracked.txt"), "untracked change");
            var original = Git("rev-parse", "HEAD");

            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(workspace, repo.FullName) is null, "the disposable repository is selected");
            var panel = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 720, Height = 540, Content = panel };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Await(() => workspace.InspectorDiffFiles.Any(row => row.RelativePath == "untracked.txt"),
                "the native changes surface initially shows working tree only");
            Require(workspace.DiffCompareRef == "HEAD" &&
                workspace.InspectorDiffFiles.All(row => row.RelativePath != "committed.txt"),
                "HEAD comparison does not show the earlier committed change");
            var trigger = panel.FindControl<Button>("DiffCompareTargetButton");
            Require(trigger?.Flyout is Flyout, "Native Changes provides a searchable comparison target.");
            trigger!.Flyout!.ShowAt(trigger);
            var picker = (StackPanel)((Flyout)trigger.Flyout).Content!;
            var search = picker.Children.OfType<TextBox>().Single();
            var choices = (ItemsControl)picker.Children.OfType<ScrollViewer>().Single().Content!;
            Await(() => choices.Items.Count >= 4, "opened comparison target lists real local and remote-tracking branches");
            search.Text = "ORPHAN";
            Await(() => choices.Items.Count == 1 && choices.Items.Cast<object>().Single().ToString()!.Contains("origin/orphan",
                StringComparison.Ordinal), "substring search finds a locally tracked remote ref but not its symbolic alias");
            Await(() => picker.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.IsEffectivelyVisible && (text.Text is "默认分支" or "Default branch")),
                "The real comparison picker marks a remote-only default ref.");
            search.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Await(() => workspace.DiffCompareRef == "origin/orphan" &&
                workspace.InspectorDiffFiles.Any(row => row.RelativePath == "committed.txt"),
                "Enter compares the actual checkout with the first matched base");
            Require(workspace.InspectorDiffFiles.Any(row => row.RelativePath == "untracked.txt") &&
                Git("rev-parse", "HEAD") == original && Git("branch", "--show-current") == "work",
                "base selection only presents a diff and never changes the checkout or drops untracked contents");
            trigger.Flyout.ShowAt(trigger);
            Await(() => choices.Items.Count >= 4, "opening the comparison resets its filter");
            search.Text = "HEAD";
            Await(() => choices.Items.Count == 1, "the working-tree option remains searchable");
            search.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Await(() => workspace.DiffCompareRef == "HEAD" &&
                workspace.InspectorDiffFiles.All(row => row.RelativePath != "committed.txt"),
                "selecting working-tree again restores its actual diff");
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            repo.Delete(recursive: true);
        }

        void Commit(string message) => Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgsign=false", "commit", "-qm", message, "--allow-empty");

        string Git(params string[] args)
        {
            var outcome = Task.Run(() => ProjectMachine.Local.RunAsync(repo.FullName, "/usr/bin/git", args, deadline.Token, environment:
                new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_GLOBAL"] = "/dev/null",
                    ["GIT_CONFIG_NOSYSTEM"] = "1" })).GetAwaiter().GetResult();
            Require(outcome.ExitCode == 0, "the disposable Git command succeeded");
            return outcome.StdOut.TrimEnd('\r', '\n');
        }

        static void Await(Func<bool> condition, string description)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(8)) Pump(10);
            Require(condition(), description);
        }
    }
}
