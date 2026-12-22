using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void NativeDiffAdditionReveal()
    {
        var temp = Directory.CreateTempSubdirectory("native-diff-addition-");
        var folder = temp.CreateSubdirectory("checkout");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string target = "right/shared.txt", decoy = "left/shared.txt";
        const string line = "37";
        string PathAt(string path) => Path.Combine(folder.FullName, path);
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", PathAt(".git/no-hooks"));
            var paths = Enumerable.Range(0, 14).Select(i => $"aaa/a{i:00}.txt")
                .Concat([decoy, target]).Concat(Enumerable.Range(0, 14).Select(i => $"zzz/z{i:00}.txt")).ToArray();
            foreach (var path in paths)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PathAt(path))!);
                File.WriteAllText(PathAt(path), "base\n");
            }
            Git("add", "--", ".");
            Git("commit", "-qm", "base");
            foreach (var path in paths)
                File.AppendAllText(PathAt(path), path == target
                    ? string.Concat(Enumerable.Range(2, 82).Select(i => $"fixture addition {i:00}\n"))
                    : "local change\n");
            var before = (Head: Git("rev-parse", "HEAD"), Index: Git("ls-files", "--stage"), Patch: Git("diff", "--no-ext-diff", "HEAD"));
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "workspace.db"));
            store.WriteSetting("project.location:fixture", folder.FullName);
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            var thread = store.CreateThread("fixture", "Fixture", "Line reveal", Selection);
            var full = PathAt(target);
            store.AppendTurn(thread.ThreadId, "Inspect a line", "Answer", Selection,
                [new TurnActivityItem("ranged-work", LiberCode.Contracts.ActivityKind.FileEdit, full, "Updated", Time,
                    ChangedFiles: [full], Lifecycle: TurnActivityLifecycle.Completed)],
                [new InlineFileReference("shared.txt", full, "L37", "", "TXT")], workLog: MakeWork(0));
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var timeline = new MessagesTimeline { DataContext = vm };
            var changes = new RightPanelTabs { DataContext = vm };
            var content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { timeline, changes } };
            Grid.SetColumn(changes, 1);
            var window = new Window { Width = 1380, Height = 620, Content = content };
            try
            {
                window.Show();
                window.Activate();
                vm.SelectInspectorTabCommand.Execute("Diff");
                var scroll = changes.FindControl<ScrollViewer>("InspectorDiffScroll")!;
                var turn = vm.ActiveTurns.Single();
                var work = turn.VisibleActivities.Single();
                Pump(170);
                if (!turn.ShowWorkDetails) Press(VisibleWorkHeader(timeline));
                var edit = timeline.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    button.Classes.Contains("workStep") && ReferenceEquals(button.DataContext, work));
                if (!work.ShowActivityDetails) Press(edit);
                var open = timeline.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    ReferenceEquals(button.Command, vm.OpenDiffInRightPanelCommand) && ReferenceEquals(button.CommandParameter, work.File));
                Require(work.File is { LineRange: "L37" } && work.File.FullPath == full,
                    "real work step and its physical action share one owned exact file and native addition");
                WaitFor(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == paths.Length &&
                    scroll.IsEffectivelyVisible && scroll.Viewport.Height > 200 && scroll.ScrollBarMaximum.Y > 300,
                    "the real complete scoped local diff is mounted with both equal basenames");
                var file = FileRow();
                var originalHeader = Header(file);
                var oldY = originalHeader.TranslatePoint(default, scroll)!.Value.Y;
                scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(scroll.Offset.Y + oldY, 0, scroll.ScrollBarMaximum.Y));
                Pump(140);
                Require(!file.IsExpanded && Header(file).TranslatePoint(default, scroll)!.Value.Y is >= -4 and <= 5,
                    "the authorized target is already arranged at the viewport origin while collapsed");
                var collapsedOffset = scroll.Offset.Y;
                Press(open);
                WaitFor(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == paths.Length,
                    "the explicit current local diff finishes again");
                file = FileRow();
                Require(!file.IsExpanded && Math.Abs(collapsedOffset - scroll.Offset.Y) <= 4 &&
                    vm.OpenFiles.Count == 0 && vm.ActiveInspectorFile is null,
                    "the explicit range request does not expand, open a source tab, or jump past the already positioned collapsed header");
                var disclosure = Header(file).GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.ToggleDiffFileExpandedCommand) &&
                    ReferenceEquals(button.CommandParameter, file));
                Press(disclosure);
                Grid? located = null;
                WaitFor(() => file.IsExpanded && (located = scroll.GetVisualDescendants().OfType<Grid>().SingleOrDefault(row =>
                    row.Name == "DiffChangeLineRow" && row.IsEffectivelyVisible && row.IsArrangeValid && row.Bounds.Height > 0 &&
                    row.DataContext is DiffLine { Number: line, Marker: "+" } &&
                    row.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(group =>
                        group.Name == "DiffChangeFileRow")?.DataContext is DiffFileGroupViewModel actual && ReferenceEquals(actual, file))) is not null,
                    "the expanded exact file mounts the uniquely requested original native addition row");
                Require(located!.TranslatePoint(default, scroll) is { } at &&
                    scroll.Offset.Y + at.Y + located.Bounds.Height / 2 - scroll.Viewport.Height / 2 is var feasible &&
                    feasible > 12 && feasible < scroll.ScrollBarMaximum.Y - 12,
                    "the actual row has enough before/after native body room to center without clamp");
                WaitFor(() => located.TranslatePoint(default, scroll) is { } point &&
                    Math.Abs(point.Y + located.Bounds.Height / 2 - scroll.Viewport.Height / 2) <= 4 &&
                    Math.Abs(Header(file).TranslatePoint(default, scroll)!.Value.Y) > 20,
                    "native deferred addition reveal old red: after explicit disclosure the existing ranged work step centers its exact added line rather than staying at the header");
                Require(vm.OpenFiles.Count == 0 && vm.ActiveInspectorFile is null &&
                    before == (Git("rev-parse", "HEAD"), Git("ls-files", "--stage"), Git("diff", "--no-ext-diff", "HEAD")),
                    "the line reveal uses only existing diff geometry and changes no source, worktree index, or commit");

                DiffFileGroupViewModel FileRow() => vm.InspectorDiffFiles.Single(row => row.RelativePath == target);
                StackPanel Header(DiffFileGroupViewModel row) => scroll.GetVisualDescendants().OfType<StackPanel>()
                    .Single(panel => panel.Name == "DiffChangeFileRow" && panel.IsEffectivelyVisible && ReferenceEquals(panel.DataContext, row));
                void Press(Button button)
                {
                    button.BringIntoView();
                    Pump(65);
                    var hit = Center(button, window);
                    Require(window.InputHitTest(hit) is Visual visual &&
                        (ReferenceEquals(visual, button) || button.IsVisualAncestorOf(visual)),
                        "real mounted exact work-step or disclosure owns the actual native input hit");
                    Click(window, button, 90);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { temp.Delete(recursive: true); }

        string Git(params string[] args)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = folder.FullName, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            foreach (var variable in info.Environment.Keys
                         .Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(variable);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_NO_LAZY_FETCH"] = "1";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            using var child = Process.Start(info)!;
            var stdout = child.StandardOutput.ReadToEnd();
            var stderr = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "inert temporary Git comparison: " + stderr);
            return stdout.TrimEnd('\r', '\n');
        }
    }
}
