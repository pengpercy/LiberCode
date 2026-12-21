using System.Collections.Specialized;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void NativeFilesIdenticalRefreshPreservesRows()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("plain-files");
        var src = root.CreateSubdirectory("src");
        var mass = src.CreateSubdirectory("mass");
        var keep = src.CreateSubdirectory("keep");
        const int numberOfFiles = 1024;
        for (var i = 0; i < numberOfFiles; i++)
            File.WriteAllText(Path.Combine(mass.FullName, $"w{i:D4}.ts"), "export {};\n");
        var original = Path.Combine(keep.FullName, "live.ts");
        File.WriteAllText(original, "export const unchanged = true;\n");
        File.WriteAllText(Path.Combine(root.FullName, "root.ts"), "export {};\n");
        Require(!Directory.Exists(Path.Combine(root.FullName, ".git")), "the no-decoration fixture really is not a Git repository");

        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "identical-files.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        const string project = "files-unchanged";
        store.WriteSetting("project.location:" + project, root.FullName);
        var thread = store.CreateThread(project, "Fixture", "Unchanged Files refresh", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1360, Height = 900, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            Click(window, Row("src"));
            Click(window, Row("src/mass"));
            WaitFor(() => vm.VisibleFileTreeNodes.Count == numberOfFiles + 4,
                "the actual expanded large folder publishes every real file before we refresh it");
            Click(window, Row("src/keep"));
            WaitFor(() => vm.VisibleFileTreeNodes.Count == numberOfFiles + 5 && Find("src/keep/live.ts") is not null,
                "the second actual expanded directory publishes its own visible file");
            var retained = vm.VisibleFileTreeNodes.ToArray();
            var selected = (FileTreeNode)Row("src/keep").CommandParameter!;
            Require(selected.IsSelected && selected.IsExpanded, "the active selection is a mounted expanded directory");

            // Observe the already-existing scan sequence; do not inject result
            // rows or a completion. Absence of a collection notification alone
            // cannot prove that a clicked refresh actually finished.
            var ownerField = typeof(MainWindowViewModel).GetField("_fileTreeReload", hidden)!;
            var owner = ownerField.GetValue(vm)!;
            var sequence = (LocalFileTreeReadSequence)owner.GetType().GetProperty("Sequence")!.GetValue(owner)!;
            var requested = typeof(LocalFileTreeReadSequence).GetField("_requested", hidden)!;
            var previous = (long)requested.GetValue(sequence)!;
            Require(!sequence.IsPending, "the first live native scan has already settled");
            var refresh = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                button.IsEffectivelyEnabled && ReferenceEquals(button.Command, vm.RefreshFileTreeCommand));
            var events = new List<NotifyCollectionChangedAction>();
            NotifyCollectionChangedEventHandler observe = (_, args) => events.Add(args.Action);
            vm.VisibleFileTreeNodes.CollectionChanged += observe;
            try
            {
                Require(window.InputHitTest(Center(refresh, window)) is Visual hit &&
                    (ReferenceEquals(hit, refresh) || refresh.IsVisualAncestorOf(hit)),
                    "the mounted Files refresh button owns the physical hit");
                Click(window, refresh);
                WaitFor(() => ReferenceEquals(owner, ownerField.GetValue(vm)) &&
                    (long)requested.GetValue(sequence)! > previous && !sequence.IsPending,
                    "a new scan triggered by the real refresh publishes and settles on the same owned tree");
                Require(events.Count == 0 && vm.VisibleFileTreeNodes.SequenceEqual(retained, ReferenceEqualityComparer.Instance),
                    "native identical Files refresh red: a completed unchanged scan must not recreate rows or reset the projection");
                Require(ReferenceEquals(Row("src/keep").CommandParameter, selected) && selected.IsSelected && selected.IsExpanded &&
                    File.ReadAllText(original) == "export const unchanged = true;\n",
                    "refresh leaves the real selection, expansion and file bytes intact");
            }
            finally { vm.VisibleFileTreeNodes.CollectionChanged -= observe; }

            var toggleBaseline = vm.VisibleFileTreeNodes.ToArray();
            var position = Array.IndexOf(toggleBaseline, selected) + 1;
            Require(position > 0 && selected.IsExpanded,
                "the actual keep folder already owns its loaded child before the cached toggle");
            var branch = toggleBaseline.Skip(position).TakeWhile(node => node.Depth > selected.Depth).ToArray();
            var outside = toggleBaseline.Take(position).Concat(toggleBaseline.Skip(position + branch.Length)).ToArray();
            Require(branch.Length == 1 && branch[0].RelativePath.Replace('\\', '/') == "src/keep/live.ts",
                "one affected child and the unrelated mounted expanded mass folder exercise a true local toggle scope");
            var unrelated = (FileTreeNode)Row("src/mass").CommandParameter!;
            var changes = new List<NotifyCollectionChangedEventArgs>();
            NotifyCollectionChangedEventHandler observeToggle = (_, args) => changes.Add(args);
            vm.VisibleFileTreeNodes.CollectionChanged += observeToggle;
            try
            {
                ToggleKeep();
                WaitFor(() => !selected.IsExpanded && Find("src/keep/live.ts") is null && unrelated.IsExpanded,
                    "the physical click collapses only the loaded target row");
                Require(changes is [var removed] && removed.Action == NotifyCollectionChangedAction.Remove &&
                    removed.OldStartingIndex == position && removed.OldItems!.Cast<FileTreeNode>()
                        .SequenceEqual(branch, ReferenceEqualityComparer.Instance) &&
                    vm.VisibleFileTreeNodes.SequenceEqual(outside, ReferenceEqualityComparer.Instance),
                    "native loaded Files folder toggle red: collapsing a cached folder emits one exact range without resetting siblings");
                Require(ReferenceEquals(Row("src/keep").CommandParameter, selected) && selected.IsSelected &&
                    ReferenceEquals(Row("src/mass").CommandParameter, unrelated),
                    "collapsed selection and the independently mounted branch retain their original row objects");
                changes.Clear();
                ToggleKeep();
                WaitFor(() => selected.IsExpanded && Find("src/keep/live.ts") is not null,
                    "the physical second click reopens the cached branch");
                Require(changes is [var added] && added.Action == NotifyCollectionChangedAction.Add &&
                    added.NewStartingIndex == position && added.NewItems!.Cast<FileTreeNode>()
                        .SequenceEqual(branch, ReferenceEqualityComparer.Instance) &&
                    vm.VisibleFileTreeNodes.SequenceEqual(toggleBaseline, ReferenceEqualityComparer.Instance) &&
                    ReferenceEquals(Row("src/mass").CommandParameter, unrelated) && unrelated.IsExpanded && selected.IsSelected,
                    "reopening inserts the original cached child once without replacing unrelated visible rows");
            }
            finally { vm.VisibleFileTreeNodes.CollectionChanged -= observeToggle; }

            void ToggleKeep()
            {
                var row = Row("src/keep");
                Require(ReferenceEquals(row.CommandParameter, selected) &&
                    window.InputHitTest(Center(row, window)) is Visual hit &&
                    (ReferenceEquals(hit, row) || row.IsVisualAncestorOf(hit)),
                    "the exact mounted cached folder receives the real click");
                Click(window, row);
            }

            Button? Find(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(row =>
                row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.Classes.Contains("file-tree-row") &&
                row.CommandParameter is FileTreeNode node && node.RelativePath.Replace('\\', '/') == path);
            Button Row(string path)
            {
                WaitFor(() => Find(path) is not null, "native Files has a mounted row for " + path);
                return Find(path)!;
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }

    internal static void NativeFilesRefreshRetainsExpandedRows()
    {
        NativeFilesIdenticalRefreshPreservesRows();
        // Native UI witness for the refresh-retention portion of frozen
        // useDirectoryEntries.browser.test.tsx:122 (b50027fc2380fd93).
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout").FullName;
        var src = Directory.CreateDirectory(Path.Combine(repo, "src"));
        var lib = src.CreateSubdirectory("lib");
        var small = src.CreateSubdirectory("small");
        var old = Path.Combine(lib.FullName, "old.ts");
        var replacement = Path.Combine(lib.FullName, "new.ts");
        File.WriteAllText(old, "export const oldValue = true;\n");
        File.WriteAllText(Path.Combine(repo, "root-existing.ts"), "export {};\n");
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            var init = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", ["init", "-q"], deadline.Token,
                environment: new Dictionary<string, string>
                {
                    ["GIT_ALLOW_PROTOCOL"] = "file",
                    ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = Path.Combine(fixture.Root.FullName, "no.gitconfig"),
                    ["GIT_TERMINAL_PROMPT"] = "0"
                })).GetAwaiter().GetResult();
            Require(init.ExitCode == 0, "the local disposable Git fixture initializes: " + init.StdErr);
        }

        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        const string project = "files-retain";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, repo);
        var thread = store.CreateThread(project, "Fixture", "Files refresh", Selection);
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
                row.CommandParameter is FileTreeNode node && node.RelativePath.Replace('\\', '/') == path);
            Button Row(string path)
            {
                WaitFor(() => FindRow(path) is not null, "native Files mounts " + path);
                return FindRow(path)!;
            }

            Row("root-existing.ts");
            Require(FindRow("src/lib") is null, "the original mounted Files tree begins collapsed");
            Click(window, Row("src"));
            Click(window, Row("src/lib"));
            Row("src/lib/old.ts");
            Require(Row("src").CommandParameter is FileTreeNode { IsExpanded: true } &&
                    Row("src/lib").CommandParameter is FileTreeNode { IsExpanded: true, IsSelected: true },
                "native folder clicks create two levels of live expansion and select the inner folder");

            var refresh = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                ReferenceEquals(button.Command, vm.RefreshFileTreeCommand));
            Click(window, Row("src/small"));
            var childrenLoaded = typeof(FileTreeNode).GetField("ChildrenLoaded", hidden)!;
            WaitFor(() => FindRow("src/small")?.CommandParameter is FileTreeNode
                { IsSelected: true, IsExpanded: true, IsDirectoryLoading: false } empty &&
                childrenLoaded.GetValue(empty) is true,
                "the existing empty small directory is genuinely expanded and loaded before adding files");
            var untouched = vm.VisibleFileTreeNodes.ToArray();
            var parent = (FileTreeNode)Row("src").CommandParameter!;
            var retainedBranch = (FileTreeNode)Row("src/lib").CommandParameter!;
            var selected = (FileTreeNode)Row("src/small").CommandParameter!;
            var oldLeaf = (FileTreeNode)Row("src/lib/old.ts").CommandParameter!;
            var insertAt = vm.VisibleFileTreeNodes.IndexOf(selected) + 1;
            Require(insertAt > 0 && selected.IsSelected && selected.IsExpanded && parent.IsExpanded &&
                retainedBranch.IsExpanded && !vm.VisibleFileTreeNodes.Any(node => PathKey(node).StartsWith("src/small/")),
                "the existing empty directory has an actual insertion point below its own mounted row");
            string[] additions = Enumerable.Range(1, 301).Select(index => $"more-{index:D3}.ts").ToArray();
            string[] additionPaths = additions.Select(name => "src/small/" + name).ToArray();
            var notices = new List<(NotifyCollectionChangedAction Action, int Index, string[] Paths)>();
            NotifyCollectionChangedEventHandler observe = (_, delta) => notices.Add((delta.Action,
                delta.NewStartingIndex, delta.NewItems?.OfType<FileTreeNode>().Select(PathKey).ToArray() ?? []));
            vm.VisibleFileTreeNodes.CollectionChanged += observe;
            try
            {
                foreach (var name in additions)
                    File.WriteAllText(Path.Combine(small.FullName, name), "export const added = true;\n");
                Require((refresh.IsFocused || refresh.Focus()) && window.InputHitTest(Center(refresh, window)) is Visual hit &&
                    (ReferenceEquals(hit, refresh) || refresh.IsVisualAncestorOf(hit)),
                    "the mounted toolbar refresh owns keyboard focus and the actual pointer hit");
                Click(window, refresh);
                WaitFor(() => FindRow(additionPaths[0]) is not null &&
                    vm.VisibleFileTreeNodes.Skip(insertAt).Take(additions.Length).Select(PathKey).SequenceEqual(additionPaths),
                    "one actual refresh exposes all 301 project-tree rows, including a genuinely mounted first row");
                Require(notices is [{ Action: NotifyCollectionChangedAction.Add }] &&
                    notices[0].Index == insertAt && notices[0].Paths.SequenceEqual(additionPaths) &&
                    vm.VisibleFileTreeNodes.Where(node => !additionPaths.Contains(PathKey(node)))
                        .SequenceEqual(untouched, ReferenceEqualityComparer.Instance),
                    "native additions semantic red: one contiguous range add preserves all original row identities, not a reset");
                Require(ReferenceEquals(FindRow("src")?.CommandParameter, parent) &&
                    ReferenceEquals(FindRow("src/lib")?.CommandParameter, retainedBranch) &&
                    ReferenceEquals(FindRow("src/lib/old.ts")?.CommandParameter, oldLeaf) &&
                    ReferenceEquals(FindRow("src/small")?.CommandParameter, selected) &&
                    parent.IsExpanded && retainedBranch.IsExpanded && selected.IsExpanded && selected.IsSelected &&
                    vm.VisibleFileTreeNodes.Count(node => node.IsSelected) == 1 && refresh.IsFocused &&
                    !vm.IsFileViewerVisible && vm.OpenFiles.Count == 0,
                    "the same expanded, selected folder and unchanged real mounted rows remain interactive after the range add");
            }
            finally { vm.VisibleFileTreeNodes.CollectionChanged -= observe; }

            // Keep the expanded branch under test selected for the mixed
            // fallback, while collapsing the large small-folder row list.
            Click(window, Row("src/small"));
            WaitFor(() => FindRow("src/small")?.CommandParameter is FileTreeNode { IsExpanded: false },
                "collapse the 301 virtualized children before exercising the independent mixed fallback");
            Click(window, Row("src/lib"));
            WaitFor(() => FindRow("src/lib")?.CommandParameter is FileTreeNode { IsExpanded: false },
                "the retained branch still responds to its ordinary click");
            Click(window, Row("src/lib"));
            WaitFor(() => FindRow("src/lib")?.CommandParameter is FileTreeNode { IsSelected: true, IsExpanded: true },
                "restore the original selected descendant branch before the mixed refresh");
            File.Delete(old);
            File.WriteAllText(replacement, "export const newValue = true;\n");
            File.WriteAllText(Path.Combine(repo, "root-added.ts"), "export {};\n");
            Click(window, refresh);
            Row("root-added.ts");
            // A root-only refresh already satisfies the previous witness on the
            // old build. This assertion is the precise native red boundary.
            WaitFor(() => FindRow("src/lib/new.ts") is not null,
                "refresh retains the loaded src/lib expansion and paints its new real file without a second click");
            Require(Row("src").CommandParameter is FileTreeNode { IsExpanded: true } &&
                Row("src/lib").CommandParameter is FileTreeNode { IsExpanded: true, IsSelected: true } &&
                FindRow("src/lib/old.ts") is null && vm.VisibleFileTreeNodes.All(node => node.FullPath != old) &&
                vm.VisibleFileTreeNodes.Count(node => node.IsSelected) == 1 &&
                !vm.IsFileViewerVisible && vm.OpenFiles.Count == 0 &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "refresh keeps the same selected folder and both expansions without a stale old file or navigation");
            Console.WriteLine("Native Files refresh: one batched insertion retains row identity; mixed fallback keeps expansion and selection.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
        static string PathKey(FileTreeNode node) => node.RelativePath.Replace('\\', '/');
    }
}
