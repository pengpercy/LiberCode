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
    internal static void DiffUnavailableNotClean()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-diff-not-git-");
        var local = Path.Combine(folder.FullName, "untouched.txt");
        File.WriteAllText(local, "plain local file");
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
        var panel = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 640, Height = 620, Content = panel };
        try
        {
            Require(AddLocalProjectFixture(workspace, folder.FullName) is null, "the local non-Git folder is selected");
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Diff");
            var timeout = Stopwatch.StartNew();
            while ((workspace.IsDiffLoading || workspace.InspectorWorkspaceStatus is "" or "正在读取工作区改动…") &&
                timeout.Elapsed < TimeSpan.FromSeconds(6)) Pump(15);
            Require(workspace.IsDiffTab && !workspace.IsDiffLoading &&
                workspace.InspectorWorkspaceStatus is "无法读取此目录的 Git 差异。" or "Git diff is unavailable for this folder.",
                "A failed Git diff must not be presented as a clean worktree.");
            Require(workspace.InspectorDiffFiles.Count == 0 && workspace.DiffCompareRef == "" &&
                File.ReadAllText(local) == "plain local file", "unavailable diff does not invent a comparison or modify the folder");

            using var seedTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var git = ProjectMachine.Local.RunAsync(folder.FullName, "git", ["init", "-qb", "fixture"], seedTimeout.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" });
            timeout.Restart();
            while (!git.IsCompleted && timeout.Elapsed < TimeSpan.FromSeconds(5)) Pump(15);
            Require(git.IsCompletedSuccessfully && git.Result.ExitCode == 0, "the temporary Git checkout was seeded");
            workspace.RefreshDiffFilesCommand.Execute(null);
            timeout.Restart();
            while (!workspace.InspectorDiffFiles.Any(row => row.RelativePath == "untouched.txt") &&
                   timeout.Elapsed < TimeSpan.FromSeconds(6)) Pump(15);
            Require(workspace.InspectorDiffFiles.Any(row => row.RelativePath == "untouched.txt"),
                "the native diff shows a real untracked file before the checkout disappears");

            folder.Delete(recursive: true);
            workspace.RefreshDiffFilesCommand.Execute(null);
            timeout.Restart();
            while ((workspace.IsDiffLoading || workspace.InspectorDiffFiles.Count > 0) &&
                   timeout.Elapsed < TimeSpan.FromSeconds(6)) Pump(15);
            Require(!workspace.IsDiffLoading && workspace.DiffCompareRef == "" && workspace.InspectorDiffFiles.Count == 0 &&
                workspace.InspectorWorkspaceStatus is "无法读取此目录的 Git 差异。" or "Git diff is unavailable for this folder.",
                "A vanished checkout clears stale diff rows and reports the unavailable state without a raw process error.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            if (Directory.Exists(folder.FullName)) folder.Delete(recursive: true);
        }
    }
}
