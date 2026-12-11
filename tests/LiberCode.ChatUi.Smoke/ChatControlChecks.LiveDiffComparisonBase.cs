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
    internal static void LiveDiffComparisonBase()
    {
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
