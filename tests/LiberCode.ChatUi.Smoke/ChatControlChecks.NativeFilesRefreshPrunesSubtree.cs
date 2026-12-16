using System.Collections.Specialized;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesRefreshPrunesSubtree()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "files-prune-subtree";
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout").FullName;
        var src = Directory.CreateDirectory(Path.Combine(repo, "src"));
        var removed = src.CreateSubdirectory("a");
        removed.CreateSubdirectory("b");
        File.WriteAllText(Path.Combine(removed.FullName, "c.ts"), "const removed = true;\n");
        var sibling = src.CreateSubdirectory("ab"); // A shared prefix does not make this part of src/a.
        var kept = src.CreateSubdirectory("keep");
        var keptFile = Path.Combine(kept.FullName, "live.ts");
        File.WriteAllText(keptFile, "const untouched = true;\n");
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            var init = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", ["init", "-q"], deadline.Token,
                environment: new Dictionary<string, string>
                {
                    ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = Path.Combine(fixture.Root.FullName, "no.gitconfig"), ["GIT_TERMINAL_PROMPT"] = "0"
                })).GetAwaiter().GetResult();
            Require(init.ExitCode == 0, "disposable local Git checkout initializes");
        }
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, repo);
        var thread = store.CreateThread(project, "Fixture", "Files prune", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1360, Height = 900, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            Button? FindRow(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(row =>
                row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.Classes.Contains("file-tree-row") &&
                row.CommandParameter is FileTreeNode node && PathKey(node) == path);
            Button Row(string path)
            {
                WaitFor(() => FindRow(path) is not null, "native Files mounts " + path);
                return FindRow(path)!;
            }
            Click(window, Row("src"));
            Click(window, Row("src/a"));
            Require(Row("src/a/b") is not null && Row("src/a/c.ts") is not null &&
                Row("src/a").CommandParameter is FileTreeNode { IsExpanded: true },
                "the missing subtree starts expanded and all three rows are mounted");
            Click(window, Row("src/keep"));
            var unaffectedButton = Row("src/keep");
            var parent = (FileTreeNode)Row("src").CommandParameter!;
            var unaffected = (FileTreeNode)unaffectedButton.CommandParameter!;
            var leaf = (FileTreeNode)Row("src/keep/live.ts").CommandParameter!;
            var prefixSibling = (FileTreeNode)Row("src/ab").CommandParameter!;
            Require(parent.IsExpanded && unaffected.IsExpanded && unaffected.IsSelected && unaffectedButton.Focus(),
                "surviving selected and expanded branch has native input focus before toolbar action");
            var removedIndex = vm.VisibleFileTreeNodes.IndexOf((FileTreeNode)Row("src/a").CommandParameter!);
            var changes = new List<(NotifyCollectionChangedAction Action, int Index, string[] Paths)>();
            NotifyCollectionChangedEventHandler Observe = (_, e) => changes.Add((e.Action, e.OldStartingIndex,
                e.OldItems?.OfType<FileTreeNode>().Select(PathKey).ToArray() ?? []));
            vm.VisibleFileTreeNodes.CollectionChanged += Observe;
            try
            {
                Directory.Delete(removed.FullName, recursive: true); // Own disposable synthetic subtree only.
                var refresh = panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    b.IsEffectivelyEnabled && ReferenceEquals(b.Command, vm.RefreshFileTreeCommand));
                Require(refresh.Focus(), "actual refresh toolbar button takes focus");
                Click(window, refresh);
                WaitFor(() => FindRow("src/a") is null && FindRow("src/a/b") is null && FindRow("src/a/c.ts") is null &&
                    !vm.VisibleFileTreeNodes.Any(n => PathKey(n) == "src/a" || PathKey(n).StartsWith("src/a/", StringComparison.Ordinal))
                    && FindRow("src/ab") is not null, "actual Files Refresh removed only the previously mounted subtree");
                Require(changes.Count == 1 && changes[0].Action == NotifyCollectionChangedAction.Remove &&
                    changes[0].Index == removedIndex && changes[0].Paths.SequenceEqual(["src/a", "src/a/b", "src/a/c.ts"]) &&
                    ReferenceEquals(FindRow("src")?.CommandParameter, parent) &&
                    ReferenceEquals(FindRow("src/ab")?.CommandParameter, prefixSibling) &&
                    ReferenceEquals(FindRow("src/keep")?.CommandParameter, unaffected) &&
                    ReferenceEquals(FindRow("src/keep/live.ts")?.CommandParameter, leaf),
                    "W1050 red: actual Files Refresh must publish one recursive subtree removal without resetting unchanged rows.");
                Require(parent.IsExpanded && unaffected.IsExpanded && unaffected.IsSelected && refresh.IsFocused &&
                    FindRow("src/keep")!.Focus(), "surviving selected folder stays interactive and refresh publication preserves toolbar focus");
                Require(Directory.Exists(sibling.FullName) && File.ReadAllText(keptFile) == "const untouched = true;\n" &&
                    !vm.IsFileViewerVisible && vm.OpenFiles.Count == 0 &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0, "refresh does not open or modify surviving files or turns");
            }
            finally { vm.VisibleFileTreeNodes.CollectionChanged -= Observe; }
            Console.WriteLine("Native Files refresh: one recursive subtree removal keeps exact unaffected loaded row identities, selection, and focus.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
        static string PathKey(FileTreeNode node) => node.RelativePath.Replace('\\', '/');
    }
}
