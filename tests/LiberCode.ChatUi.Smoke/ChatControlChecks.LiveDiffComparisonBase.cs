using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void ManagedChangesUseTheirRecordedBase()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-managed-diff-base-");
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var previousGhRepo = Environment.GetEnvironmentVariable("GH_REPO");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            var source = directory.CreateSubdirectory("source").FullName;
            var linked = Path.Combine(directory.FullName, "linked checkout");
            Git(source, "init", "-qb", "base");
            Git(source, "config", "core.hooksPath", Path.Combine(source, ".no-hooks"));
            Commit(source, "original");
            var original = Git(source, "rev-parse", "HEAD");
            File.WriteAllText(Path.Combine(source, "upstream-only.txt"), "already in upstream\n");
            Git(source, "add", "--", "upstream-only.txt");
            Commit(source, "upstream advanced");
            var upstream = Git(source, "rev-parse", "HEAD");
            const string baseRef = "refs/remotes/upstream/release";
            Git(source, "update-ref", baseRef, upstream);
            Git(source, "update-ref", "refs/remotes/origin/release", original);
            Git(source, "worktree", "add", "-qb", "feature/from-upstream", "--", linked, upstream);
            File.WriteAllText(Path.Combine(linked, "feature.txt"), "feature only\n");
            Git(linked, "add", "--", "feature.txt");
            Commit(linked, "feature work");
            File.WriteAllText(Path.Combine(linked, "note.txt"), "local-only note\n");
            var refsBefore = Git(source, "show-ref");
            var linkedHead = Git(linked, "rev-parse", "HEAD");
            var indexPath = Git(linked, "rev-parse", "--path-format=absolute", "--git-path", "index");
            var index = File.ReadAllBytes(indexPath);

            store = new SqliteOrchestrationEngine(Path.Combine(directory.FullName, "fixture.sqlite"));
            const string projectId = "diff-base-fixture";
            store.WriteSetting("project.location:" + projectId, source);
            var thread = store.CreateThread(projectId, "Git fixture", "Managed Changes", Selection);
            store.WriteThreadUiStates([new(thread.ThreadId, new(false, false, false, null, true, null, "feature/from-upstream", linked))]);
            store.WriteManagedWorktree(projectId, new ManagedProjectWorktree(linked, source, linked, "feature/from-upstream", baseRef,
                [new(source, linked, upstream, "none", null)], []));
            workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            var panel = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 700, Height = 560, Content = panel };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => workspace.InspectorDiffFiles.Any(row => row.RelativePath == "note.txt"),
                "the actual Changes panel loads the managed checkout");
            Require(workspace.DiffCompareRef == "upstream/release" && workspace.DiffTotalAddedLabel == "+2" &&
                workspace.InspectorDiffFiles.Select(row => row.RelativePath).OrderBy(path => path, StringComparer.Ordinal)
                    .SequenceEqual(new[] { "feature.txt", "note.txt" }),
                "Managed Changes starts from its recorded upstream base and excludes commits already in that base.");

            var trigger = panel.FindControl<Button>("DiffCompareTargetButton")!;
            trigger.Flyout!.ShowAt(trigger);
            var picker = (StackPanel)((Flyout)trigger.Flyout).Content!;
            var search = picker.Children.OfType<TextBox>().Single();
            var choices = (ItemsControl)picker.Children.OfType<ScrollViewer>().Single().Content!;
            Wait(() => choices.Items.Count >= 4, "the actual base picker is populated");
            search.Text = "HEAD";
            Wait(() => choices.Items.Count == 1, "HEAD remains a selectable worktree-only comparison");
            search.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Wait(() => workspace.DiffCompareRef == "HEAD" && workspace.InspectorDiffFiles.Count == 1 &&
                workspace.InspectorDiffFiles[0].RelativePath == "note.txt", "selecting HEAD overrides the managed default");
            workspace.RefreshDiffFilesCommand.Execute(null);
            Wait(() => !workspace.IsDiffLoading && workspace.DiffCompareRef == "HEAD",
                "an explicit HEAD selection persists for the current conversation");
            Require(refsBefore == Git(source, "show-ref") && linkedHead == Git(linked, "rev-parse", "HEAD") &&
                index.AsSpan().SequenceEqual(File.ReadAllBytes(indexPath)), "comparison does not fetch or change refs, HEAD or index");
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            store?.Dispose();
            Environment.SetEnvironmentVariable("GH_REPO", previousGhRepo);
            directory.Delete(recursive: true);
        }

        void Commit(string path, string title) => Git(path, "-c", "user.name=Fixture",
            "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
            "commit", "-qm", title, "--allow-empty");

        string Git(string path, params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(path, "git", args, deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file",
                    ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" }))
                .GetAwaiter().GetResult();
            Require(result.ExitCode == 0, $"fixture Git command succeeds: {result.StdErr}");
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> condition, string description)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(8)) Pump(10);
            Require(condition(), description);
        }
    }

    internal static void LiveDiffComparisonBase()
    {
        ManagedChangesUseTheirRecordedBase();
        var directory = Directory.CreateTempSubdirectory("libercode-diff-base-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var checkout = directory.CreateSubdirectory("committed").FullName;
            Git(checkout, "init", "-b", "feature/fixture");
            Git(checkout, "config", "core.hooksPath", Path.Combine(checkout, ".no-hooks"));
            File.WriteAllText(Path.Combine(checkout, "file.txt"), "before\n");
            Git(checkout, "add", "--", "file.txt");
            Git(checkout, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "-m", "fixture");
            File.WriteAllText(Path.Combine(checkout, "file.txt"), "after\n");

            var unborn = directory.CreateSubdirectory("unborn").FullName;
            Git(unborn, "init", "-b", "start");
            File.WriteAllText(Path.Combine(unborn, "first.txt"), "first change\n");
            Git(unborn, "add", "--", "first.txt");

            var live = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            var panel = new RightPanelTabs { DataContext = live };
            window = new Window { Width = 700, Height = 560, Content = panel };
            window.Show();
            Load(checkout, "file.txt");
            Require(live.InspectorDiffFiles.Count == 1 &&
                live.DiffTotalAddedLabel == "+1" && live.DiffTotalRemovedLabel == "-1",
                "live Git patch counts use the checked-out content");
            Require(live.DiffCompareRef == "HEAD",
                "The live Diff heading names HEAD when its files compare with HEAD");

            Load(unborn, "first.txt");
            Require(live.InspectorDiffFiles.Count == 1 &&
                live.DiffTotalAddedLabel == "+1" && live.DiffTotalRemovedLabel == "-0" &&
                live.DiffCompareRef is "空树" or "Empty tree",
                "the branch without a commit shows its staged file and names the empty base");

            void Load(string path, string expectedFile)
            {
                Require(AddLocalProjectFixture(live, path) is null, "the disposable checkout is selected");
                if (!live.IsDiffTab) live.SelectInspectorTabCommand.Execute("Diff");
                else live.RefreshDiffFilesCommand.Execute(null);
                var stopwatch = Stopwatch.StartNew();
                bool Loaded() => live.IsRightPanelOpen && live.IsDiffTab && !live.IsDiffLoading &&
                    live.InspectorDiffFiles.Any(row => row.RelativePath == expectedFile);
                while (!Loaded() && stopwatch.Elapsed < TimeSpan.FromSeconds(8)) Pump(10);
                Require(Loaded(), "the displayed native Changes panel loads the expected checkout");
            }

            void Git(string at, params string[] args)
            {
                var op = ProjectMachine.Local.RunAsync(at, "git", args, deadline.Token, environment:
                    new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_NOSYSTEM"] = "1",
                        ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" });
                Complete(op);
                Require(op.Result.ExitCode == 0, $"fixture Git succeeds: {op.Result.StdErr}");
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            directory.Delete(recursive: true);
        }

        static void Complete(Task task)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!task.IsCompleted && stopwatch.Elapsed < TimeSpan.FromSeconds(10)) Pump(10);
            Require(task.IsCompleted, "the isolated Diff fixture completed");
            task.GetAwaiter().GetResult();
        }
    }
}
