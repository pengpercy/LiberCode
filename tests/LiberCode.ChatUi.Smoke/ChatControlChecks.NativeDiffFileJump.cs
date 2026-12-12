using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffFileJump()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-diff-file-jump-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, ".git", "no-hooks"));
            const string requested = "right/shared.txt";
            const string other = "left/shared.txt";
            var paths = Enumerable.Range(1, 22).Select(i => $"aaa/header-{i:00}.txt")
                .Concat([other, requested]).Concat(Enumerable.Range(1, 22).Select(i => $"zzz/footer-{i:00}.txt")).ToArray();
            foreach (var path in paths)
            {
                var full = Path.Combine(fixture.FullName, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "base\n");
            }
            Git("add", "--", ".");
            Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"));
            foreach (var path in paths) File.AppendAllText(Path.Combine(fixture.FullName, path), "local edit\n");
            var patch = Git("diff", "--no-ext-diff", "HEAD");

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, fixture.FullName) is null, "the disposable local Git checkout is selected");
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 740, Height = 390, Content = panel };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == paths.Length, "the actual Changes panel has the loaded Git files");
            var scroll = panel.FindControl<ScrollViewer>("InspectorDiffScroll")!;
            var chosen = vm.InspectorDiffFiles.Single(row => row.RelativePath == requested);
            var sameName = vm.InspectorDiffFiles.Single(row => row.RelativePath == other);
            Wait(() => Header(chosen).TranslatePoint(default, scroll) is { Y: > 230 }, "the exact target starts below the native viewport");
            Require(scroll.Offset.Y < 5 && !chosen.IsExpanded, "the initial viewport is near the top and the chosen file remains collapsed");
            var jump = panel.FindControl<Button>("DiffJumpToFile");
            Require(jump?.Flyout is Flyout, "the actual Changes toolbar offers a jump to changed file menu");
            var flyout = (Flyout)jump!.Flyout!;
            flyout.ShowAt(jump);
            var content = (ScrollViewer)flyout.Content!;
            Button? item = null;
            Wait(() => (item = content.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                ReferenceEquals(button.DataContext, chosen) && AutomationProperties.GetName(button) == requested)) is not null,
                "the real native jump list exposes the exact chosen file path");
            item!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => !flyout.IsOpen && Header(chosen).TranslatePoint(default, scroll) is { Y: >= -2 and <= 6 },
                "choosing the exact loaded Git file brings its actual header to the top of Changes");
            Require(Header(sameName).TranslatePoint(default, scroll) is { Y: < -12 } && scroll.Offset.Y > 200 &&
                !chosen.IsExpanded && vm.IsDiffTab && vm.ActiveInspectorFile is null &&
                vm.InspectorDiffFiles.Contains(chosen) && vm.InspectorDiffFiles.Count == paths.Length,
                "the same basename in another folder is not selected and file opening, expansion and active view do not change");
            Require(Git("rev-parse", "HEAD") == head && Git("diff", "--no-ext-diff", "HEAD") == patch &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                !File.Exists(Path.Combine(fixture.FullName, ".git", "FETCH_HEAD")),
                "navigating Changes does not modify Git, index, local edits, or fetch");

            StackPanel Header(DiffFileGroupViewModel row) => scroll.GetVisualDescendants().OfType<StackPanel>()
                .Single(itemPanel => itemPanel.Name == "DiffChangeFileRow" && ReferenceEquals(itemPanel.DataContext, row));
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
            info.Environment["GIT_NO_LAZY_FETCH"] = "1";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEnd();
            var error = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "inert temporary Git: " + error);
            return output.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> done, string label)
        {
            for (var tick = 0; tick < 160 && !done(); tick++) Pump(25);
            Require(done(), label);
        }
    }
}
