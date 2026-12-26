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
    internal static void NativeFilesRefreshSiblingAdditions()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "files-sibling-additions", draft = "unaltered owned draft";
        const string peerProject = "files-sibling-additions-peer", peerDraft = "independent peer draft";
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout");
        var left = repo.CreateSubdirectory("a-small");
        var right = repo.CreateSubdirectory("b-small");
        var big = repo.CreateSubdirectory("z-mass");
        var peerRepo = fixture.Root.CreateSubdirectory("peer-checkout");
        File.WriteAllText(Path.Combine(peerRepo.FullName, "peer-only.txt"), "independent peer source");
        foreach (var folder in new[] { left, right })
        foreach (var file in new[] { "b.ts", "d.ts" })
            File.WriteAllText(Path.Combine(folder.FullName, file), "existing source");
        for (var i = 0; i < 1024; i++)
            File.WriteAllText(Path.Combine(big.FullName, $"f{i:D4}.ts"), "mass");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, repo.FullName);
        var thread = store.CreateThread(project, "Fixture", "Sibling insertions", Selection);
        store.WriteSetting("project.location:" + peerProject, peerRepo.FullName);
        var peer = store.CreateThread(peerProject, "Independent fixture", "Other Files owner", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        store.WriteComposerDraft(peer.ThreadId, peerDraft);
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
                "actual original owner draft and mounted tree are ready");
            Press(Row("z-mass"), "actual large unrelated folder disclosure");
            WaitFor(() => vm.VisibleFileTreeNodes.Count == 1027, "actual large branch exposes 1024 owned files");
            Press(Row("a-small"), "actual left loaded small folder");
            WaitFor(() => Find("a-small/b.ts") is not null && Find("a-small/d.ts") is not null, "actual left children mount");
            Press(Row("b-small"), "actual right loaded small folder");
            WaitFor(() => Find("b-small/b.ts") is not null && Find("b-small/d.ts") is not null, "actual right children mount");
            var selected = Node("b-small");
            var original = vm.VisibleFileTreeNodes.ToArray();
            var mass = Node("z-mass");
            var leftNode = Node("a-small");
            var refresh = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && ReferenceEquals(button.Command, vm.RefreshFileTreeCommand));
            var ownerField = typeof(MainWindowViewModel).GetField("_fileTreeReload", hidden)!;
            var owner = ownerField.GetValue(vm)!;
            var sequence = (LocalFileTreeReadSequence)owner.GetType().GetProperty("Sequence")!.GetValue(owner)!;
            Require(!sequence.IsPending && selected.IsSelected && selected.IsExpanded && mass.IsExpanded && leftNode.IsExpanded &&
                original.Length == 1031 && Durable() && ReferenceEquals(Node("b-small"), selected),
                "actual original two loaded siblings and large unrelated branch, exact native row references/draft");
            Console.WriteLine("native Files sibling additions preflight: actual loaded siblings and 1024 unrelated files, exact row references and owned draft");

            // Two noncontiguous runs in each originally sorted small directory.
            string[] added = ["a-small/a.ts", "a-small/c.ts", "b-small/a.ts", "b-small/c.ts"];
            foreach (var path in added) File.WriteAllText(Path.Combine(repo.FullName, path), "external added source");
            var notices = new List<(NotifyCollectionChangedAction Action, int Index, string[] Paths)>();
            NotifyCollectionChangedEventHandler capture = (_, delta) => notices.Add((delta.Action,
                delta.NewStartingIndex, delta.NewItems?.OfType<FileTreeNode>().Select(PathKey).ToArray() ?? []));
            vm.VisibleFileTreeNodes.CollectionChanged += capture;
            try
            {
                Require(refresh.Focus(), "real refresh toolbar owns keyboard focus before its physical click");
                Press(refresh, "actual Files refresh after noncontiguous sibling additions");
                WaitFor(() => !sequence.IsPending && added.All(path => Rows().Contains(path)), "actual completed multi-directory refresh publishes all four files");
                Require(notices.Count == 4 && notices.All(eventItem => eventItem.Action == NotifyCollectionChangedAction.Add &&
                    eventItem.Paths.Length == 1) &&
                    notices.SelectMany(eventItem => eventItem.Paths).SequenceEqual(added.Reverse()) &&
                    vm.VisibleFileTreeNodes.Where(node => !added.Contains(PathKey(node))).SequenceEqual(original, ReferenceEqualityComparer.Instance),
                    "native Files sibling additions red: refresh must preserve original objects with four disjoint native Add ranges, not reset");
                Require(Siblings("a-small").SequenceEqual(["a.ts", "b.ts", "c.ts", "d.ts"]) &&
                    Siblings("b-small").SequenceEqual(["a.ts", "b.ts", "c.ts", "d.ts"]) && Retained() && refresh.IsFocused && Durable(),
                    "actual sorted siblings, same mounted original selection and focus, untouched unrelated rows and draft");
            }
            finally { vm.VisibleFileTreeNodes.CollectionChanged -= capture; }

            // Another actual refresh has two new sibling runs. A synchronous
            // observer requests a second scan after the first Add notification:
            // the old batch must not publish its remaining stale offsets.
            var secondBaseline = vm.VisibleFileTreeNodes.ToArray();
            string[] next = ["a-small/e.ts", "b-small/e.ts"];
            foreach (var path in next) File.WriteAllText(Path.Combine(repo.FullName, path), "external subsequent source");
            bool requested = false, pendingDuringFirst = false;
            var pendingAtAdd = new List<bool>();
            notices.Clear();
            NotifyCollectionChangedEventHandler reenter = (_, delta) =>
            {
                capture(null, delta);
                if (delta.Action == NotifyCollectionChangedAction.Add) pendingAtAdd.Add(sequence.IsPending);
                if (requested || delta.Action != NotifyCollectionChangedAction.Add) return;
                requested = true;
                vm.RefreshFileTreeCommand.Execute(null);
                pendingDuringFirst = sequence.IsPending;
            };
            vm.VisibleFileTreeNodes.CollectionChanged += reenter;
            try
            {
                Press(refresh, "actual Files refresh with reentrant newer scan");
                WaitFor(() => requested && !sequence.IsPending && next.All(path => Rows().Contains(path)),
                    "the newer scan settles and exposes both real files");
                Require(pendingDuringFirst && pendingAtAdd.SequenceEqual([false, false]) &&
                    notices.Count == 2 && notices.All(item => item.Action == NotifyCollectionChangedAction.Add &&
                    item.Paths.Length == 1) && notices.SelectMany(item => item.Paths).SequenceEqual(next.Reverse()) &&
                    vm.VisibleFileTreeNodes.Where(node => !next.Contains(PathKey(node))).SequenceEqual(secondBaseline, ReferenceEqualityComparer.Instance),
                    "newer scan interrupts stale offset publication; exact rows arrive once without reset");
                Require(Retained() && Durable() && ReferenceEquals(ownerField.GetValue(vm), owner),
                    "reentrant refresh retains same current owner, selection, large branch and durable draft");
            }
            finally { vm.VisibleFileTreeNodes.CollectionChanged -= reenter; }
            // The Count property notification occurs BEFORE CollectionChanged.
            // A newer read from this earlier callback must still get exactly one
            // coherent first Add, then own the remaining file of the fresh scan.
            var propertyBaseline = vm.VisibleFileTreeNodes.ToArray();
            string[] propertyNext = ["a-small/f.ts", "b-small/f.ts"];
            foreach (var path in propertyNext) File.WriteAllText(Path.Combine(repo.FullName, path), "external property-callback source");
            var notifier = (INotifyPropertyChanged)vm.VisibleFileTreeNodes;
            bool propertyRequested = false, propertyPending = false;
            notices.Clear();
            pendingAtAdd.Clear();
            PropertyChangedEventHandler onCount = (_, change) =>
            {
                if (propertyRequested || change.PropertyName != "Count") return;
                propertyRequested = true;
                vm.RefreshFileTreeCommand.Execute(null);
                propertyPending = sequence.IsPending;
            };
            NotifyCollectionChangedEventHandler observeProperty = (_, delta) =>
            {
                capture(null, delta);
                if (delta.Action == NotifyCollectionChangedAction.Add) pendingAtAdd.Add(sequence.IsPending);
            };
            notifier.PropertyChanged += onCount;
            vm.VisibleFileTreeNodes.CollectionChanged += observeProperty;
            try
            {
                Press(refresh, "actual Files refresh with Count callback requesting newer scan");
                WaitFor(() => propertyRequested && !sequence.IsPending && propertyNext.All(path => Rows().Contains(path)),
                    "property-triggered newer scan publishes both real files");
                Require(propertyPending && pendingAtAdd.SequenceEqual([true, false]) &&
                    notices.Count == 2 && notices.All(item => item.Action == NotifyCollectionChangedAction.Add && item.Paths.Length == 1) &&
                    notices.SelectMany(item => item.Paths).SequenceEqual(propertyNext.Reverse()) &&
                    vm.VisibleFileTreeNodes.Where(node => !propertyNext.Contains(PathKey(node))).SequenceEqual(propertyBaseline, ReferenceEqualityComparer.Instance),
                    "Count callback receives coherent current Add then newer scan owns the other range, no stale duplicate or reset");
                Require(Retained() && Durable(), "property-triggered refresh preserves exact mounted owner and source");
            }
            finally
            {
                notifier.PropertyChanged -= onCount;
                vm.VisibleFileTreeNodes.CollectionChanged -= observeProperty;
            }

            // A native collapse request from Count must not reproject before
            // the pending Add notification. Replay after the range, stop the
            // remaining stale offsets, and settle the fresh hidden listing.
            var finalBaseline = vm.VisibleFileTreeNodes.ToArray();
            string[] collapseNext = ["a-small/g.ts", "b-small/g.ts"];
            foreach (var path in collapseNext) File.WriteAllText(Path.Combine(repo.FullName, path), "external collapsed source");
            bool collapseRequested = false, collapseDeferred = false;
            notices.Clear();
            PropertyChangedEventHandler collapseOnCount = (_, change) =>
            {
                if (collapseRequested || change.PropertyName != "Count") return;
                collapseRequested = true;
                vm.CollapseAllFileTreeFoldersCommand.Execute(null);
                collapseDeferred = selected.IsExpanded && mass.IsExpanded && leftNode.IsExpanded;
            };
            notifier.PropertyChanged += collapseOnCount;
            vm.VisibleFileTreeNodes.CollectionChanged += capture;
            try
            {
                Press(refresh, "actual Files refresh with native collapse requested in Count");
                WaitFor(() => collapseRequested && !sequence.IsPending && vm.VisibleFileTreeNodes.Count == 3 &&
                    !selected.IsExpanded && !leftNode.IsExpanded && !mass.IsExpanded, "deferred native collapse and fresh hidden listing settle");
                Require(collapseDeferred && notices.Count > 1 &&
                    notices[0].Action == NotifyCollectionChangedAction.Add && notices[0].Paths.SequenceEqual(["b-small/g.ts"]) &&
                    notices[1].Action == NotifyCollectionChangedAction.Reset &&
                    ReferenceEquals(Node("a-small"), leftNode) && ReferenceEquals(Node("b-small"), selected) &&
                    ReferenceEquals(Node("z-mass"), mass) && Durable(),
                    "deferred native collapse follows coherent first Add, never stale Add into replaced projection");
            }
            finally
            {
                notifier.PropertyChanged -= collapseOnCount;
                vm.VisibleFileTreeNodes.CollectionChanged -= capture;
            }
            Press(Row("z-mass"), "physically reopen retained unrelated folder");
            WaitFor(() => mass.IsExpanded, "retained unrelated expansion");
            Press(Row("a-small"), "physically reopen left sibling after fresh hidden scan");
            WaitFor(() => Find("a-small/g.ts") is not null, "actual left new hidden child mounts after fresh scan");
            Press(Row("b-small"), "physically reopen right sibling after fresh hidden scan");
            WaitFor(() => Find("b-small/g.ts") is not null, "actual right new hidden child mounts after fresh scan");
            Require(Retained() && Durable() && vm.VisibleFileTreeNodes.Where(node =>
                !collapseNext.Contains(PathKey(node))).SequenceEqual(finalBaseline, ReferenceEqualityComparer.Instance),
                "all unaffected loaded row identities survive collapse and fresh sibling publication");
            // A real conversation selection inside Count retires the current
            // project/visit before the original range Add was sent. The
            // deferred new-owner projection must not receive an old index
            // notification from the now-retired checkout.
            string[] retiredNext = ["a-small/h.ts", "b-small/h.ts"];
            foreach (var path in retiredNext) File.WriteAllText(Path.Combine(repo.FullName, path), "external retired-owner source");
            bool switched = false, retiredDuringCount = false;
            notices.Clear();
            var ownerEvents = new List<(string? Thread, NotifyCollectionChangedAction Action, string[] Paths)>();
            PropertyChangedEventHandler switchOnCount = (_, change) =>
            {
                if (switched || change.PropertyName != "Count") return;
                switched = true;
                vm.SelectThreadCommand.Execute(vm.Threads.Single(candidate => candidate.ThreadId == peer.ThreadId));
                retiredDuringCount = vm.ActiveThread?.ThreadId == peer.ThreadId &&
                    !ReferenceEquals(ownerField.GetValue(vm), owner);
            };
            NotifyCollectionChangedEventHandler observeSwitch = (_, delta) =>
                ownerEvents.Add((vm.ActiveThread?.ThreadId, delta.Action,
                    delta.NewItems?.OfType<FileTreeNode>().Select(PathKey).ToArray() ?? []));
            notifier.PropertyChanged += switchOnCount;
            vm.VisibleFileTreeNodes.CollectionChanged += observeSwitch;
            try
            {
                Press(refresh, "actual Files refresh with Count switching the real conversation");
                WaitFor(() => switched && vm.ActiveThread?.ThreadId == peer.ThreadId &&
                    vm.ComposerText == peerDraft && !ReferenceEquals(ownerField.GetValue(vm), owner) &&
                    Rows().SequenceEqual(["peer-only.txt"]) && Find("peer-only.txt") is not null &&
                    ownerField.GetValue(vm) is { } peerOwner &&
                    peerOwner.GetType().GetProperty("Sequence")!.GetValue(peerOwner) is LocalFileTreeReadSequence { IsPending: false },
                    "actual independent Files owner loads only its own peer source");
                Require(retiredDuringCount && ownerEvents.Any(item => item.Action == NotifyCollectionChangedAction.Reset) &&
                    !ownerEvents.Any(item => item.Action == NotifyCollectionChangedAction.Add &&
                        item.Paths.Any(path => path.StartsWith("a-small/", StringComparison.Ordinal) ||
                            path.StartsWith("b-small/", StringComparison.Ordinal) || path.StartsWith("z-mass/", StringComparison.Ordinal))) &&
                    vm.VisibleFileTreeNodes.All(node => node.FullPath.StartsWith(peerRepo.FullName + Path.DirectorySeparatorChar, StringComparison.Ordinal)) &&
                    observer.ReadComposerDraft(thread.ThreadId) == draft && observer.ReadComposerDraft(peer.ThreadId) == peerDraft &&
                    observer.GetThread(thread.ThreadId)!.Turns.Count == 0 && observer.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                    observer.ReadComposerQueue().Count == 0 && vm.OpenFiles.Count == 0 && !vm.IsFileViewerVisible,
                    "retired old checkout emits no stale indexed Add into the actual new owner's projection or drafts");
            }
            finally
            {
                notifier.PropertyChanged -= switchOnCount;
                vm.VisibleFileTreeNodes.CollectionChanged -= observeSwitch;
            }
            Console.WriteLine("native Files sibling additions accepted: actual disjoint sibling ranges preserve mounted selection, focus and 1024 unrelated rows; newer scan interrupts stale batch without duplicates");
            bool Retained() => ReferenceEquals(Node("a-small"), leftNode) && ReferenceEquals(Node("b-small"), selected) &&
                ReferenceEquals(Node("z-mass"), mass) && selected.IsSelected && selected.IsExpanded && mass.IsExpanded &&
                vm.VisibleFileTreeNodes.Count(node => node.IsSelected) == 1;
            bool Durable() => vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                observer.ReadComposerQueue().Count == 0 && vm.OpenFiles.Count == 0 && !vm.IsFileViewerVisible &&
                File.ReadAllText(Path.Combine(left.FullName, "b.ts")) == "existing source" &&
                File.ReadAllText(Path.Combine(right.FullName, "d.ts")) == "existing source";
            string[] Rows() => vm.VisibleFileTreeNodes.Select(PathKey).ToArray();
            string[] Siblings(string folder) => vm.VisibleFileTreeNodes.Where(node =>
                PathKey(node).StartsWith(folder + "/", StringComparison.Ordinal)).Select(node => node.Name).ToArray();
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
                window.MouseMove(point);
                Pump(35);
                Require(Center(button, window) == point && window.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)), reason);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump(120);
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
