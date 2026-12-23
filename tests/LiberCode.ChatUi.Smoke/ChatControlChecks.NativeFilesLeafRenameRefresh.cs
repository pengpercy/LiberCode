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
    // Independent native Files refresh bug: a single ordinary same-parent
    // leaf rename should not remount every unrelated loaded item.
    internal static void NativeFilesLeafRenameRefresh()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "files-leaf-rename-refresh";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("plain-files");
        var src = root.CreateSubdirectory("src");
        var changing = src.CreateSubdirectory("changing");
        var keep = src.CreateSubdirectory("keep");
        var closed = src.CreateSubdirectory("unopened");
        var old = Path.Combine(changing.FullName, "middle-old.ts");
        var replacement = Path.Combine(changing.FullName, "middle-new.ts");
        File.WriteAllText(Path.Combine(changing.FullName, "a.ts"), "first sibling\n");
        File.WriteAllText(old, "renamed original bytes\n");
        File.WriteAllText(Path.Combine(changing.FullName, "z.ts"), "last sibling\n");
        var preserved = Path.Combine(keep.FullName, "live.ts");
        File.WriteAllText(preserved, "unchanged contents\n");
        File.WriteAllText(Path.Combine(closed.FullName, "hidden.ts"), "unopened subtree\n");
        Require(!Directory.Exists(Path.Combine(root.FullName, ".git")), "the fixture uses ordinary local Files, not repository decoration or remote data");

        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root.FullName);
        var thread = store.CreateThread(project, "Fixture", "Files leaf rename", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1360, Height = 900, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            Button? Find(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(row =>
                row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.Classes.Contains("file-tree-row") &&
                row.CommandParameter is FileTreeNode node && PathKey(node) == path);
            Button Row(string path)
            {
                WaitFor(() => Find(path) is not null, "mounted native Files row " + path);
                return Find(path)!;
            }
            void Press(Button button)
            {
                Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    window.InputHitTest(Center(button, window)) is Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "the native button owns the physical pointer hit");
                Click(window, button);
            }

            Press(Row("src"));
            Press(Row("src/changing"));
            Row("src/changing/middle-old.ts");
            Press(Row("src/keep"));
            Row("src/keep/live.ts");
            var selected = (FileTreeNode)Row("src/keep").CommandParameter!;
            var hiddenFolder = (FileTreeNode)Row("src/unopened").CommandParameter!;
            var parent = (FileTreeNode)Row("src/changing").CommandParameter!;
            var oldNode = (FileTreeNode)Row("src/changing/middle-old.ts").CommandParameter!;
            var before = vm.VisibleFileTreeNodes.ToArray();
            var index = Array.IndexOf(before, oldNode);
            var childrenLoaded = typeof(FileTreeNode).GetField("ChildrenLoaded", hidden)!;
            Require(index > 0 && selected.IsSelected && selected.IsExpanded && parent.IsExpanded &&
                !hiddenFolder.IsExpanded && childrenLoaded.GetValue(hiddenFolder) is false &&
                Find("src/unopened/hidden.ts") is null && Find("src/changing/middle-new.ts") is null &&
                Row("src/keep").Focus(), "actual expanded selected sibling and closed subtree own the original mounted state");

            var ownerField = typeof(MainWindowViewModel).GetField("_fileTreeReload", hidden)!;
            var owner = ownerField.GetValue(vm)!;
            var sequence = (LocalFileTreeReadSequence)owner.GetType().GetProperty("Sequence")!.GetValue(owner)!;
            var requested = typeof(LocalFileTreeReadSequence).GetField("_requested", hidden)!;
            WaitFor(() => !sequence.IsPending, "the original owned scan is complete");
            var previous = (long)requested.GetValue(sequence)!;
            var refresh = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                ReferenceEquals(button.Command, vm.RefreshFileTreeCommand));
            var changes = new List<NotifyCollectionChangedEventArgs>();
            NotifyCollectionChangedEventHandler observe = (_, args) => changes.Add(args);
            vm.VisibleFileTreeNodes.CollectionChanged += observe;
            try
            {
                File.Move(old, replacement);
                Require(!File.Exists(old) && File.ReadAllText(replacement) == "renamed original bytes\n" &&
                    Find("src/changing/middle-old.ts") is not null && Find("src/changing/middle-new.ts") is null,
                    "real same-parent file rename has changed disk but has not yet changed the cached mounted rows");
                Require(refresh.Focus(), "the physical refresh toolbar takes focus before publication");
                Press(refresh);
                WaitFor(() => ReferenceEquals(owner, ownerField.GetValue(vm)) &&
                    (long)requested.GetValue(sequence)! > previous && !sequence.IsPending &&
                    Find("src/changing/middle-new.ts") is not null && Find("src/changing/middle-old.ts") is null &&
                    vm.VisibleFileTreeNodes.Count == before.Length,
                    "real owned refresh completed and shows only the replacement filename");
                var newNode = (FileTreeNode)Row("src/changing/middle-new.ts").CommandParameter!;
                var after = vm.VisibleFileTreeNodes.ToArray();
                Require(Array.IndexOf(after, newNode) == index && !after.Contains(oldNode) &&
                    File.ReadAllText(replacement) == "renamed original bytes\n" && !File.Exists(old) &&
                    File.ReadAllText(preserved) == "unchanged contents\n",
                    "actual rename is loaded at the original lexical slot, no untouched file changed");
                Console.WriteLine("native Files leaf rename preflight: actual owned physical refresh displays renamed local leaf at same slot, untouched files unchanged");
                if (changes.Any(change => change.Action == NotifyCollectionChangedAction.Reset) &&
                    !ReferenceEquals(Row("src/keep").CommandParameter, selected))
                    Console.WriteLine("native Files leaf rename old outcome: full visible Reset replaces the unchanged selected sibling despite a single ordinary leaf rename");

                Require(changes is [var change] && change.Action == NotifyCollectionChangedAction.Replace &&
                    change.OldStartingIndex == index && change.NewStartingIndex == index &&
                    change.OldItems?.Count == 1 && ReferenceEquals(change.OldItems[0], oldNode) &&
                    change.NewItems?.Count == 1 && ReferenceEquals(change.NewItems[0], newNode) &&
                    before.Where(node => !ReferenceEquals(node, oldNode)).SequenceEqual(
                        after.Where(node => !ReferenceEquals(node, newNode)), ReferenceEqualityComparer.Instance),
                    "native Files leaf rename red: replace exactly one leaf without rebuilding untouched mounted row identities");
                Require(ReferenceEquals(Row("src/keep").CommandParameter, selected) && selected.IsSelected &&
                    selected.IsExpanded && parent.IsExpanded && vm.VisibleFileTreeNodes.Count(node => node.IsSelected) == 1 &&
                    ReferenceEquals(Row("src/unopened").CommandParameter, hiddenFolder) &&
                    !hiddenFolder.IsExpanded && childrenLoaded.GetValue(hiddenFolder) is false &&
                    refresh.IsFocused && Row("src/keep").Focus() && Find("src/unopened/hidden.ts") is null,
                    "selected sibling remains expanded and interactive, toolbar focus retained, hidden folder stays unloaded");
                Require(!vm.IsFileViewerVisible && vm.OpenFiles.Count == 0 && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "refresh neither opens files nor creates a conversation turn");
                Console.WriteLine("native Files leaf rename accepted: exact one physical leaf replacement, unchanged row identity/selection/expansion/focus, lazy scope intact");
            }
            finally { vm.VisibleFileTreeNodes.CollectionChanged -= observe; }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static string PathKey(FileTreeNode node) => node.RelativePath.Replace('\\', '/');
    }
}
