using System.Collections.Specialized;
using System.ComponentModel;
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
    internal static void NativeFilesRefreshMultiRemoval()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "files-multi-removal";
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout").FullName;
        var src = Directory.CreateDirectory(Path.Combine(repo, "src"));
        var removed = src.CreateSubdirectory("a");
        removed.CreateSubdirectory("b");
        File.WriteAllText(Path.Combine(removed.FullName, "c.ts"), "const removed = true;\n");
        var sibling = src.CreateSubdirectory("ab");
        File.WriteAllText(Path.Combine(sibling.FullName, "d.ts"), "const second = true;\n");
        var leafToRemove = Path.Combine(src.FullName, "a.ts");
        File.WriteAllText(leafToRemove, "const third = true;\n");
        var prefixKeep = src.CreateSubdirectory("abacus");
        var prefixNested = Path.Combine(prefixKeep.FullName, "live.ts");
        File.WriteAllText(prefixNested, "const nestedPrefix = true;\n");
        var kept = src.CreateSubdirectory("keep");
        var keptFile = Path.Combine(kept.FullName, "live.ts");
        File.WriteAllText(keptFile, "const untouched = true;\n");
        var keptPrefixFile = Path.Combine(src.FullName, "a.ts.bak");
        File.WriteAllText(keptPrefixFile, "const prefix = true;\n");
        var laterOne = Path.Combine(src.FullName, "z-one.ts");
        var laterTwo = Path.Combine(src.FullName, "z-two.ts");
        var laterNew = Path.Combine(src.FullName, "z-new.ts");
        File.WriteAllText(laterOne, "one\n");
        File.WriteAllText(laterTwo, "two\n");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, repo);
        var thread = store.CreateThread(project, "Fixture", "Files multi removal", Selection);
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
                "first disposable removed subtree is fully mounted");
            Click(window, Row("src/ab"));
            Require(Row("src/ab/d.ts") is not null &&
                Row("src/ab").CommandParameter is FileTreeNode { IsExpanded: true },
                "second same-prefix removed subtree is separately mounted");
            Click(window, Row("src/abacus"));
            Require(Row("src/abacus/live.ts") is not null &&
                Row("src/abacus").CommandParameter is FileTreeNode { IsExpanded: true },
                "unrelated shared-prefix folder is expanded and its child is mounted");
            Click(window, Row("src/keep"));
            var unaffectedButton = Row("src/keep");
            var parent = (FileTreeNode)Row("src").CommandParameter!;
            var unaffected = (FileTreeNode)unaffectedButton.CommandParameter!;
            var leaf = (FileTreeNode)Row("src/keep/live.ts").CommandParameter!;
            var prefixSibling = (FileTreeNode)Row("src/abacus").CommandParameter!;
            var prefixLeaf = (FileTreeNode)Row("src/a.ts.bak").CommandParameter!;
            var prefixChild = (FileTreeNode)Row("src/abacus/live.ts").CommandParameter!;
            Require(parent.IsExpanded && prefixSibling.IsExpanded &&
                unaffected.IsExpanded && unaffected.IsSelected && unaffectedButton.Focus(),
                "surviving selected and expanded branch has input focus before toolbar action");
            var original = vm.VisibleFileTreeNodes.ToArray();
            var expected = new[] {
                (Index: vm.VisibleFileTreeNodes.IndexOf((FileTreeNode)Row("src/a").CommandParameter!),
                    Paths: new[] { "src/a", "src/a/b", "src/a/c.ts" }),
                (Index: vm.VisibleFileTreeNodes.IndexOf((FileTreeNode)Row("src/ab").CommandParameter!),
                    Paths: new[] { "src/ab", "src/ab/d.ts" }),
                (Index: vm.VisibleFileTreeNodes.IndexOf((FileTreeNode)Row("src/a.ts").CommandParameter!),
                    Paths: new[] { "src/a.ts" }),
            }.OrderByDescending(item => item.Index).ToArray();
            var retired = expected.SelectMany(item => item.Paths).ToHashSet(StringComparer.Ordinal);
            var ownerField = typeof(MainWindowViewModel).GetField("_fileTreeReload", hidden)!;
            var owner = ownerField.GetValue(vm)!;
            var sequence = (LocalFileTreeReadSequence)owner.GetType().GetProperty("Sequence")!.GetValue(owner)!;
            Require(!sequence.IsPending, "actual loaded sibling owner is idle before refresh");
            var pendingAtRemove = new List<bool>();
            var changes = new List<(NotifyCollectionChangedAction Action, int Index, string[] Paths)>();
            NotifyCollectionChangedEventHandler Observe = (_, e) =>
            {
                changes.Add((e.Action, e.OldStartingIndex, e.OldItems?.OfType<FileTreeNode>().Select(PathKey).ToArray() ?? []));
                if (e.Action == NotifyCollectionChangedAction.Remove) pendingAtRemove.Add(sequence.IsPending);
            };
            vm.VisibleFileTreeNodes.CollectionChanged += Observe;
            try
            {
                // Only these three disposable paths; no product delete or new authority.
                Directory.Delete(removed.FullName, recursive: true);
                Directory.Delete(sibling.FullName, recursive: true);
                File.Delete(leafToRemove);
                var refresh = panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    b.IsEffectivelyEnabled && ReferenceEquals(b.Command, vm.RefreshFileTreeCommand));
                Require(refresh.Focus(), "actual refresh toolbar button takes focus");
                Click(window, refresh);
                WaitFor(() => !sequence.IsPending && retired.All(path => FindRow(path) is null) &&
                    !vm.VisibleFileTreeNodes.Any(node => retired.Contains(PathKey(node))) &&
                    FindRow("src/abacus") is not null && FindRow("src/abacus/live.ts") is not null &&
                    FindRow("src/a.ts.bak") is not null,
                    "actual Files refresh removed only the three separately mounted paths");
                Console.WriteLine("Native multi removal preflight: real expanded prefix siblings and leaf disappeared, both exact-name prefix survivors still mounted.");
                var exactRanges = changes.Count == expected.Length && changes.Zip(expected).All(pair =>
                    pair.First.Action == NotifyCollectionChangedAction.Remove &&
                    pair.First.Index == pair.Second.Index && pair.First.Paths.SequenceEqual(pair.Second.Paths)) &&
                    vm.VisibleFileTreeNodes.SequenceEqual(original.Where(node => !retired.Contains(PathKey(node))),
                        ReferenceEqualityComparer.Instance) &&
                    ReferenceEquals(FindRow("src")?.CommandParameter, parent) &&
                    ReferenceEquals(FindRow("src/abacus")?.CommandParameter, prefixSibling) &&
                    ReferenceEquals(FindRow("src/a.ts.bak")?.CommandParameter, prefixLeaf) &&
                    ReferenceEquals(FindRow("src/abacus/live.ts")?.CommandParameter, prefixChild) &&
                    ReferenceEquals(FindRow("src/keep")?.CommandParameter, unaffected) &&
                    ReferenceEquals(FindRow("src/keep/live.ts")?.CommandParameter, leaf);
                if (!exactRanges) Console.WriteLine("Native multi removal OLD red: actual refresh must publish three exact recursive/leaf ranges without resetting surviving rows.");
                Require(exactRanges, "Native multi removal OLD red: actual refresh must publish three exact recursive/leaf ranges without resetting surviving rows.");
                Require(ReferenceEquals(ownerField.GetValue(vm), owner) && pendingAtRemove.SequenceEqual([false, false, false]) &&
                    parent.IsExpanded && prefixSibling.IsExpanded &&
                    unaffected.IsExpanded && unaffected.IsSelected && refresh.IsFocused &&
                    FindRow("src/keep")!.Focus(), "surviving expanded selected folder and refresh focus remain interactive");
                Require(Directory.Exists(prefixKeep.FullName) &&
                    File.ReadAllText(keptFile) == "const untouched = true;\n" &&
                    File.ReadAllText(keptPrefixFile) == "const prefix = true;\n" &&
                    File.ReadAllText(prefixNested) == "const nestedPrefix = true;\n" &&
                    !vm.IsFileViewerVisible && vm.OpenFiles.Count == 0 &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "refresh preserves surviving bytes, route and durable turns");
            }
            finally { vm.VisibleFileTreeNodes.CollectionChanged -= Observe; }
            // A new owned scan admitted synchronously during the first
            // Count callback must retire later offsets of the old snapshot.
            var firstLater = (FileTreeNode)Row("src/z-two.ts").CommandParameter!;
            var firstLaterIndex = vm.VisibleFileTreeNodes.IndexOf(firstLater);
            changes.Clear();
            pendingAtRemove.Clear();
            var requested = false;
            var pendingDuringCount = false;
            var observed = (INotifyPropertyChanged)vm.VisibleFileTreeNodes;
            PropertyChangedEventHandler NewerScan = (_, e) =>
            {
                if (requested || e.PropertyName != nameof(vm.VisibleFileTreeNodes.Count) ||
                    vm.VisibleFileTreeNodes.Contains(firstLater)) return;
                requested = true;
                File.WriteAllText(laterNew, "new\n");
                vm.RefreshFileTreeCommand.Execute(null);
                pendingDuringCount = sequence.IsPending;
            };
            observed.PropertyChanged += NewerScan;
            vm.VisibleFileTreeNodes.CollectionChanged += Observe;
            try
            {
                File.Delete(laterOne);
                File.Delete(laterTwo);
                var refresh = panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    b.IsEffectivelyEnabled && ReferenceEquals(b.Command, vm.RefreshFileTreeCommand));
                Click(window, refresh);
                WaitFor(() => requested && !sequence.IsPending && FindRow("src/z-new.ts") is not null &&
                    FindRow("src/z-one.ts") is null && FindRow("src/z-two.ts") is null,
                    "actual newer same-owner scan published fresh mixed listing");
                Require(pendingDuringCount && pendingAtRemove.SequenceEqual([true]) &&
                    ReferenceEquals(ownerField.GetValue(vm), owner) && !sequence.IsPending &&
                    changes.Count > 1 && changes[0].Action == NotifyCollectionChangedAction.Remove &&
                    changes[0].Index == firstLaterIndex && changes[0].Paths.SequenceEqual(["src/z-two.ts"]) &&
                    !changes.Skip(1).Any(change => change.Action == NotifyCollectionChangedAction.Remove &&
                        change.Paths.Contains("src/z-one.ts")),
                    "Native multi removal interrupted: newer scan must retire remaining original offsets.");
                Require(File.ReadAllText(laterNew) == "new\n" &&
                    File.ReadAllText(keptFile) == "const untouched = true;\n" &&
                    File.ReadAllText(prefixNested) == "const nestedPrefix = true;\n" &&
                    FindRow("src/abacus")?.CommandParameter is FileTreeNode { IsExpanded: true } &&
                    FindRow("src/abacus/live.ts") is not null &&
                    FindRow("src/keep")?.CommandParameter is FileTreeNode { IsExpanded: true, IsSelected: true } &&
                    vm.OpenFiles.Count == 0 && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "interrupted refresh leaves files and durable thread state untouched");
            }
            finally
            {
                observed.PropertyChanged -= NewerScan;
                vm.VisibleFileTreeNodes.CollectionChanged -= Observe;
            }
            Console.WriteLine("Native multi removal interruption: exact first range delivered before fresh mixed listing, stale remaining removal not emitted.");
            Console.WriteLine("Native Files multi removal accepted: three descending exact ranges, surviving prefix rows, selection and focus retained.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
        static string PathKey(FileTreeNode node) => node.RelativePath.Replace('\\', '/');
    }
}
