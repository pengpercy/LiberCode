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
    internal static void LegacyGitDiff()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var sandbox = Directory.CreateTempSubdirectory("libercode-legacy-diff-ui-");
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
            var samples = new[]
            {
                (Path: "gbk.c", OldHex: "2f2f20b3f5cabcd6d0cec4d7a2cacd0a696e742061203d20313b0a",
                    NewHex: "2f2f20d0deb8c4baf3b5c4d6d0cec4d7a2cacd0a696e742061203d20323b0a",
                    OldLine: "// 初始中文注释", NewLine: "// 修改后的中文注释"),
                (Path: "korean.c", OldHex: "2f2f20b9e8c1a4b9f8c8a320c1d6bcae0a696e742061203d20313b0a",
                    NewHex: "2f2f20b0c7c1b620b4e3b4e7c0da20baafb0e60a696e742061203d20323b0a",
                    OldLine: "// 배정번호 주석", NewLine: "// 건조 담당자 변경")
            };
            foreach (var sample in samples)
                File.WriteAllBytes(Path.Combine(sandbox.FullName, sample.Path), Convert.FromHexString(sample.OldHex));
            Git("add", "--", ".");
            Git("commit", "-qm", "legacy originals");
            var head = Git("rev-parse", "HEAD");
            var index = Path.Combine(sandbox.FullName, ".git", "index");
            var bytes = File.ReadAllBytes(index);
            foreach (var sample in samples)
                File.WriteAllBytes(Path.Combine(sandbox.FullName, sample.Path), Convert.FromHexString(sample.NewHex));

            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(workspace, sandbox.FullName) is null, "the real Git fixture is selected");
            var inspector = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 700, Height = 740, Content = inspector };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => workspace.InspectorDiffFiles.Count == 2, "the native Changes panel reads the two tracked legacy files");
            foreach (var sample in samples)
            {
                var row = workspace.InspectorDiffFiles.Single(file => file.RelativePath == sample.Path);
                Require(row.Lines.Any(line => line.Marker == "-" && line.Source == sample.OldLine) &&
                    row.Lines.Any(line => line.Marker == "+" && line.Source == sample.NewLine),
                    "The native Changes patch shows the original and modified lines in their real legacy encoding.");
                if (!row.IsExpanded) workspace.ToggleDiffFileExpandedCommand.Execute(row);
                Pump(110);
                var versions = inspector.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.Name == "OpenDiffVersionsButton" && ReferenceEquals(button.DataContext, row) && button.IsEffectivelyVisible)
                    ?? throw new InvalidOperationException("the expanded native diff offers both full versions");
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
                Wait(() => Text("DiffOldVersionText", row) == sample.OldLine + "\nint a = 1;\n" &&
                    Text("DiffNewVersionText", row) == sample.NewLine + "\nint a = 2;\n",
                    "the user can inspect the correctly decoded complete base and current files");
                workspace.ToggleDiffFileExpandedCommand.Execute(row);
            }
            Require(Git("rev-parse", "HEAD") == head && bytes.AsSpan().SequenceEqual(File.ReadAllBytes(index)) &&
                !File.Exists(Path.Combine(sandbox.FullName, ".git", "FETCH_HEAD")),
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
