using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesPendingRefresh()
    {
        // Frozen useDirectoryEntries.browser.test.tsx:153 exercises pending
        // directory demand through repeated refreshes. Native retains its
        // stricter two-worker capacity and existing ordinary local path guard.
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout");
        var otherRepo = fixture.Root.CreateSubdirectory("other-checkout");
        File.WriteAllText(Path.Combine(otherRepo.FullName, "peer.txt"), "independent owner");
        foreach (var folder in new[] { "first", "second", "third" })
        {
            var dir = repo.CreateSubdirectory(folder);
            File.WriteAllText(Path.Combine(dir.FullName, "child.txt"), folder);
        }
        var beforeMarker = Path.Combine(repo.FullName, "before.txt");
        var afterMarker = Path.Combine(repo.FullName, "after.txt");
        var extraMarker = Path.Combine(repo.FullName, "extra.txt");
        var abaMarker = Path.Combine(repo.FullName, "fresh-after-query.txt");
        var contentMarker = Path.Combine(repo.FullName, "fresh-after-contents.txt");
        var mountMarker = Path.Combine(repo.FullName, "fresh-after-mount.txt");
        File.WriteAllText(beforeMarker, "initial listing");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        const string project = "files-pending-refresh";
        const string peerProject = "files-pending-refresh-peer";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, repo.FullName);
        store.WriteSetting("project.location:" + peerProject, otherRepo.FullName);
        var thread = store.CreateThread(project, "Fixture", "Files pending refresh", Selection);
        var peer = store.CreateThread(peerProject, "Fixture", "Independent Files owner", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);

        // Hold only the actual production folder worker permits, as in the
        // native loading regression. No fake directory contents or completion.
        var slots = typeof(MainWindowViewModel).GetField("FileTreeDirectoryReadSlots",
            BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null) as SemaphoreSlim
            ?? throw new InvalidOperationException("missing production folder slots");
        var held = 0;
        var window = new MainWindow { Width = 1360, Height = 900, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            Button? FindRow(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Bounds.Height > 0 && button.Classes.Contains("file-tree-row") &&
                button.CommandParameter is FileTreeNode row && Key(row) == path);
            Button Row(string path)
            {
                WaitFor(() => FindRow(path) is not null, "native Files mounts " + path);
                return FindRow(path)!;
            }
            FileTreeNode Node(string path) => (FileTreeNode)Row(path).CommandParameter!;
            bool HasPath(string path) => vm.VisibleFileTreeNodes.Any(node => Key(node) == path);
            bool Pending(string path) => FindRow(path) is { } button &&
                button.CommandParameter is FileTreeNode { IsExpanded: true, IsDirectoryLoading: true } &&
                button.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.IsEffectivelyVisible && label.Bounds.Height > 0 && label.Name == "FileTreeDirectoryLoading" &&
                    (label.Text == "Loading folder…" || label.Text == "正在加载文件夹…"));
            Button Refresh() => panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                ReferenceEquals(button.Command, vm.RefreshFileTreeCommand));
            void ClickMounted(Button button, string description)
            {
                var hit = window.InputHitTest(Center(button, window)) as Avalonia.Visual;
                Require(hit is not null && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "actual pointer is on " + description);
                Click(window, button);
            }
            Row("before.txt");
            ReserveSlots();
            ClickMounted(Row("first"), "first local folder");
            ClickMounted(Row("second"), "second local folder");
            WaitFor(() => Pending("first") && Pending("second"), "two real disclosed folders are queued");
            Require(Node("second").IsSelected && !HasPath("first/child.txt") && !HasPath("second/child.txt") &&
                File.ReadAllText(Path.Combine(repo.FullName, "first", "child.txt")) == "first" &&
                File.ReadAllText(Path.Combine(repo.FullName, "second", "child.txt")) == "second",
                "both pending rows refer to real exact directories and the latest physical selection");
            Console.WriteLine("native Files pending refresh preflight: two actual owned disclosures wait on the two production folder slots.");
            File.Delete(beforeMarker);
            File.WriteAllText(afterMarker, "new listing");
            ClickMounted(Refresh(), "first native Files Refresh");
            ClickMounted(Refresh(), "repeated native Files Refresh");
            WaitFor(() => HasPath("after.txt") && !HasPath("before.txt"),
                "a genuine fresh root listing replaces the old marker while workers remain held");
            Row("after.txt");
            if (!Pending("first") || !Pending("second"))
            {
                Require(vm.ActiveThread?.ThreadId == thread.ThreadId && !HasPath("first/child.txt") &&
                    !HasPath("second/child.txt") && !Node("first").IsDirectoryLoading && !Node("second").IsDirectoryLoading,
                    "old fresh listing really abandons both pending folder reads without loading either child");
                Console.WriteLine("native Files pending refresh red: accepted same-owner root refresh abandoned actual pending disclosures.");
            }
            Require(Pending("first") && Pending("second") && Node("second").IsSelected &&
                !HasPath("first/child.txt") && !HasPath("second/child.txt"),
                "a current same-owner root refresh must preserve both outstanding disclosures and selection");
            ClickMounted(Row("first"), "collapse the first pending folder");
            WaitFor(() => !Node("first").IsExpanded && !Pending("first") && Pending("second"),
                "physical collapse cancels only its own renewed desired read");
            ReleaseSlots();
            Row("second/child.txt");
            WaitFor(() => !Pending("second"), "the remaining folder gets its actual real child");
            Require(Node("second").IsExpanded && !Node("first").IsExpanded && !HasPath("first/child.txt") &&
                vm.VisibleFileTreeNodes.Count(node => Key(node) == "second/child.txt") == 1,
                "no cancelled/repeated result reopens a folder or duplicates a child");

            // A later addition-only refresh may use the in-place delta path;
            // it must retain pending intent as well as a full rebuild.
            ReserveSlots();
            ClickMounted(Row("first"), "fresh disclosure of first");
            ClickMounted(Row("third"), "third folder");
            WaitFor(() => Pending("first") && Pending("third"), "two new owned queued disclosures");
            File.WriteAllText(extraMarker, "later listing");
            ClickMounted(Refresh(), "addition-only native Files Refresh");
            WaitFor(() => HasPath("extra.txt"), "new marker confirms the addition-only refresh actually publishes");
            Require(Pending("first") && Pending("third") && Node("third").IsSelected &&
                HasPath("second/child.txt") && !HasPath("first/child.txt") && !HasPath("third/child.txt"),
                "pending expansion survives another current listing and an unrelated loaded directory stays available");

            // A synchronous loading-property callback can leave the tree for
            // filename search and immediately return under the same owner and
            // control. A fresh refresh must not restore its withdrawn demand.
            var retired = Node("first");
            var leftAndReturned = false;
            PropertyChangedEventHandler aba = (_, change) =>
            {
                if (leftAndReturned || change.PropertyName != nameof(FileTreeNode.IsDirectoryLoading) ||
                    retired.IsDirectoryLoading) return;
                leftAndReturned = true;
                vm.FileTreeSearchQuery = "extra";
                Require(vm.FileTreeSearchQuery == "extra", "actual filename search takes over pending folder demand");
                vm.FileTreeSearchQuery = "";
                Require(vm.FileTreeSearchQuery.Length == 0 && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                    vm.IsFilesTab && vm.IsFileTreeVisible, "actual filename search returns to the same Files owner");
            };
            retired.PropertyChanged += aba;
            try
            {
                File.Delete(extraMarker);
                File.WriteAllText(abaMarker, "listing after query transition");
                ClickMounted(Refresh(), "refresh whose loading callback leaves and returns");
                WaitFor(() => leftAndReturned && HasPath("fresh-after-query.txt") && !HasPath("extra.txt"),
                    "the actual search ABA and fresh listing both complete while physical workers remain held");
                Row("fresh-after-query.txt");
                Require(!Pending("first") && !Pending("third") && !Node("first").IsExpanded && !Node("third").IsExpanded &&
                    !HasPath("first/child.txt") && !HasPath("third/child.txt") && HasPath("second/child.txt"),
                    "full retirement during same-owner search ABA must not revive either obsolete desired disclosure");
                Console.WriteLine("native Files pending refresh ABA accepted: same-owner search round trip withdraws both obsolete disclosures.");
            }
            finally { retired.PropertyChanged -= aba; }

            // Contents mode has a blank query (no content scan). The real
            // loading notification leaves and returns to that mode synchronously.
            // A newer explicit user disclosure made during that callback is
            // not the old retired intent.
            ClickMounted(Row("first"), "new first disclosure before contents retirement");
            ClickMounted(Row("third"), "new third disclosure before contents retirement");
            WaitFor(() => Pending("first") && Pending("third"), "two pending reads precede contents mode");
            var oldContentsFirst = Node("first");
            var explicitThird = Node("third");
            var contentReturned = false;
            PropertyChangedEventHandler contentAba = (_, change) =>
            {
                if (contentReturned || change.PropertyName != nameof(FileTreeNode.IsDirectoryLoading) ||
                    oldContentsFirst.IsDirectoryLoading) return;
                contentReturned = true;
                vm.IsFileContentSearchMode = true;
                Require(vm.IsFileContentSearchMode && !explicitThird.IsDirectoryLoading,
                    "actual contents mode withdraws the other pending disclosure");
                vm.IsFileContentSearchMode = false;
                Require(!vm.IsFileContentSearchMode && vm.IsFilesTab && vm.IsFileTreeVisible &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && vm.FileContentSearchQuery.Length == 0,
                    "actual contents mode returns to the same mounted owner without authorizing a content scan");
                // Exercise the exact production row command under the synchronous
                // callback, rather than fabricating a Desired/Active slot.
                vm.ActivateFileTreeNodeCommand.Execute(explicitThird);
                Require(!explicitThird.IsExpanded, "the latest explicit command first collapses the retired row");
                vm.ActivateFileTreeNodeCommand.Execute(explicitThird);
                Require(explicitThird.IsExpanded && explicitThird.IsDirectoryLoading,
                    "the newer explicit command starts its own bounded read");
            };
            oldContentsFirst.PropertyChanged += contentAba;
            try
            {
                File.Delete(abaMarker);
                File.WriteAllText(contentMarker, "listing after contents transition");
                ClickMounted(Refresh(), "refresh whose loading callback enters and leaves Contents");
                WaitFor(() => contentReturned && HasPath("fresh-after-contents.txt") && !HasPath("fresh-after-query.txt"),
                    "the contents ABA and newest fresh listing complete while workers remain held");
                Row("fresh-after-contents.txt");
                Require(!Pending("first") && !Node("first").IsExpanded && Pending("third") &&
                    !HasPath("first/child.txt") && !HasPath("third/child.txt") && HasPath("second/child.txt"),
                    "obsolete first disclosure stays retired, but the newer explicit third read survives the full retirement");
            }
            finally { oldContentsFirst.PropertyChanged -= contentAba; }

            ClickMounted(Row("third"), "collapse the current explicit third disclosure");
            WaitFor(() => !Pending("third") && !Node("third").IsExpanded, "explicit third collapse finishes");
            ClickMounted(Row("first"), "fresh first disclosure before collection publication");
            ClickMounted(Row("third"), "fresh third disclosure before collection publication");
            WaitFor(() => Pending("first") && Pending("third"), "two real pending folders precede full projection");
            var beforeMount = Node("first");
            var mountedRoundTrip = false;
            NotifyCollectionChangedEventHandler mountAba = (_, change) =>
            {
                if (mountedRoundTrip || change.Action != NotifyCollectionChangedAction.Add ||
                    change.NewItems is null || !change.NewItems.OfType<FileTreeNode>().Any(row =>
                        Key(row) == "first" && !ReferenceEquals(row, beforeMount))) return;
                mountedRoundTrip = true;
                // The new projected row is being mounted; the retire epoch
                // can change after projection, but before any renewed read.
                vm.IsFileContentSearchMode = true;
                Require(vm.IsFileContentSearchMode, "actual Contents mode takes over during row publication");
                vm.IsFileContentSearchMode = false;
                Require(!vm.IsFileContentSearchMode && vm.IsFilesTab && vm.IsFileTreeVisible &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId,
                    "current Files returns during the same physical collection notification");
            };
            vm.VisibleFileTreeNodes.CollectionChanged += mountAba;
            try
            {
                File.Delete(contentMarker);
                File.WriteAllText(mountMarker, "listing after collection transition");
                ClickMounted(Refresh(), "full refresh whose projected row notification leaves and returns");
                WaitFor(() => mountedRoundTrip && HasPath("fresh-after-mount.txt") && !HasPath("fresh-after-contents.txt"),
                    "the physical collection ABA and fresh listing complete while workers remain held");
                Row("fresh-after-mount.txt");
                Require(!Pending("first") && !Pending("third") && !Node("first").IsExpanded && !Node("third").IsExpanded &&
                    !HasPath("first/child.txt") && !HasPath("third/child.txt") && HasPath("second/child.txt"),
                    "retired projected intent is neither restarted nor left as a ghost expanded row");
                Console.WriteLine("native Files pending refresh Contents ABA accepted: loading and collection callbacks retire old intent, newer explicit read survives.");
            }
            finally { vm.VisibleFileTreeNodes.CollectionChanged -= mountAba; }

            // A genuinely new explicit disclosure remains possible after the
            // conservative ABA refusal. Switch away while its worker is held.
            ClickMounted(Row("first"), "fresh explicit disclosure after collection retirement");
            WaitFor(() => Pending("first"), "fresh user disclosure gains a new bounded read");
            vm.SelectThreadCommand.Execute(peer);
            WaitFor(() => vm.ActiveThread?.ThreadId == peer.ThreadId, "real conversation selection switches the Files owner");
            vm.IsRightPanelOpen = true;
            vm.SelectInspectorTabCommand.Execute("Files");
            Row("peer.txt");
            ReleaseSlots();
            Pump(150);
            Require(vm.VisibleFileTreeNodes.Count == 1 &&
                Node("peer.txt").FullPath == Path.Combine(otherRepo.FullName, "peer.txt") &&
                !HasPath("first/child.txt") && !HasPath("third/child.txt") &&
                vm.OpenFiles.Count == 0 && !vm.IsFileViewerVisible &&
                store.GetThread(peer.ThreadId)!.Turns.Count == 0 && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                File.ReadAllText(mountMarker) == "listing after collection transition",
                "retired owner reads cannot publish into another real checkout or modify any source");
            Console.WriteLine("native Files pending refresh accepted: repeated root refresh, collapse, exact bounded children, addition and owner retirement.");
        }
        finally
        {
            ReleaseSlots();
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        void ReserveSlots()
        {
            while (held < 2)
            {
                Require(slots.Wait(0), "the exact two actual folder workers are idle and can be reserved");
                held++;
            }
        }

        void ReleaseSlots()
        {
            if (held == 0) return;
            slots.Release(held);
            held = 0;
        }

        static string Key(FileTreeNode node) => node.RelativePath.Replace('\\', '/');
    }
}
