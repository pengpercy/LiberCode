using System.Diagnostics;
using System.Reflection;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void LiveDiffComparisonBase()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-diff-base-");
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

            var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            var type = typeof(MainWindowViewModel);
            var request = type.GetField("_workspaceRequest", hidden)!;
            var load = type.GetMethod("LoadStructuredDiffAsync", hidden)!;
            Load(checkout);
            Require(workspace.InspectorDiffFiles.Count == 1 &&
                workspace.DiffTotalAddedLabel == "+1" && workspace.DiffTotalRemovedLabel == "-1",
                "live Git patch counts use the checked-out content");
            Require(workspace.DiffCompareRef == "HEAD",
                "The live Diff heading names HEAD when its files compare with HEAD");

            Load(unborn);
            Require(workspace.InspectorDiffFiles.Count == 1 &&
                workspace.DiffTotalAddedLabel == "+1" && workspace.DiffTotalRemovedLabel == "-0" &&
                workspace.DiffCompareRef is "空树" or "Empty tree",
                "the branch without a commit shows its staged file and names the empty base");

            void Load(string path)
            {
                var current = (int)request.GetValue(workspace)! + 1;
                request.SetValue(workspace, current);
                Complete((Task)load.Invoke(workspace, [path, current])!);
                Pump(100);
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
        finally { directory.Delete(recursive: true); }

        static void Complete(Task task)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!task.IsCompleted && stopwatch.Elapsed < TimeSpan.FromSeconds(10)) Pump(10);
            Require(task.IsCompleted, "the isolated Diff fixture completed");
            task.GetAwaiter().GetResult();
        }
    }
}
