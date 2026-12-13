using System.Collections;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeVisibleFileContents()
    {
        // Frozen 15a3ce8 WorkspaceEntries.test.ts:445, deliberately scoped to visible local files.
        var fixture = Directory.CreateTempSubdirectory("libercode-visible-content-");
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        MainWindow? window = null;
        MainWindowViewModel? vm = null;
        try
        {
            var root = fixture.CreateSubdirectory("checkout");
            var source = root.CreateSubdirectory("src");
            var shapes = Path.Combine(source.FullName, "shapes.ts");
            const string text = "export const square = 4;\nexport const Square = 16;\nexport const squareSize = 8;\n";
            File.WriteAllText(shapes, text);
            File.WriteAllText(Path.Combine(source.FullName, "other.ts"), "const circle = true;\n");
            using var engine = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.db"));
            engine.WriteSetting("project.location:content", root.FullName);
            var thread = engine.CreateThread("content", "Local project", "Find contents", Selection);
            vm = new MainWindowViewModel(engine) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            window = new MainWindow { Width = 1320, Height = 780, DataContext = vm };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Files");
            Pump(160);
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            Click(window, panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.DataContext is FileTreeNode { IsDirectory: true, Name: "src" } &&
                ReferenceEquals(button.Command, vm.ActivateFileTreeNodeCommand)));
            Require(vm.VisibleFileTreeNodes.Count == 3 && vm.VisibleFileTreeNodes.Any(node => node.FullPath == shapes) &&
                    panel.FindControl<TextBox>("FileTreeSearchField") is { IsEffectivelyVisible: true, IsEnabled: true },
                "the actual Files tree has expanded src with both fixture files and its path search mounted");
            var input = panel.FindControl<TextBox>("VisibleContentQuery");
            var submit = panel.FindControl<Button>("FindVisibleContents");
            Require(input is { IsEffectivelyVisible: true } && submit is { IsEffectivelyVisible: true, IsEnabled: true },
                "Expanded src: two files and filename search ready, but no visible-file whole-word content search.");
            var status = panel.FindControl<TextBlock>("VisibleContentStatus")!;

            Search("Square");
            WaitFor(() => Results().Length == 2, "only the two exact words should match");
            var rows = Results();
            for (var i = 0; i < 2; i++)
            {
                var hit = rows[i].DataContext!;
                var ranges = ((IEnumerable)Property(hit, "MatchRanges")).Cast<object>().ToArray();
                Require((string)Property(hit, "Path") == "src/shapes.ts" && (int)Property(hit, "LineNumber") == i + 1 &&
                        rows[i].Content as string == $"src/shapes.ts:{i + 1}:14" &&
                        ranges.Length == 1 && (int)Property(ranges[0], "Start") == 13 && (int)Property(ranges[0], "End") == 19,
                    "native result exposes projected relative path, 1-based row and precise half-open UTF-16 range");
            }
            Require(status.Text == "2" && !vm.IsFileViewerVisible && vm.FileTreeSearchQuery == "",
                "the result is complete; searching never opens files or replaces the path query");

            Query("circle");
            Require(Results().Length == 0, "typing a different word invalidates both old targets without auto-reading");
            Click(window, submit!);
            WaitFor(() => Results() is [{ Content: "src/other.ts:1:7" }], "a second file is independently searchable");
            // New tabs are added after the click verifies its bytes, before the preview binds.
            // Simulate an editor rewriting this disposable source at exactly that boundary.
            var other = Path.Combine(source.FullName, "other.ts");
            var replaced = false;
            void ReplaceDuringOpen(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
            {
                if (!replaced && vm.OpenFiles.Any(file => file.FullPath == other))
                {
                    File.WriteAllText(other, "const comet = true;\n");
                    replaced = true;
                }
            }
            vm.OpenFiles.CollectionChanged += ReplaceDuringOpen;
            try
            {
                Click(window, Results().Single());
                WaitFor(() => replaced && vm.IsFileViewerVisible && vm.ActiveInspectorFile?.FullPath == other &&
                    panel.FindControl<ItemsControl>("FileLines")?.ContainerFromIndex(0) is
                        { IsEffectivelyVisible: true, DataContext: InspectorFileLine { Text: "const circle = true;", IsTarget: true } },
                    "the clicked snapshot is rendered, not a stale position in a second version");
                Require(File.ReadAllText(other) == "const comet = true;\n", "the later change is not overwritten");
            }
            finally { vm.OpenFiles.CollectionChanged -= ReplaceDuringOpen; }
            Click(window, panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.BackToInspectorFileTreeCommand)));
            WaitFor(() => input!.IsEffectivelyVisible && input.Text == "" && Results().Length == 0,
                "a return to the tree leaves no prior result or pending click");
            Search("comet");
            WaitFor(() => Results() is [{ Content: "src/other.ts:1:7" }], "an explicit new search reads the new bytes");
            File.WriteAllText(other, "const circle = true;\n");
            Click(window, Results().Single());
            WaitFor(() => Results().Length == 0 && input!.IsEffectivelyVisible && !vm.IsFileViewerVisible &&
                !string.IsNullOrWhiteSpace(status.Text) && status.Text != "1",
                "a file changed before activation must not navigate to a stale coordinate");
            Search("Square");
            WaitFor(() => Results().Length == 2, "fresh query restores the exact two source targets");
            Click(window, Results()[1]);
            WaitFor(() => vm.ActiveInspectorFile is { LineRange: "2", Column: 14 } file && file.FullPath == shapes &&
                vm.IsFileViewerVisible && panel.FindControl<ItemsControl>("FileLines")?.ContainerFromIndex(1) is
                    { IsEffectivelyVisible: true, DataContext: InspectorFileLine { Number: 2, Text: "export const Square = 16;", IsTarget: true } },
                "a real click opens the matching file and highlights line two with a 1-based column");
            Require(File.ReadAllText(shapes) == text && vm.ActiveThread?.ThreadId == thread.ThreadId,
                "source contents and active conversation are untouched");
            Console.WriteLine("Visible Files: Square rows 1/2 UTF-16 [13,19), complete; circle in other.ts; clicked row 2 column 14.");

            object Property(object instance, string name) => instance.GetType().GetProperty(name)!.GetValue(instance)!;
            Button[] Results() => panel.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("visible-content-result")).ToArray();
            void Query(string query)
            {
                Require(input!.Focus(), "the visible-content query accepts focus");
                input.SelectAll();
                window.KeyTextInput(query);
                Pump(60);
                Require(input.Text == query, "native text input reached the content field");
            }
            void Search(string query)
            {
                Query(query);
                Click(window, submit!);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            fixture.Delete(recursive: true);
        }
    }
}
