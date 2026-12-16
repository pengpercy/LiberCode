using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFuzzyFileNameHighlights()
    {
        var fixture = Directory.CreateTempSubdirectory("lc-frozen-fuzzy-name-");
        MainWindow? window = null;
        MainWindowViewModel? workspace = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        string[] paths = ["src/TestFlags.tsx", "src/SubtestFlow.tsx", "src/useSubtestFlags.ts",
            "src/useSubtestFlags/useTabActivity.ts"];
        const string wanted = "src/TestFlags.tsx";
        try
        {
            var root = fixture.CreateSubdirectory("checkout").FullName;
            foreach (var relative in paths)
            {
                var full = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "original bytes for " + relative);
            }
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.db"));
            store.WriteSetting("project.location:fuzzy-fixture", root);
            var thread = store.CreateThread("fuzzy-fixture", "Fixture", "Fuzzy files", Selection);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            window = new MainWindow { Width = 1280, Height = 900, DataContext = vm };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Files");
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var search = inspector.GetVisualDescendants().OfType<TextBox>().Single(input => input.Name == "FileTreeSearchField");
            WaitFor(() => vm.VisibleFileTreeNodes.Any(node => node.RelativePath == "src"), "normal real checkout tree mounted");
            Query("testf");
            var defaults = paths[..3];
            WaitFor(() => SettledFiles("testf", defaults),
                "default sparse search owns exactly three actual matching file rows and no inherited path-only leaf");
            var optIn = inspector.GetVisualDescendants().OfType<CheckBox>().SingleOrDefault(box =>
                box.Name == "IncludeAncestorFilePathMatches" && box.IsEffectivelyVisible)
                ?? throw new InvalidOperationException("W1040 red: the actual Files search must offer explicit relative-path matches.");
            Require(optIn.IsChecked == false, "the path-only mode is opt-in, not a new default");
            Click(window, optIn);
            WaitFor(() => optIn.IsChecked == true && SettledFiles("testf", paths),
                "explicit checkbox admits exactly the fourth frozen relative-path-only descendant");
            Query("tsfl");
            WaitFor(() => Row(wanted) is not null && optIn.IsChecked == true &&
                vm.FileTreeSearchQuery == "tsfl" && vm.FileTreeSearchStatus.Length == 0,
                "real Files query has the exact frozen match");
            Pump(200);
            var row = Row(wanted)!;
            var name = row.GetVisualDescendants().OfType<TextBlock>().Single(run => run.Name == "FileTreeMatchName");
            Require(name.IsEffectivelyVisible && Read(name) is { Text: "TestFlags.tsx", Hot: [0, 2, 4, 5] },
                "native name uses exact frozen UTF-16 emphasis at [0,2,4,5]");
            Require(AutomationProperties.GetName(row)?.Contains(wanted, StringComparison.Ordinal) == true,
                "native file match exposes full relative path to accessibility");
            ToolTip.SetIsOpen(row, true);
            try
            {
                WaitFor(() => PathTip() is { IsEffectivelyVisible: true } tip && tip.IsAttachedToVisualTree(),
                    "actual mounted tooltip paints the exact project-relative path");
                Require(Read(PathTip()!) is { Text: wanted, Hot: [4, 6, 8, 9] },
                    "native tooltip uses exact frozen UTF-16 path emphasis at [4,6,8,9]");
            }
            finally { ToolTip.SetIsOpen(row, false); }
            Query("testf");
            WaitFor(() => optIn.IsChecked == true && SettledFiles("testf", paths), "path mode still owns all four before unchecking");
            Click(window, optIn);
            WaitFor(() => optIn.IsChecked == false && SettledFiles("testf", defaults),
                "unchecking restores the exact prior sparse result without changing the query");
            Query("");
            var folder = Row("src");
            WaitFor(() => (folder = Row("src")) is not null, "clearing restores normal folder view");
            if (Row(wanted) is null) Click(window, folder!);
            WaitFor(() => Row(wanted) is not null, "ordinary file row can be seen after normal disclosure");
            var plain = Row(wanted)!;
            Require(plain.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Name == "FileTreeMatchName")
                .All(text => Read(text).Hot.Length == 0) &&
                AutomationProperties.GetName(plain) == "TestFlags.tsx" &&
                !vm.IsFileViewerVisible && vm.ActiveInspectorFile is null &&
                paths.All(path => File.ReadAllText(Path.Combine(root, path)) == "original bytes for " + path),
                "clearing removes every emphasis and search-only accessible path, without opening or changing a file");
            Console.WriteLine("Native fuzzy file names: default sparse, explicit four-path option, exact emphasis, restored default, no file open.");

            bool SettledFiles(string query, string[] expected) =>
                vm.FileTreeSearchQuery == query && vm.FileTreeSearchStatus.Length == 0 &&
                vm.VisibleFileTreeNodes.Where(node => !node.IsDirectory)
                    .Select(node => node.RelativePath.Replace(Path.DirectorySeparatorChar, '/'))
                    .ToHashSet(StringComparer.Ordinal).SetEquals(expected) &&
                vm.VisibleFileTreeNodes.Count(node => !node.IsDirectory) == expected.Length &&
                expected.All(path => Row(path) is not null);

            Button? Row(string path) => inspector.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.ActivateFileTreeNodeCommand) &&
                button.DataContext is FileTreeNode node && node.RelativePath.Replace(Path.DirectorySeparatorChar, '/') == path);
            TextBlock? PathTip()
            {
                var tip = ToolTip.GetTip(row);
                if (tip is TextBlock { Name: "FileTreeMatchPath" } direct) return direct;
                return tip is Control control ? control.GetVisualDescendants().OfType<TextBlock>()
                    .SingleOrDefault(text => text.Name == "FileTreeMatchPath") : null;
            }
            void Query(string query)
            {
                Require(search.Focus(), "actual Files search receives the keyboard");
                search.SelectAll();
                if (query.Length > 0) window.KeyTextInput(query);
                else
                {
                    window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                    window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                }
            }
            static (string Text, int[] Hot) Read(TextBlock label)
            {
                var text = new System.Text.StringBuilder();
                var marked = new List<int>();
                if (label.Inlines is { } spans)
                    foreach (var inline in spans.OfType<Run>())
                    {
                        var run = inline.Text ?? "";
                        if (inline.FontWeight == FontWeight.SemiBold)
                            marked.AddRange(Enumerable.Range(text.Length, run.Length));
                        text.Append(run);
                    }
                return (text.Length == 0 ? label.Text ?? "" : text.ToString(), marked.ToArray());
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
