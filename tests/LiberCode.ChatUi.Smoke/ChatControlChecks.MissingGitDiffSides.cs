using System.Diagnostics;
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
    internal static void MissingGitDiffSides()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var sandbox = Directory.CreateTempSubdirectory("libercode-missing-diff-side-ui-");
        var previousGhRepo = Environment.GetEnvironmentVariable("GH_REPO");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Git("init", "-qb", "fixture");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", Path.Combine(sandbox.FullName, ".git", "no-hooks"));
            var deleted = Path.Combine(sandbox.FullName, "README.md");
            var added = Path.Combine(sandbox.FullName, "added.ts");
            File.WriteAllText(deleted, "# test\n");
            Git("add", "--", "README.md");
            Git("commit", "-qm", "seed deleted file");
            var head = Git("rev-parse", "HEAD");
            var index = Path.Combine(sandbox.FullName, ".git", "index");
            var bytes = File.ReadAllBytes(index);
            File.Delete(deleted);
            File.WriteAllText(added, "export const added = true;\n");

            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(workspace, sandbox.FullName) is null, "the real Git fixture is selected");
            var inspector = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 700, Height = 740, Content = inspector };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => workspace.InspectorDiffFiles.Count == 2, "Changes shows one untracked file and one deletion");
            foreach (var sample in new[] {
                (Path: "added.ts", Status: "A", Old: "", New: "export const added = true;\n"),
                (Path: "README.md", Status: "D", Old: "# test\n", New: "")
            })
            {
                var row = workspace.InspectorDiffFiles.Single(file => file.RelativePath == sample.Path);
                Require(row.Status == sample.Status, "the full-file control belongs to the expected Git change");
                if (!row.IsExpanded) workspace.ToggleDiffFileExpandedCommand.Execute(row);
                Pump(110);
                var versions = inspector.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.Name == "OpenDiffVersionsButton" && ReferenceEquals(button.DataContext, row) && button.IsEffectivelyVisible)
                    ?? throw new InvalidOperationException("the expanded native diff offers the entire present side even when one side is missing");
                Require(versions.IsEffectivelyEnabled &&
                    ReferenceEquals(versions.CommandParameter, row) && versions.Command?.CanExecute(row) == true,
                    "the expanded native diff binds an enabled command to the current file");
                versions.BringIntoView();
                Pump(120);
                var pointer = Center(versions, window);
                window.MouseMove(pointer);
                window.MouseDown(pointer, MouseButton.Left);
                window.MouseUp(pointer, MouseButton.Left);
                Wait(() => row.FullVersions is not null,
                    "pointer activation loads both full versions for the selected Changes row");
                Wait(() => Text("DiffOldVersionText", row) == sample.Old &&
                    Text("DiffNewVersionText", row) == sample.New,
                    "the original and current views render exact complete text with an empty missing side");
                workspace.ToggleDiffFileExpandedCommand.Execute(row);
            }
            Require(Git("rev-parse", "HEAD") == head && bytes.AsSpan().SequenceEqual(File.ReadAllBytes(index)) &&
                !File.Exists(Path.Combine(sandbox.FullName, ".git", "FETCH_HEAD")) && !File.Exists(deleted) &&
                File.ReadAllText(added) == "export const added = true;\n",
                "expansion changes neither Git history, staging, nor network state");

            string? Text(string name, DiffFileGroupViewModel row) => inspector.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(text => text.Name == name && ReferenceEquals(text.DataContext, row) && text.IsEffectivelyVisible)?.Text;
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("GH_REPO", previousGhRepo);
            sandbox.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(sandbox.FullName, "git", args, deadline.Token, environment:
                new Dictionary<string, string> { ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_ALLOW_PROTOCOL"] = "",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> done, string reason)
        {
            var clock = Stopwatch.StartNew();
            while (!done() && clock.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(done(), reason);
        }
    }
}
