using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFileTreeColdAncestor()
    {
        // Frozen T3 apps/mobile-nitro/src/features/files/fileTree.test.ts:20.
        // ebac32f0501ed35b: exact collapsed, expanded, and search-forced ancestor vectors.
        // Keep auth unopened and distinguish the temporary search projection from its real disclosure.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string draft = "Unsent fixture draft";
        const string payload = "export const login = true;\n";
        var fixture = Directory.CreateTempSubdirectory("native-file-tree-cold-ancestor-");
        MainWindow? window = null;
        MainWindowViewModel? vm = null;
        try
        {
            var checkout = fixture.CreateSubdirectory("workspace");
            var src = checkout.CreateSubdirectory("src");
            var auth = src.CreateSubdirectory("auth");
            var login = Path.Combine(auth.FullName, "login.ts");
            var readme = Path.Combine(checkout.FullName, "README.md");
            File.WriteAllText(login, payload);
            File.WriteAllText(readme, "# Fixture\n");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "store.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:cold-tree-fixture", checkout.FullName);
            var owner = store.CreateThread("cold-tree-fixture", "Cold tree", "Exact native file tree", Selection);
            vm = new MainWindowViewModel(store) { ActiveThread = owner, IsRightPanelOpen = true, ComposerText = draft };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            window = new MainWindow { Width = 1320, Height = 780, DataContext = vm };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Files");
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var items = inspector.FindControl<ItemsControl>("InspectorFileTreeRows")!;
            var search = inspector.FindControl<TextBox>("FileTreeSearchField")!;
            string[] roots = ["0:src", "0:README.md"];
            string[] disclosed = ["0:src", "1:src/auth", "0:README.md"];
            string[] matching = ["0:src", "1:src/auth", "2:src/auth/login.ts"];
            var childrenLoaded = typeof(FileTreeNode).GetField("ChildrenLoaded", hidden)
                ?? throw new InvalidOperationException("The native disclosure load witness is unavailable.");
            bool Loaded(FileTreeNode node) => (bool)childrenLoaded.GetValue(node)!;

            WaitFor(() => RowsMatch(roots), "exact frozen roots are physically mounted in directory-first visual order");
            var rootNode = Node("src");
            Require(rootNode.IsDirectory && !rootNode.IsExpanded && !Loaded(rootNode),
                "preflight: the native src folder actually starts collapsed and unloaded");
            Require(Node("README.md").FullPath == readme, "native root file is the exact local README");

            Click(window, Row("src"));
            WaitFor(() => RowsMatch(disclosed), "actual native click expands only the first directory level");
            var authNode = Node("src/auth");
            Require(Node("src").IsExpanded && authNode.IsDirectory && !authNode.IsExpanded && !Loaded(authNode),
                "the exact nested auth folder has never loaded its children or been disclosed");
            Click(window, Row("src"));
            WaitFor(() => RowsMatch(roots), "a second native click restores the exact collapsed roots before search");
            Require(!rootNode.IsExpanded && !Loaded(authNode), "the backing auth folder remains unopened before typing");
            RequireNoOpening();
            Console.WriteLine("Native cold-tree preflight: collapsed roots, actual src disclosure, auth children never loaded, collapsed again.");

            Require(search.Focus() && search.IsFocused, "the real native filename search accepts typing");
            window.KeyTextInput("login.ts");
            WaitFor(() => search.Text == "login.ts" && vm.FileTreeSearchQuery == "login.ts" && RowsMatch(matching),
                "an exact cold search must mount both ancestor depths and the actual nested file, excluding unrelated README");
            Require(Node("src").IsDirectory && Node("src/auth").IsDirectory &&
                !Node("src/auth/login.ts").IsDirectory && Node("src/auth/login.ts").FullPath == login,
                "search results contain the correct local file and its ancestors, not aliases");
            Require(!rootNode.IsExpanded && !authNode.IsExpanded && !Loaded(authNode),
                "temporary search projection cannot eagerly disclose or load the backing lazy directory");
            RequireNoOpening();

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            WaitFor(() => string.IsNullOrEmpty(search.Text) && vm.FileTreeSearchQuery == "" && RowsMatch(roots),
                "actual Escape clears the query and restores exactly the original collapsed root view");
            Require(search.IsFocused && !Node("src").IsExpanded && !Loaded(authNode),
                "clearing search retains search focus and does not leave any forced disclosure behind");
            Click(window, Row("src"));
            WaitFor(() => RowsMatch(disclosed), "reopening the original folder after search restores exactly the one-level view");
            Require(!Node("src/auth").IsExpanded && !Loaded(Node("src/auth")),
                "the nested folder is visibly still collapsed and its children have never been loaded");
            RequireNoOpening();
            Console.WriteLine("Native file tree cold ancestor: exact frozen three projections, query/clear and lazy disclosure independence passed.");

            FileTreeNode Node(string relative) => vm.VisibleFileTreeNodes.Single(node =>
                node.RelativePath.Replace(Path.DirectorySeparatorChar, '/') == relative);
            Button Row(string relative) => PhysicalRows().Single(button =>
                button.DataContext is FileTreeNode node &&
                node.RelativePath.Replace(Path.DirectorySeparatorChar, '/') == relative);
            Button[] PhysicalRows() => items.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                button.DataContext is FileTreeNode && ReferenceEquals(button.Command, vm.ActivateFileTreeNodeCommand) &&
                button.Bounds.Height > 0 && button.TranslatePoint(new Point(0, 0), items) is not null)
                .OrderBy(button => button.TranslatePoint(new Point(0, 0), items)!.Value.Y)
                .ToArray();
            bool RowsMatch(string[] expected)
            {
                static string Key(FileTreeNode node) => $"{node.Depth}:{node.RelativePath.Replace(Path.DirectorySeparatorChar, '/')}";
                var buttons = PhysicalRows();
                return vm.VisibleFileTreeNodes.Select(Key).SequenceEqual(expected) &&
                    buttons.Select(button => Key((FileTreeNode)button.DataContext!)).SequenceEqual(expected) &&
                    buttons.All(button => button.IsEffectivelyEnabled &&
                        ReferenceEquals(button.CommandParameter, button.DataContext));
            }
            void RequireNoOpening()
            {
                Require(vm.IsFileTreeVisible && !vm.IsFileViewerVisible && vm.ActiveInspectorFile is null &&
                    vm.OpenFiles.Count == 0 && vm.ActiveThread?.ThreadId == owner.ThreadId &&
                    vm.ComposerText == draft && store.GetThread(owner.ThreadId)!.Turns.Count == 0 &&
                    File.ReadAllText(login) == payload && File.ReadAllText(readme) == "# Fixture\n",
                    "folder and search interactions never open a source, change thread/draft, send a turn or rewrite fixture files");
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
