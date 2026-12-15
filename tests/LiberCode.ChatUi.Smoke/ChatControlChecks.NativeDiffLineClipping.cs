using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffLineClipping()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-diff-clip-");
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
            var prefix = new string('a', 999);
            var before = prefix + "😀x\n" + prefix + "😀z\nshort\n";
            var after = before.Replace("😀x", "😀y", StringComparison.Ordinal);
            var path = Path.Combine(fixture.FullName, "a.txt");
            File.WriteAllText(path, before);
            Git("add", "--", "a.txt");
            Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"));
            File.WriteAllText(path, after);

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, fixture.FullName) is null, "temporary local checkout is selected");
            var copied = new List<string>();
            var panel = new RightPanelTabs
            {
                DataContext = vm,
                InspectorClipboardWriter = text => { copied.Add(text); return Task.FromResult(true); }
            };
            window = new Window { Width = 880, Height = 850, Content = panel };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => vm.IsDiffTab && !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 1 &&
                vm.InspectorDiffFiles[0].Lines.Count == 4, "Changes loaded the real Git patch");
            var file = vm.InspectorDiffFiles.Single();
            if (!file.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(file);
            Wait(() => Rows().Length == 4, "the three hunk markers and short context are mounted");
            var raw = file.Lines.ToArray();
            Require(raw.Select(line => line.Marker + line.Number).SequenceEqual(["-1", "+1", " 2", " 3"]) &&
                raw.Select(line => line.Source).SequenceEqual([prefix + "😀x", prefix + "😀y", prefix + "😀z", "short"]),
                "the original contents and coordinates are preserved");
            Require(Rows().Take(3).All(grid => Display(grid) == prefix),
                "Changes must stop each long hunk line before the split surrogate");
            Wait(() => Rows().Take(3).All(grid => Buttons(grid).Any()), "each clipped row has its own full-copy action");
            Require(Rows().Take(3).All(grid => grid.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.Name == "DiffLineCutNote" && label.IsEffectivelyVisible &&
                label.Text is "…[3 more characters]" or "…[另有 3 个字符]")) &&
                Display(Rows()[3]) == "short" && !Rows()[3].Children.OfType<StackPanel>().Any() && !Buttons(Rows()[3]).Any(),
                "omission counts are separate from selectable source and ordinary rows remain plain");
            foreach (var grid in Rows().Take(3)) Press(Buttons(grid).Single());
            Require(copied.SequenceEqual(raw.Take(3).Select(line => line.Source)),
                "copying each complete line includes the hidden tail and no synthetic marker");

            Press(panel.GetVisualDescendants().OfType<ToggleButton>().Single(control =>
                control.Name == "IgnoreDiffWhitespaceToggle" && control.IsEffectivelyVisible));
            Require(vm.IgnoreDiffWhitespace && file.AddedLabel == "+1" && file.RemovedLabel == "-1" &&
                file.DisplayLines.SequenceEqual(raw) && Rows().Take(3).All(grid => Display(grid) == prefix),
                "different hidden suffixes are not neutral whitespace pairs");
            Press(panel.GetVisualDescendants().OfType<Button>().Single(control =>
                control.Name == "OpenDiffVersionsButton" && control.IsEffectivelyVisible));
            Wait(() => file.FullVersions?.OldContents == before && file.FullVersions.NewContents == after,
                "complete versions still use uncut source");

            var latest = after.Replace("😀y", "😀q", StringComparison.Ordinal);
            File.WriteAllText(path, latest);
            vm.RefreshDiffFilesCommand.Execute(null);
            Wait(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 1 &&
                vm.InspectorDiffFiles[0].Lines.Any(line => line.Source == prefix + "😀q") &&
                Rows().Any(grid => grid.DataContext is DiffLine { IsAddition: true } line && line.Source == prefix + "😀q" && Buttons(grid).Any()),
                "an edit entirely beyond the clip invalidates the old projection");
            Press(Buttons(Rows().Single(grid => grid.DataContext is DiffLine { IsAddition: true })).Single());
            Require(copied.Count == 4 && copied[^1] == prefix + "😀q" && Git("rev-parse", "HEAD") == head &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                File.ReadAllText(path) == latest && !File.Exists(Path.Combine(fixture.FullName, ".git", "FETCH_HEAD")),
                "copy uses only the current mounted row; no Git state or files were changed by review");
            var stale = Buttons(Rows().First()).Single();
            var oversized = new string('é', 524289);
            File.WriteAllText(path, oversized + "\n" + prefix + "😀z\nshort\n");
            vm.RefreshDiffFilesCommand.Execute(null);
            stale.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Require(copied.Count == 4, "the previous projection loses copy authority as soon as refresh starts");
            Wait(() => !vm.IsDiffLoading && Rows().Any(grid => grid.DataContext is DiffLine { IsAddition: true } line &&
                line.Source == oversized && Buttons(grid).Any()), "a tracked line over 1 MiB retains only a bounded display");
            var largeRow = Rows().Single(grid => grid.DataContext is DiffLine { IsAddition: true });
            var largeButton = Buttons(largeRow).Single();
            Press(largeButton);
            Require(Display(largeRow) == oversized[..1000] && copied.Count == 4 &&
                largeButton.Content is "本行超过 1 MiB，未复制" or "Line exceeds 1 MiB. Not copied.",
                "oversized UTF-8 lines show a refusal instead of copying a prefix or the full value");
            Console.WriteLine("Changes clipping: three markers, full copy, whitespace, complete versions and tail refresh passed.");

            Grid[] Rows() => panel.GetVisualDescendants().OfType<Grid>()
                .Where(grid => grid.Name == "DiffChangeLineRow" && grid.IsEffectivelyVisible)
                .OrderBy(grid => grid.TranslatePoint(default, panel)!.Value.Y).ToArray();
            static string? Display(Grid grid) => grid.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Single(text => text.IsEffectivelyVisible).Text;
            static IEnumerable<Button> Buttons(Grid grid) => grid.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Name == "CopyCompleteDiffLine" && button.IsEffectivelyVisible);
            void Press(Button button)
            {
                button.BringIntoView();
                Pump(100);
                Click(window!, button);
            }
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
            foreach (var key in info.Environment.Keys.Where(name => name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(key);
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
