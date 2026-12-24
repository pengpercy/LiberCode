using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffJumpAllFolders()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-diff-jump-all-folders-");
        string[] paths = ["docs/guide.txt", "readme.txt", "src/alpha/deep/a.txt", "src/alpha/top.txt", "src/beta/b.txt"];
        string[] dirs = ["docs", "src", "src/alpha", "src/alpha/deep", "src/beta"];
        string[] rootRows = ["docs", "src", "readme.txt"];
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, ".git", "no-hooks"));
            foreach (var path in paths)
            {
                var full = Path.Combine(fixture.FullName, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "base text\n");
            }
            Git("add", "--", ".");
            Git("commit", "-qm", "base");
            foreach (var path in paths) File.AppendAllText(Path.Combine(fixture.FullName, path), "local change " + path + "\n");
            var head = Git("rev-parse", "HEAD");
            var before = Git("diff", "--no-ext-diff", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"));
            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(AddLocalProjectFixture(vm, fixture.FullName) is null, "the disposable actual local Git checkout is selected");
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 760, Height = 800, Content = panel };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => !vm.IsDiffLoading &&
                vm.InspectorDiffFiles.Select(row => row.RelativePath).OrderBy(path => path, StringComparer.Ordinal).SequenceEqual(paths),
                "actual Changes has all five actual changed files before folder navigation");
            var identities = vm.InspectorDiffFiles.ToArray();
            var reviewOrder = vm.ReviewDiffFiles.ToArray();
            var selected = vm.ActiveInspectorFile;
            var compare = vm.DiffCompareRef;
            var thread = vm.ActiveThread;
            var body = identities.Single(file => file.RelativePath == paths[0]);
            if (!body.IsExpanded)
            {
                var disclosure = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.ToggleDiffFileExpandedCommand) &&
                    ReferenceEquals(button.CommandParameter, body));
                HitClick(disclosure);
            }
            string bodyLiteral = "local change " + paths[0];
            SelectableTextBlock? Body(RightPanelTabs control) => control.GetVisualDescendants().OfType<SelectableTextBlock>()
                .SingleOrDefault(row => row.IsEffectivelyVisible && row.Text == bodyLiteral &&
                    row.GetVisualAncestors().OfType<StackPanel>().Any(wrapper =>
                        wrapper.Name == "DiffChangeFileRow" && ReferenceEquals(wrapper.DataContext, body)));
            WaitFor(() => Body(panel)?.IsAttachedToVisualTree() == true && body.IsExpanded && body.Lines.Any(line =>
                    line.IsAddition && line.Source == bodyLiteral), "actual exact changed source is mounted in the ordinary unified body");
            var anchor = Body(panel)!;
            var bodyRows = body.Lines.ToArray();
            var expansions = identities.Select(file => file.IsExpanded).ToArray();
            var (flyout, content) = Open(panel);
            WaitFor(() => ExactRows(dirs.Concat(paths)), "the actual default navigator exposes the complete nested tree");
            var mode = Find<ToggleButton>("DiffFolderCollapseMode")
                ?? throw new InvalidOperationException("the existing native optional folder mode must exist");
            Require(mode.IsChecked == false, "existing collapse mode is opt-in");
            HitClick(mode);
            WaitFor(() => mode.IsChecked == true && AllDirectories(true) && ExactRows(dirs.Concat(paths)),
                "the actual opt-in navigator enables all five nested directory rows");
            HitClick(Folder("src/alpha")!);
            WaitFor(() => Folder("src/alpha")?.IsChecked == false && HasRow("src/beta/b.txt") &&
                !HasRow("src/alpha/deep") && !HasRow("src/alpha/deep/a.txt") && !HasRow("src/alpha/top.txt"),
                "physical single-folder collapse hides exactly its nested subtree, leaving sibling visible");
            Require(Unchanged(panel, anchor), "existing single-folder disclosure does not alter the actual body or Git scope");
            Console.WriteLine("native diff jump all folders preflight: actual complete nested local tree, physical opt-in and one-folder fold, mounted exact body and Git state unchanged");

            var global = Find<Button>("ToggleAllDiffJumpFolders")
                ?? throw new InvalidOperationException("native diff jump all folders red: mounted folder navigator has no batch expand or collapse action");
            Require(Label(global, true), "a partially collapsed current tree offers Expand all folders with matching tooltip and accessibility");
            HitClick(global);
            WaitFor(() => flyout.IsOpen && AllDirectories(true) && ExactRows(dirs.Concat(paths)) && Label(global, false),
                "actual batch expand restores every nested folder and changes the action to collapse");
            Require(Unchanged(panel, anchor), "batch expand leaves the actual body, selection, compare and Git untouched");
            HitClick(global);
            WaitFor(() => flyout.IsOpen && ExactRows(rootRows) &&
                Folder("docs")?.IsChecked == false && Folder("src")?.IsChecked == false && Label(global, true),
                "actual batch collapse hides all descendants and leaves only root entries");
            Require(Unchanged(panel, anchor), "batch collapse leaves the actual body and Git state untouched");

            flyout.Hide();
            window.Content = null;
            WaitFor(() => !panel.IsAttachedToVisualTree() && !global.IsAttachedToVisualTree(),
                "the original panel and batch affordance are actually detached");
            var remount = new RightPanelTabs { DataContext = vm };
            window.Content = remount;
            WaitFor(() => Body(remount)?.IsAttachedToVisualTree() == true, "the same exact source body remounts");
            var remountedAnchor = Body(remount)!;
            (flyout, content) = Open(remount);
            WaitFor(() => Find<Button>("ToggleAllDiffJumpFolders") is { IsEffectivelyVisible: true },
                "the new navigator has mounted its own actual batch affordance");
            var fresh = Find<Button>("ToggleAllDiffJumpFolders")!;
            WaitFor(() => fresh is { IsEffectivelyVisible: true } && !ReferenceEquals(fresh, global) &&
                Find<ToggleButton>("DiffFolderCollapseMode")?.IsChecked == true && ExactRows(rootRows) && Label(fresh, true),
                "same comparison remount restores all-folded directory state and actual fresh ownership");
            HitClick(fresh);
            WaitFor(() => ExactRows(dirs.Concat(paths)) && AllDirectories(true) && Label(fresh, false),
                "new mounted batch expand reopens all nested descendants including previously hidden directory levels");
            Require(Unchanged(remount, remountedAnchor), "remounted global navigation still never changes the actual diff body or Git state");
            Console.WriteLine("native diff jump all folders accepted: actual partial-to-all expand, root-only collapse, same-comparison remount and complete deep expand, body and Git unchanged");

            bool Unchanged(RightPanelTabs view, SelectableTextBlock exactBody) =>
                vm.IsDiffTab && !vm.IsDiffLoading && vm.ActiveThread == thread && vm.ActiveInspectorFile == selected &&
                vm.DiffCompareRef == compare &&
                vm.InspectorDiffFiles.SequenceEqual(identities) && vm.ReviewDiffFiles.SequenceEqual(reviewOrder) &&
                identities.Select(file => file.IsExpanded).SequenceEqual(expansions) &&
                body.Lines.SequenceEqual(bodyRows) && ReferenceEquals(Body(view), exactBody) &&
                Git("rev-parse", "HEAD") == head && Git("diff", "--no-ext-diff", "HEAD") == before &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index")));
            bool ExactRows(IEnumerable<string> expected) => content.GetVisualDescendants().OfType<Grid>()
                .Where(row => row.Name == "DiffJumpRow" && row.IsEffectivelyVisible)
                .Select(row => AutomationProperties.GetName(row)).OrderBy(name => name, StringComparer.Ordinal)
                .SequenceEqual(expected.OrderBy(name => name, StringComparer.Ordinal));
            bool AllDirectories(bool expanded) => dirs.All(path => Folder(path)?.IsChecked == expanded);
            static bool Label(Button button, bool expand) =>
                AutomationProperties.GetName(button) is string name && Equals(ToolTip.GetTip(button), name) &&
                (expand ? name is "Expand all folders" or "展开所有文件夹" : name is "Collapse all folders" or "折叠所有文件夹") &&
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled;

            (Flyout Menu, Control Content) Open(RightPanelTabs view)
            {
                var button = view.FindControl<Button>("DiffJumpToFile")!;
                var menu = (Flyout)button.Flyout!;
                WaitFor(() => button.IsEffectivelyVisible && button.IsArrangeValid, "actual Changes jump button is arranged");
                HitClick(button);
                WaitFor(() => menu.IsOpen && menu.Content is Control { IsEffectivelyVisible: true } shown &&
                    shown.IsAttachedToVisualTree(), "real optional folder actions are in an attached flyout");
                return (menu, (Control)menu.Content!);
            }
            T? Find<T>(string name) where T : Control => content.GetVisualDescendants().OfType<T>()
                .SingleOrDefault(item => item.Name == name && item.IsEffectivelyVisible);
            ToggleButton? Folder(string path) => content.GetVisualDescendants().OfType<ToggleButton>()
                .SingleOrDefault(item => item.Name == "ToggleDiffJumpDirectory" && item.IsEffectivelyVisible &&
                    AutomationProperties.GetName(item) == path);
            bool HasRow(string path) => content.GetVisualDescendants().OfType<Grid>().Any(row =>
                row.Name == "DiffJumpRow" && row.IsEffectivelyVisible && AutomationProperties.GetName(row) == path);
            static void HitClick(Button button)
            {
                Point point = default;
                WaitFor(() => button.IsEffectivelyEnabled && button.IsEffectivelyVisible &&
                    TopLevel.GetTopLevel(button) is { } hitHost &&
                    button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), hitHost) is { } candidate &&
                    hitHost.InputHitTest(point = candidate) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "optional grouping action owns actual native pointer hit");
                var host = TopLevel.GetTopLevel(button)!;
                host.MouseMove(point);
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Pump(80);
            }
            string Git(params string[] args)
            {
                var info = new ProcessStartInfo("git")
                { WorkingDirectory = fixture.FullName, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                info.Environment["GIT_ALLOW_PROTOCOL"] = "";
                info.Environment["GIT_NO_LAZY_FETCH"] = "1";
                info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
                foreach (var arg in args) info.ArgumentList.Add(arg);
                using var child = Process.Start(info)!;
                var output = child.StandardOutput.ReadToEnd();
                var error = child.StandardError.ReadToEnd();
                Require(child.WaitForExit(3000) && child.ExitCode == 0, "isolated Git command succeeds: " + error);
                return output.TrimEnd('\r', '\n');
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }
    }
}
