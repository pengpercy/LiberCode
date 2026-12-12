using System.Diagnostics;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffIndentation()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-aligned-diff-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, ".git", "no-hooks"));
            // Frozen diffRendering.test.ts:15,122. Keep Git's hunk boundaries and both source coordinates.
            const string title = "<h4 className=\"wrap-break-word\">{name}</h4>";
            var prefix = string.Concat(Enumerable.Repeat("unchanged\n", 39)) + "<ItemContent className=\"min-w-0\">\n";
            var suffix = "</ItemContent>\n" + string.Concat(Enumerable.Repeat("unchanged\n", 35));
            var before = prefix + $"  <ItemTitle>\n    {title}\n  </ItemTitle>\n" + suffix + "const value = 1;\n";
            var after = prefix + "  {showName && (\n    <ItemTitle>\n      " + title +
                "\n    </ItemTitle>\n  )}\n" + suffix + "const value = 2;\n";
            const string original = "function f() {\n  if (a) {\n    b();\n  }\n}\n";
            const string inserted = "function f() {\n  if (a) {\n    b();\n    if (c) {\n      d();\n    }\n  }\n}\n";
            var jsx = Path.Combine(fixture.FullName, "item.tsx");
            var js = Path.Combine(fixture.FullName, "pure.js");
            File.WriteAllText(jsx, before);
            File.WriteAllText(js, original);
            Git("add", "--", ".");
            Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD");
            var index = Git("ls-files", "--stage");
            File.WriteAllText(jsx, after);
            File.WriteAllText(js, inserted);
            var patch = Git("diff", "--no-ext-diff", "HEAD");
            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, fixture.FullName) is null, "the temporary local Git checkout is selected");
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 820, Height = 910, Content = panel };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => vm.IsDiffTab && !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 2 &&
                vm.InspectorDiffFiles.All(file => file.Lines.Count > 0), "the real Changes patch has both reviewed files");
            var item = vm.InspectorDiffFiles.Single(file => file.RelativePath == "item.tsx");
            var pure = vm.InspectorDiffFiles.Single(file => file.RelativePath == "pure.js");
            foreach (var file in vm.InspectorDiffFiles)
                if (!file.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(file);
            Pump(130);
            var raw = Rendered(item);
            var insertion = Rendered(pure);
            Require(item.AddedLabel == "+6" && item.RemovedLabel == "-4" &&
                raw.Any(line => line.IsAddition && line.Number == "43" && line.Source.Trim() == title) &&
                raw.Any(line => line.IsRemoval && line.Number == "42" && line.Source.Trim() == title) &&
                insertion.Where(line => line.IsAddition).Select(line => line.Number).SequenceEqual(["4", "5", "6"]),
                "the unfiltered controls expose both source anchors and the pure insertion where Git placed it");
            var option = panel.GetVisualDescendants().OfType<ToggleButton>()
                .Single(button => button.Name == "IgnoreDiffWhitespaceToggle" && button.IsEffectivelyVisible);
            Click(window, option);
            Pump(120);
            Require(item.AddedLabel == "+3" && item.RemovedLabel == "-1" &&
                vm.DiffTotalAddedLabel == "+6" && vm.DiffTotalRemovedLabel == "-1",
                "indentation around the inserted JSX wrapper leaves only three additions and one deletion");
            var filtered = Rendered(item);
            Require(filtered.Where(row => row.IsAddition || row.IsRemoval).Select(row => row.Marker + row.Number)
                    .SequenceEqual(["+41", "+45", "-80", "+82"]) &&
                filtered.Where(row => row.Marker == " " && row.Number is "42" or "43" or "44").Count() == 3 &&
                filtered.Any(row => row.Number == "43" && row.Source == "      " + title) &&
                Rows(item).Single(grid => grid.DataContext is DiffLine { Number: "43" }).GetVisualDescendants()
                    .OfType<TextBlock>().Any(text => text.Text == "43" && AutomationProperties.GetName(text) == "42 → 43") &&
                Rendered(pure).SequenceEqual(insertion) && item.Lines.SequenceEqual(raw),
                "rendered review context retains both old and new locations, the next hunk and the one-sided insertion");
            var versions = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Name == "OpenDiffVersionsButton" && ReferenceEquals(button.DataContext, item) && button.IsEffectivelyVisible);
            versions.BringIntoView();
            Pump(100);
            Click(window, versions);
            Wait(() => item.FullVersions?.OldContents == before && item.FullVersions.NewContents == after,
                "full source validation still sees the original unfiltered versions");
            Require(Rendered(item).SequenceEqual(filtered) && item.AddedLabel == "+3" && item.RemovedLabel == "-1",
                "opening full versions keeps the filtered source coordinates and statistics");
            Click(window, option);
            Pump(100);
            Require(Rendered(item).SequenceEqual(raw) && Rendered(pure).SequenceEqual(insertion) &&
                Git("rev-parse", "HEAD") == head && Git("ls-files", "--stage") == index &&
                Git("diff", "--no-ext-diff", "HEAD") == patch, "restoring the view preserves HEAD, index and worktree");
            Console.WriteLine("Native JSX whitespace: +6/-4 to +3/-1; 42 → 43, 80 → 82, pure +4..6 and full source preserved.");

            IEnumerable<Grid> Rows(DiffFileGroupViewModel file) => panel.GetVisualDescendants().OfType<StackPanel>()
                .Single(row => row.Name == "DiffChangeFileRow" && ReferenceEquals(row.DataContext, file))
                .GetVisualDescendants().OfType<Grid>().Where(row => row.Name == "DiffChangeLineRow" && row.IsEffectivelyVisible);
            DiffLine[] Rendered(DiffFileGroupViewModel file) => Rows(file).Select(row => (DiffLine)row.DataContext!).ToArray();
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = fixture.FullName, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEnd();
            var error = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "disposable Git fixture: " + error);
            return output.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> ready, string label)
        {
            for (var i = 0; i < 180 && !ready(); i++) Pump(25);
            Require(ready(), label);
        }
    }
}
