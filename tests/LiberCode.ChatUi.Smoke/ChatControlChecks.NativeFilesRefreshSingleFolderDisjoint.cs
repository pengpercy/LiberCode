using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesRefreshSingleFolderDisjoint()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "files-single-folder-disjoint", draft = "independent original draft";
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout");
        var small = repo.CreateSubdirectory("a-small");
        var big = repo.CreateSubdirectory("z-mass");
        foreach (var file in new[] { "b.ts", "d.ts" })
            File.WriteAllText(Path.Combine(small.FullName, file), "existing source");
        for (var i = 0; i < 1024; i++)
            File.WriteAllText(Path.Combine(big.FullName, $"f{i:D4}.ts"), "unrelated source");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, repo.FullName);
        var thread = store.CreateThread(project, "Fixture", "Single folder disjoint additions", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(fixture.Root.FullName, "fixture.db"));
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1360, Height = 900, DataContext = vm };
        try
        {
            window.Show(); window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            WaitFor(() => vm.ComposerText == draft && window.IsActive && Find("z-mass") is not null,
                "actual local owner draft and mounted tree are ready");
            Press(Row("z-mass"), "actual large unrelated folder disclosure");
            WaitFor(() => vm.VisibleFileTreeNodes.Count == 1026, "actual unrelated folder exposes 1024 existing files");
            Press(Row("a-small"), "actual small loaded folder disclosure");
            WaitFor(() => Find("a-small/b.ts") is not null && Find("a-small/d.ts") is not null,
                "actual small folder children mount");
            var selected = Node("a-small");
            var mass = Node("z-mass");
            var original = vm.VisibleFileTreeNodes.ToArray();
            var refresh = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && ReferenceEquals(button.Command, vm.RefreshFileTreeCommand));
            var ownerField = typeof(MainWindowViewModel).GetField("_fileTreeReload", hidden)!;
            var owner = ownerField.GetValue(vm)!;
            var sequence = (LocalFileTreeReadSequence)owner.GetType().GetProperty("Sequence")!.GetValue(owner)!;
            Require(!sequence.IsPending && selected.IsSelected && selected.IsExpanded && mass.IsExpanded &&
                original.Length == 1028 && original[0] == selected && PathKey(original[1]) == "a-small/b.ts" &&
                PathKey(original[2]) == "a-small/d.ts" && original[3] == mass && Durable(),
                "actual single changed loaded folder and 1024 unrelated files preserve exact original row witness");
            Console.WriteLine("native Files single-folder disjoint preflight: actual mounted small folder and 1024 unrelated files, exact original rows and draft");

            string[] added = ["a-small/a.ts", "a-small/c.ts"];
            foreach (var path in added) File.WriteAllText(Path.Combine(repo.FullName, path), "external new source");
            var notices = new List<(NotifyCollectionChangedAction Action, int Index, string[] Paths)>();
            NotifyCollectionChangedEventHandler capture = (_, change) => notices.Add((change.Action,
                change.NewStartingIndex, change.NewItems?.OfType<FileTreeNode>().Select(PathKey).ToArray() ?? []));
            vm.VisibleFileTreeNodes.CollectionChanged += capture;
            try
            {
                Require(refresh.Focus(), "actual refresh toolbar owns keyboard focus");
                Press(refresh, "actual Files refresh after two disjoint additions to one folder");
                WaitFor(() => !sequence.IsPending && added.All(path => Rows().Contains(path)),
                    "actual completed single-folder refresh publishes both new files");
                Require(notices.Count == 2 && notices.All(item => item.Action == NotifyCollectionChangedAction.Add &&
                    item.Paths.Length == 1) && notices.Select(item => item.Index).SequenceEqual([2, 1]) &&
                    notices.SelectMany(item => item.Paths).SequenceEqual(added.Reverse()) &&
                    vm.VisibleFileTreeNodes.Where(node => !added.Contains(PathKey(node))).SequenceEqual(original, ReferenceEqualityComparer.Instance),
                    "native Files single-folder disjoint red: preserve original objects with two original-offset Add ranges, not reset");
                Require(Rows().Take(6).SequenceEqual(["a-small", "a-small/a.ts", "a-small/b.ts", "a-small/c.ts", "a-small/d.ts", "z-mass"]) &&
                    Retained() && refresh.IsFocused && Durable(),
                    "actual sorted small rows and selection/focus preserve 1024 unrelated rows and draft");
            }
            finally { vm.VisibleFileTreeNodes.CollectionChanged -= capture; }

            // Count arrives before Add. Request a newer scan from that exact
            // native notification while a second same-parent disjoint run is
            // still pending; both actual files must arrive once, not stale.
            var retained = vm.VisibleFileTreeNodes.ToArray();
            string[] next = ["a-small/aa.ts", "a-small/e.ts"];
            foreach (var path in next) File.WriteAllText(Path.Combine(repo.FullName, path), "external next source");
            var notifier = (INotifyPropertyChanged)vm.VisibleFileTreeNodes;
            bool requested = false, pending = false;
            var pendingAtAdd = new List<bool>();
            notices.Clear();
            PropertyChangedEventHandler onCount = (_, change) =>
            {
                if (requested || change.PropertyName != "Count") return;
                requested = true;
                vm.RefreshFileTreeCommand.Execute(null);
                pending = sequence.IsPending;
            };
            NotifyCollectionChangedEventHandler observe = (_, change) =>
            {
                capture(null, change);
                if (change.Action == NotifyCollectionChangedAction.Add) pendingAtAdd.Add(sequence.IsPending);
            };
            notifier.PropertyChanged += onCount;
            vm.VisibleFileTreeNodes.CollectionChanged += observe;
            try
            {
                Press(refresh, "actual Files single-folder disjoint refresh with newer Count-triggered scan");
                WaitFor(() => requested && !sequence.IsPending && next.All(path => Rows().Contains(path)),
                    "the newer actual scan publishes remaining same-folder source");
                Require(pending && pendingAtAdd.SequenceEqual([true, false]) &&
                    notices.Count == 2 && notices.All(item => item.Action == NotifyCollectionChangedAction.Add &&
                        item.Paths.Length == 1) && notices.Select(item => item.Index).SequenceEqual([5, 2]) &&
                    notices.SelectMany(item => item.Paths).SequenceEqual(next.Reverse()) &&
                    vm.VisibleFileTreeNodes.Where(node => !next.Contains(PathKey(node))).SequenceEqual(retained, ReferenceEqualityComparer.Instance) &&
                    Retained() && Durable() && ReferenceEquals(ownerField.GetValue(vm), owner),
                    "same-parent Count callback receives coherent first Add then fresh scan owns the other range with no reset or duplicates");
            }
            finally
            {
                notifier.PropertyChanged -= onCount;
                vm.VisibleFileTreeNodes.CollectionChanged -= observe;
            }
            Console.WriteLine("native Files single-folder disjoint accepted: two original-offset Add ranges and same-parent Count reentry preserve selection, focus, unrelated rows and draft");

            bool Retained() => ReferenceEquals(Node("a-small"), selected) && ReferenceEquals(Node("z-mass"), mass) &&
                selected.IsSelected && selected.IsExpanded && mass.IsExpanded &&
                vm.VisibleFileTreeNodes.Count(node => node.IsSelected) == 1;
            bool Durable() => vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                observer.ReadComposerQueue().Count == 0 && vm.OpenFiles.Count == 0 && !vm.IsFileViewerVisible &&
                File.ReadAllText(Path.Combine(small.FullName, "b.ts")) == "existing source" &&
                File.ReadAllText(Path.Combine(small.FullName, "d.ts")) == "existing source" &&
                File.ReadAllText(Path.Combine(big.FullName, "f1023.ts")) == "unrelated source";
            string[] Rows() => vm.VisibleFileTreeNodes.Select(PathKey).ToArray();
            Button? Find(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Bounds.Height > 0 && button.Classes.Contains("file-tree-row") &&
                button.CommandParameter is FileTreeNode row && PathKey(row) == path);
            Button Row(string path)
            {
                WaitFor(() => Find(path) is not null, "actual Files row mounted: " + path);
                return Find(path)!;
            }
            FileTreeNode Node(string path) => (FileTreeNode)Row(path).CommandParameter!;
            void Press(Button button, string reason)
            {
                var point = Center(button, window);
                window.MouseMove(point); Pump(35);
                Require(Center(button, window) == point && window.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)), reason);
                window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(120);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
        static string PathKey(FileTreeNode row) => row.RelativePath.Replace(Path.DirectorySeparatorChar, '/');
    }
}
