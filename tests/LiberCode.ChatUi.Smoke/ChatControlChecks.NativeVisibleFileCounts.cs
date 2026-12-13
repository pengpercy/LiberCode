using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeVisibleFileCounts()
    {
        // ProjectContentSearchDialog.composition.browser.test.tsx:78-93.
        var folder = Directory.CreateTempSubdirectory("libercode-content-counts-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var root = folder.CreateSubdirectory("project");
            var otherRoot = folder.CreateSubdirectory("other");
            var big = Path.Combine(root.FullName, "big.ts");
            var text = string.Join("\n", Enumerable.Repeat("計画", 150));
            File.WriteAllText(big, text);
            File.WriteAllText(Path.Combine(root.CreateSubdirectory("left").FullName, "big.ts"), "共同 共同");
            File.WriteAllText(Path.Combine(root.CreateSubdirectory("right").FullName, "big.ts"), "共同\n共同");
            File.WriteAllText(Path.Combine(root.CreateSubdirectory("limit").FullName, "many.ts"),
                string.Join("\n", Enumerable.Repeat("上限", 201)));
            File.WriteAllText(Path.Combine(otherRoot.FullName, "big.ts"), "計画");
            using var store = new SqliteOrchestrationEngine(Path.Combine(folder.FullName, "workspace.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:counts", root.FullName);
            store.WriteSetting("project.location:other", otherRoot.FullName);
            var first = store.CreateThread("counts", "Counts", "Search", Selection);
            var second = store.CreateThread("other", "Other", "Search", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = first, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
            try
            {
                window.Show();
                vm.SelectInspectorTabCommand.Execute("Files");
                Pump(160);
                var panel = window.FindControl<RightPanelTabs>("Inspector")!;
                var input = panel.FindControl<TextBox>("VisibleContentQuery")!;
                var submit = panel.FindControl<Button>("FindVisibleContents")!;
                var status = panel.FindControl<TextBlock>("VisibleContentStatus")!;
                WaitFor(() => input.IsEffectivelyVisible && submit.Bounds.Width > 0 &&
                    vm.VisibleFileTreeNodes.Any(node => node.FullPath == big), "the native Files search is mounted");
                Require(vm.VisibleFileTreeNodes.Count(node => !node.IsDirectory) == 1,
                    "only the 150-line file is visible before expanding any directories");
                Search("計画", 100);
                Require(Partial() && vm.VisibleContentResults.Select(row => row.LineNumber).SequenceEqual(Enumerable.Range(1, 100)) &&
                    vm.VisibleContentResults.All(row => row.Path == "big.ts") && !vm.IsFileViewerVisible,
                    "the existing click budget is retained and the partial notice stays visible");
                Require(Counts() is [var header] && InViewport(header, "big.ts", "150"),
                    "the visible big.ts header must count all 150 matching lines, not just its 100 clickable rows");

                var stale = vm.VisibleContentResults[0];
                TypeQuery("共同");
                Require(vm.VisibleContentResults.Count == 0 && Counts().Length == 0 && string.IsNullOrEmpty(status.Text),
                    "a changed query revokes both rows and headers before another read");
                vm.OpenVisibleContentCommand.Execute(stale);
                Pump(80);
                Require(!vm.IsFileViewerVisible && vm.OpenFiles.Count == 0, "the old counted result cannot open");
                Expand("left");
                Expand("right");
                Search("共同", 3);
                var headers = Counts();
                Require(headers.Length == 2 && headers.Any(h => InViewport(h, "left/big.ts", "1")) &&
                    headers.Any(h => InViewport(h, "right/big.ts", "2")) && status.Text == "3" &&
                    vm.VisibleContentResults.Single(row => row.Path == "left/big.ts").MatchRanges.Count == 2,
                    "full relative paths own distinct counts; two spans on one line count once");

                Expand("limit");
                Search("上限", 100);
                Require(Partial() && Counts() is [var capped] && InViewport(capped, "limit/many.ts", "200+"),
                    "more than 200 source lines is a lower bound, not a fabricated exact count");
                Search("計画", 100);
                var old = vm.VisibleContentResults[0];
                var target = Results().Single(b => ReferenceEquals(b.DataContext, old));
                Press(target);
                WaitFor(() => vm.IsFileViewerVisible && vm.ActiveInspectorFile is { LineRange: "1", Column: 1 } file &&
                    file.FullPath == big && panel.FindControl<ItemsControl>("FileLines")?.ContainerFromIndex(0) is
                        { DataContext: InspectorFileLine { Text: "計画", IsTarget: true } },
                    "the header does not intercept the first checked result");
                Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.BackToInspectorFileTreeCommand)));
                WaitFor(() => input.IsEffectivelyVisible && input.Text == "" && Counts().Length == 0,
                    "closing the preview leaves no stale header");
                Search("計画", 100);
                var previous = vm.VisibleContentResults[0];
                vm.SelectThreadCommand.Execute(second);
                WaitFor(() => vm.ActiveThread?.ThreadId == second.ThreadId && vm.VisibleContentQuery == "" &&
                    vm.VisibleContentResults.Count == 0 && Counts().Length == 0, "changing projects revokes the result set");
                vm.OpenVisibleContentCommand.Execute(previous);
                Pump(80);
                Require(!vm.IsFileViewerVisible && vm.ActiveThread?.ThreadId == second.ThreadId &&
                    File.ReadAllText(big) == text && store.ReadComposerQueue().Count == 0,
                    "stale result cannot open in the next project or write source");

                Button[] Results() => panel.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("visible-content-result")).ToArray();
                TextBlock[] Counts() => panel.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => t.IsEffectivelyVisible && t.Classes.Contains("visible-content-count")).ToArray();
                bool Partial() => status.IsEffectivelyVisible && status.Text is
                    "100（仅部分文件或行）" or "100 (some files or lines omitted)";
                bool InViewport(TextBlock count, string path, string expected)
                {
                    if (count.Text != expected || count.DataContext is not VisibleContentHit hit || hit.Path != path ||
                        count.Bounds.Width <= 0 || count.Bounds.Height <= 0) return false;
                    var scroll = count.GetVisualAncestors().OfType<ScrollViewer>().First();
                    return count.TranslatePoint(default, scroll) is { } point && point.X >= 0 && point.Y >= 0 &&
                        point.X + count.Bounds.Width <= scroll.Bounds.Width + 1 &&
                        point.Y + count.Bounds.Height <= scroll.Bounds.Height + 1 &&
                        count.GetVisualParent() is Grid group && group.Children.OfType<TextBlock>()
                            .Any(t => t.IsEffectivelyVisible && t.Text == path);
                }
                void Press(Button button)
                {
                    WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 &&
                        window.InputHitTest(Center(button, window)) is Visual hit &&
                        (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "the button owns its hit point");
                    Click(window, button);
                }
                void Expand(string name)
                {
                    var button = panel.GetVisualDescendants().OfType<Button>().Single(b =>
                        b.IsEffectivelyVisible && b.DataContext is FileTreeNode { IsDirectory: true } dir &&
                        dir.Name == name && ReferenceEquals(b.Command, vm.ActivateFileTreeNodeCommand));
                    Press(button);
                    WaitFor(() => vm.VisibleFileTreeNodes.Any(node => !node.IsDirectory &&
                        Path.GetFileName(Path.GetDirectoryName(node.FullPath)) == name), "the chosen folder expanded");
                }
                void TypeQuery(string query)
                {
                    Require(input.Focus(), "search input takes focus");
                    input.SelectAll();
                    window.KeyTextInput(query);
                    Pump(60);
                    Require(input.Text == query && vm.VisibleContentQuery == query, "text input reached Files");
                }
                void Search(string query, int count)
                {
                    if (input.Text != query) TypeQuery(query);
                    Press(submit);
                    WaitFor(() => !vm.FindVisibleContentsCommand.IsRunning && vm.VisibleContentResults.Count == count &&
                        Results() is { Length: > 0 and <= 100 } rows && rows.Length == count && rows[0].Bounds.Height > 0,
                        "expected the bounded result controls for " + query);
                    var rendered = Results();
                    Require(rendered.Length == count && rendered.Select((button, index) =>
                        ReferenceEquals(button.Command, vm.OpenVisibleContentCommand) && button.IsEffectivelyEnabled &&
                        ReferenceEquals(button.CommandParameter, vm.VisibleContentResults[index])).All(owns => owns),
                        "every displayed result has its own live, ordered click target");
                    var headers = Counts();
                    Console.WriteLine($"Files {query}: targets={vm.VisibleContentResults.Count}, buttons={rendered.Length}, headers={headers.Length}");
                    foreach (var label in headers.Take(100))
                    {
                        var viewer = label.GetVisualAncestors().OfType<ScrollViewer>().First();
                        Console.WriteLine($"Header {((VisibleContentHit)label.DataContext!).Path} '{label.Text}' " +
                            $"at {label.TranslatePoint(default, viewer)}, bounds={label.Bounds}, viewer={viewer.Bounds}.");
                    }
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
