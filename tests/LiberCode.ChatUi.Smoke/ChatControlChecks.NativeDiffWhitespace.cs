using System.Diagnostics;
using Avalonia.Controls.Primitives;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffWhitespace()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-native-diff-whitespace-");
        var root = fixture.FullName;
        try
        {
            Git("init", "-b", "main");
            root = Git("rev-parse", "--show-toplevel");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            File.WriteAllText(Path.Combine(root, "format.txt"), "  const x = 1;\t\n");
            File.WriteAllText(Path.Combine(root, "value.txt"), "const x = 1;\n");
            Git("add", "--", ".");
            Git("commit", "-m", "Base");
            File.WriteAllText(Path.Combine(root, "format.txt"), "\tconst x=1;\n");
            File.WriteAllText(Path.Combine(root, "value.txt"), "const x = 2;\n");
            var head = Git("rev-parse", "HEAD");
            var index = Git("ls-files", "--stage");
            var patch = Git("diff", "--no-ext-diff", "HEAD");
            var engine = new InMemoryOrchestrationEngine();
            var workspace = new MainWindowViewModel(engine);
            Require(AddLocalProjectFixture(workspace, root) is null && workspace.DraftProject is not null,
                "the disposable local Git project is mounted");
            var project = workspace.DraftProject!;
            workspace.ActiveThread = engine.CreateThread(project.Id, project.Name, "Compare formatting changes", Selection);
            var inspector = new RightPanelTabs { DataContext = workspace };
            var window = new Window { Width = 740, Height = 760, Content = inspector };
            window.Show();
            try
            {
                workspace.SelectInspectorTabCommand.Execute("Diff");
                for (var tick = 0; tick < 100 && (workspace.IsDiffLoading || workspace.InspectorDiffFiles.Count != 2); tick++)
                    Pump(25);
                var formatting = workspace.InspectorDiffFiles.Single(item => item.RelativePath == "format.txt");
                var semantic = workspace.InspectorDiffFiles.Single(item => item.RelativePath == "value.txt");
                if (!formatting.IsExpanded) workspace.ToggleDiffFileExpandedCommand.Execute(formatting);
                if (!semantic.IsExpanded) workspace.ToggleDiffFileExpandedCommand.Execute(semantic);
                Pump(100);
                var original = formatting.Lines.ToArray();
                var semanticallyChanged = semantic.Lines.Where(row => row.IsAddition || row.IsRemoval).ToArray();
                Require(original.Count(row => row.IsAddition || row.IsRemoval) == 2 && semanticallyChanged.Length == 2 &&
                    formatting.AddedLabel == "+1" && formatting.RemovedLabel == "-1" &&
                    workspace.DiffTotalAddedLabel == "+2" && workspace.DiffTotalRemovedLabel == "-2",
                    "the actual Changes panel initially shows both real Git +/- replacements");
                var option = inspector.GetVisualDescendants().OfType<ToggleButton>()
                    .SingleOrDefault(button => button.Name == "IgnoreDiffWhitespaceToggle" && button.IsEffectivelyVisible);
                Require(option is not null, "the native Changes panel exposes a working Ignore whitespace switch");
                Click(window, option!);
                Pump(100);
                Require(formatting.AddedLabel == "+0" && formatting.RemovedLabel == "-0" &&
                    semantic.AddedLabel == "+1" && semantic.RemovedLabel == "-1" &&
                    workspace.DiffTotalAddedLabel == "+1" && workspace.DiffTotalRemovedLabel == "-1",
                    "whitespace-only replacement drops to zero while the real value edit remains in the native totals");
                Require(RowSources(formatting).Any(line => line.Source == "\tconst x=1;" && !line.IsAddition && !line.IsRemoval) &&
                    RowSources(formatting).All(line => !line.IsAddition && !line.IsRemoval) &&
                    RowSources(semantic).Where(line => line.IsAddition || line.IsRemoval).SequenceEqual(semanticallyChanged),
                    "rendered whitespace becomes neutral while genuine changes retain their exact markers and positions");
                Click(window, option!);
                Pump(100);
                Require(RowSources(formatting).SequenceEqual(original) && formatting.IsExpanded && semantic.IsExpanded &&
                    workspace.DiffTotalAddedLabel == "+2" && Git("rev-parse", "HEAD") == head &&
                    Git("ls-files", "--stage") == index && Git("diff", "--no-ext-diff", "HEAD") == patch,
                    "toggling back recovers the same visible raw rows without mutating the Git HEAD, index or worktree");
            }
            finally { window.Close(); }

            DiffLine[] RowSources(DiffFileGroupViewModel row) => inspector.GetVisualDescendants().OfType<StackPanel>()
                .Single(panel => panel.Name == "DiffChangeFileRow" && ReferenceEquals(panel.DataContext, row))
                .GetVisualDescendants().OfType<Grid>()
                .Where(item => item.Name == "DiffChangeLineRow" && item.IsEffectivelyVisible)
                .Select(item => (DiffLine)item.DataContext!).ToArray();
        }
        finally { fixture.Delete(recursive: true); }

        string Git(params string[] args)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Require(process.ExitCode == 0, "disposable Git fixture: " + error);
            return output.TrimEnd();
        }
    }
}
