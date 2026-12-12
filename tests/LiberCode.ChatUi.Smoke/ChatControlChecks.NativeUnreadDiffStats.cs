using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // GitActionsControl.logic.test.ts:211, local missing line statistics only.
    internal static void NativeUnreadDiffStats()
    {
        var dir = Directory.CreateTempSubdirectory("libercode-unread-stats-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var init = Task.Run(() => ProjectMachine.Local.RunAsync(dir.FullName, "git", ["init", "-qb", "main"],
                timeout.Token, environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "",
                    ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" }))
                .GetAwaiter().GetResult();
            Require(init.ExitCode == 0, "an isolated unborn Git project is ready");
            var head = Path.Combine(dir.FullName, ".git", "HEAD");
            var before = File.ReadAllText(head);
            var child = dir.CreateSubdirectory("src/nested");
            var large = Path.Combine(child.FullName, "large.txt");
            var small = Path.Combine(child.FullName, "small.txt");
            File.WriteAllText(large, new string('x', 256 * 1024 + 1));
            File.WriteAllText(small, "one\ntwo\n");

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, dir.FullName) is null, "the disposable checkout is selected");
            var panel = new RightPanelTabs { DataContext = vm };
            var details = new ThreadDetails { DataContext = vm };
            var host = new Grid { ColumnDefinitions = new ColumnDefinitions("760,340") };
            host.Children.Add(panel);
            Grid.SetColumn(details, 1);
            host.Children.Add(details);
            window = new Window { Width = 1100, Height = 690, Content = host };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 2, "both untracked entries arrived in Changes");
            Pump(130);
            var known = vm.InspectorDiffFiles.Single(x => x.RelativePath == "src/nested/small.txt");
            var unread = vm.InspectorDiffFiles.Single(x => x.RelativePath == "src/nested/large.txt");
            Require(unread.Lines.Count == 0 && new FileInfo(large).Length == 256 * 1024 + 1 &&
                ShowsFile(known, "+2", "-0") && ShowsFile(unread, unread.AddedLabel, unread.RemovedLabel),
                "the small file is counted and the other shown without reading its oversized payload");
            WaitFor(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" &&
                (ShowsDetails("+2", "-0") || DetailsIncomplete()), "the mounted local Git card finished loading the same checkout");
            var rowZero = unread.AddedLabel == "+0" && unread.RemovedLabel == "-0";
            var inspectorSubtotal = vm.DiffTotalAddedLabel == "+2" && vm.DiffTotalRemovedLabel == "-0" && vm.InspectorWorkspaceStatus.Length == 0;
            var detailsSubtotal = ShowsDetails("+2", "-0");
            Require(!rowZero && !inspectorSubtotal && !detailsSubtotal,
                $"Unread diff: rowZero={rowZero}, inspectorSubtotal={inspectorSubtotal}, detailsSubtotal={detailsSubtotal}.");
            Require(DetailsIncomplete(), "the details card does not call the readable file subtotal a complete total");
            Require(ShowsFile(unread, "—") && unread.RemovedLabel.Length == 0 && MissingTotal() &&
                panel.GetVisualDescendants().OfType<TextBlock>().Any(x => x.IsEffectivelyVisible &&
                    x.Text == vm.InspectorWorkspaceStatus && x.Text is "部分未跟踪文件未读取，无法统计全部改动行数。" or
                    "Some untracked files were not read. Total line counts are unavailable."),
                "the visible header, uncounted row and explanation distinguish missing statistics from an empty file");
            var toggle = panel.FindControl<ToggleButton>("IgnoreDiffWhitespaceToggle")!;
            Click(window, toggle);
            Require(vm.IgnoreDiffWhitespace && MissingTotal() && ShowsFile(known, "+2", "-0"),
                "recomputing whitespace cannot fill unknown statistics from partial data");
            var jump = panel.FindControl<Button>("DiffJumpToFile")!;
            var flyout = (Flyout)jump.Flyout!;
            flyout.ShowAt(jump);
            var content = (ScrollViewer)flyout.Content!;
            WaitFor(() => ShowsJump("src/nested", "—") && ShowsJump(unread.RelativePath, "—") &&
                ShowsJump(known.RelativePath, "+2"), "the live jump tree marks the exact leaf and its compacted parent only");
            flyout.Hide();
            Pump(100);

            File.WriteAllText(large, "");
            vm.RefreshDiffFilesCommand.Execute(null);
            vm.RefreshThreadDetails();
            WaitFor(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 2 && vm.InspectorWorkspaceStatus.Length == 0 &&
                ShowsDetails("+2", "-0") &&
                vm.DiffTotalAddedLabel == "+2" && vm.DiffTotalRemovedLabel == "-0",
                "refreshing after the file becomes readable restores complete statistics");
            Pump(100);
            var empty = vm.InspectorDiffFiles.Single(x => x.RelativePath == unread.RelativePath);
            Require(ShowsFile(empty, "+0", "-0") && vm.DiffJumpRows.Single(x => x.IsDirectory).AddedLabel == "+2" &&
                File.ReadAllText(small) == "one\ntwo\n" && new FileInfo(large).Length == 0 && File.ReadAllText(head) == before &&
                !File.Exists(Path.Combine(dir.FullName, ".git", "refs", "heads", "main")) &&
                !File.Exists(Path.Combine(dir.FullName, ".git", "FETCH_HEAD")), "a truly empty file counts as zero without changing Git or the other file");

            // Remove the counted contribution: the remaining unread file still cannot mean zero.
            File.Delete(small);
            File.WriteAllText(large, new string('x', 256 * 1024 + 1));
            vm.RefreshDiffFilesCommand.Execute(null);
            vm.RefreshThreadDetails();
            WaitFor(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 1 && MissingTotal() && DetailsIncomplete(),
                "an unread file alone is not an empty workspace in either surface");

            File.Delete(large);
            vm.RefreshDiffFilesCommand.Execute(null);
            vm.RefreshThreadDetails();
            WaitFor(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 0 && ShowsDetails("+0", "-0") &&
                vm.DiffTotalAddedLabel == "+0" && vm.DiffTotalRemovedLabel == "-0" && vm.InspectorWorkspaceStatus.Length > 0,
                "both surfaces recover the normal zero counts for an actually empty local checkout");
            Require(File.ReadAllText(head) == before && !File.Exists(Path.Combine(dir.FullName, ".git", "FETCH_HEAD")),
                "refreshes have not moved HEAD or fetched");

            bool DetailsIncomplete() => ShowsDetails("统计不全", "") || ShowsDetails("Incomplete", "");
            bool ShowsDetails(string added, string removed)
            {
                if (vm.DetailsAddedLabel != added || vm.DetailsRemovedLabel != removed) return false;
                return details.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.CommandParameter is "Diff" && button.IsEffectivelyVisible && button.Bounds.Height > 0)
                    .Any(button => button.GetVisualDescendants().OfType<StackPanel>()
                        .Any(pair => pair.Children.Count == 2 &&
                            pair.Children[0] is TextBlock { IsEffectivelyVisible: true } plus && plus.Text == added &&
                            pair.Children[1] is TextBlock { IsEffectivelyVisible: true } minus && minus.Text == removed));
            }

            bool MissingTotal() => vm.DiffTotalAddedLabel == "—" && vm.DiffTotalRemovedLabel.Length == 0 &&
                panel.GetVisualDescendants().OfType<TextBlock>().Any(x => x.IsEffectivelyVisible && x.Text == "—" && ReferenceEquals(x.DataContext, vm));
            bool ShowsFile(DiffFileGroupViewModel file, params string[] expected)
            {
                var labels = panel.GetVisualDescendants().OfType<StackPanel>()
                    .Single(x => x.Name == "DiffChangeFileRow" && ReferenceEquals(x.DataContext, file))
                    .GetVisualDescendants().OfType<TextBlock>().Where(x => x.IsEffectivelyVisible).Select(x => x.Text).ToArray();
                return labels.Contains(file.RelativePath) && expected.Where(s => s.Length > 0).All(label => labels.Contains(label));
            }
            bool ShowsJump(string path, string label) => content.GetVisualDescendants().OfType<Grid>().Any(x =>
                x.Name == "DiffJumpRow" && x.IsEffectivelyVisible && AutomationProperties.GetName(x) == path &&
                x.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == label));
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            dir.Delete(recursive: true);
        }
    }
}
