using System.Collections.Specialized;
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
    internal static void NativeFilesRefreshRetainsOverBudgetFolder()
    {
        // Native regression: Refresh must honor the same loaded-child limit as
        // first disclosure. This does not claim a new upstream or 50k match.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "bounded-loaded-child-refresh";
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout");
        var target = repo.CreateSubdirectory("big");
        var sibling = repo.CreateSubdirectory("side");
        var otherRepo = fixture.Root.CreateSubdirectory("other-checkout");
        File.WriteAllText(Path.Combine(otherRepo.FullName, "peer-only.txt"), "different owner");
        File.WriteAllText(Path.Combine(target.FullName, "kept-a.txt"), "original a");
        File.WriteAllText(Path.Combine(target.FullName, "kept-b.txt"), "original b");
        File.WriteAllText(Path.Combine(sibling.FullName, "side.txt"), "independent");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, repo.FullName);
        const string peerProject = "bounded-loaded-child-refresh-peer";
        store.WriteSetting("project.location:" + peerProject, otherRepo.FullName);
        var peer = store.CreateThread(peerProject, "Other fixture", "Independent Files owner", Selection);
        var owner = store.CreateThread(project, "Fixture", "Bounded loaded folder", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = owner, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1360, Height = 900, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            Button? FindRow(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Bounds.Height > 0 && button.Classes.Contains("file-tree-row") &&
                button.CommandParameter is FileTreeNode row && PathKey(row) == path);
            Button Row(string path)
            {
                WaitFor(() => FindRow(path) is not null, "actual Files row is mounted: " + path);
                return FindRow(path)!;
            }
            FileTreeNode Node(string path) => (FileTreeNode)Row(path).CommandParameter!;
            FileTreeNode[] Children() => vm.VisibleFileTreeNodes
                .Where(node => PathKey(node).StartsWith("big/", StringComparison.Ordinal)).ToArray();
            Button Refresh() => panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                ReferenceEquals(button.Command, vm.RefreshFileTreeCommand));
            TextBlock? Warning() => panel.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(label =>
                label.Name == "FileTreeRefreshOverBudgetStatus" && label.IsEffectivelyVisible && label.Bounds.Height > 0);
            void ClickMounted(Button button, string description)
            {
                var hit = window.InputHitTest(Center(button, window)) as Avalonia.Visual;
                Require(hit is not null && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "real pointer is on " + description);
                Click(window, button);
            }

            ClickMounted(Row("side"), "the independent sibling");
            var originalSibling = Node("side/side.txt");
            ClickMounted(Row("big"), "the folder to cache before editing disk");
            WaitFor(() => Children().Length == 2, "the guarded initial disclosure loads two complete rows");
            var originalTarget = Node("big");
            var originalChildren = Children();
            Require(originalTarget.IsExpanded && originalTarget.IsSelected && Warning() is null &&
                originalChildren.Select(PathKey).SequenceEqual(["big/kept-a.txt", "big/kept-b.txt"]),
                "initial folder has exact good content and no warning");
            ClickMounted(Row("big"), "the same folder to collapse its cached rows");
            WaitFor(() => !originalTarget.IsExpanded && Children().Length == 0,
                "the selected folder retains a completed hidden child snapshot");

            var newFiles = Enumerable.Range(0, 4095).Select(i => Path.Combine(target.FullName, $"new-{i:D4}.txt")).ToArray();
            foreach (var file in newFiles) using (File.Create(file)) { }
            Require(Directory.EnumerateFileSystemEntries(target.FullName).Count() == 4097 &&
                ReferenceEquals(Node("big"), originalTarget) && originalTarget.IsSelected &&
                ReferenceEquals(Node("side/side.txt"), originalSibling),
                "real fixture directory has exactly 4097 raw entries before Refresh, with original selection and sibling");
            Console.WriteLine("W1131 native preflight: loaded collapsed child now contains exactly 4097 raw entries.");

            bool reset = false;
            NotifyCollectionChangedEventHandler observe = (_, change) =>
                reset |= change.Action == NotifyCollectionChangedAction.Reset;
            var refresh = Refresh();
            vm.VisibleFileTreeNodes.CollectionChanged += observe;
            try
            {
                Require(refresh.Focus(), "the actual refresh toolbar takes focus");
                ClickMounted(refresh, "the Files Refresh toolbar");
                WaitFor(() => Warning() is not null || reset && FindRow("big")?.CommandParameter is FileTreeNode row &&
                    !ReferenceEquals(row, originalTarget), "the exact Refresh finishes with a budget warning or an old wholesale rebuild");
            }
            finally { vm.VisibleFileTreeNodes.CollectionChanged -= observe; }

            if (Warning() is null)
            {
                Require(reset && !ReferenceEquals(Node("big"), originalTarget) && Node("big").FullPath == target.FullName &&
                    !Node("big").IsExpanded && vm.ActiveThread?.ThreadId == owner.ThreadId,
                    "old rebuild truly replaced the exact collapsed folder under the original owner");
                ClickMounted(Row("big"), "the old folder whose refreshed cache must not exceed the guard");
                WaitFor(() => Children().Length == 4097 && Children().Any(node => PathKey(node) == "big/new-4094.txt"),
                    "the old refreshed cache actually bypasses the bound, rather than reporting an unrelated failure");
                Console.WriteLine("W1131 native old outcome: Refresh cached all 4097 child entries and offered no warning.");
            }

            var warning = Warning();
            Require(warning is not null, "W1131 red: refreshing an already loaded child must refuse the 4097th raw entry.");
            Require(warning!.Text is "A loaded folder exceeds 4,096 entries. The last complete tree is still shown. Shrink the folder and refresh."
                or "已加载文件夹超过 4,096 项。已保留上一次完整结果；缩减后请手动刷新。",
                "mounted warning says the last complete tree remains until manual refresh");
            Require(!reset && ReferenceEquals(Node("big"), originalTarget) && originalTarget.IsSelected &&
                !originalTarget.IsExpanded && ReferenceEquals(Node("side/side.txt"), originalSibling) &&
                Children().Length == 0 && refresh.IsFocused,
                "bounded refusal publishes no partial or replacement rows and preserves original selection and toolbar focus");

            foreach (var path in newFiles.Skip(1)) File.Delete(path); // Only files created by this fixture.
            Require(Directory.EnumerateFileSystemEntries(target.FullName).Count() == 3,
                "the same real directory has shrunk below the bound");
            ClickMounted(Row("big"), "the retained cached disclosure");
            Require(Warning() is not null && Children().SequenceEqual(originalChildren) && FindRow("big/new-0000.txt") is null,
                "ordinary disclosure continues to use the old complete child cache; shrinking does not silently retry");

            ClickMounted(Refresh(), "the explicit retry Refresh toolbar");
            WaitFor(() => Warning() is null && Children().Length == 3 && FindRow("big/new-0000.txt") is not null,
                "the same real query now publishes three complete child rows and clears its budget warning");
            Require(Node("big").IsExpanded && Node("big").IsSelected &&
                Node("side").IsExpanded && FindRow("side/side.txt") is not null &&
                vm.ActiveThread?.ThreadId == owner.ThreadId && vm.OpenFiles.Count == 0 &&
                store.GetThread(owner.ThreadId)!.Turns.Count == 0,
                "successful manual retry keeps the open tree and changes no file or conversation");
            foreach (var path in newFiles.Skip(1)) using (File.Create(path)) { }
            Require(Directory.EnumerateFileSystemEntries(target.FullName).Count() == 4097,
                "owner warning check installs the same bounded fixture again");
            ClickMounted(Refresh(), "the second real over-budget Refresh");
            WaitFor(() => Warning() is not null, "the original owner has a new attached warning before navigation");
            vm.SelectThreadCommand.Execute(peer);
            WaitFor(() => vm.ActiveThread?.ThreadId == peer.ThreadId,
                "the guarded conversation selection commits the different owner");
            vm.IsRightPanelOpen = true;
            vm.SelectInspectorTabCommand.Execute("Files");
            WaitFor(() => Warning() is null && FindRow("peer-only.txt") is not null,
                "a different real local owner mounts its own file tree with no inherited warning");
            Require(vm.VisibleFileTreeNodes.Count == 1 && Node("peer-only.txt").FullPath == Path.Combine(otherRepo.FullName, "peer-only.txt") &&
                FindRow("big") is null && vm.OpenFiles.Count == 0 && store.GetThread(peer.ThreadId)!.Turns.Count == 0,
                "refresh warning and old file rows are confined to the former owner");
            Console.WriteLine("W1131 native Files: refused 4097 loaded-child entries, recovered after explicit Refresh, and cleared the warning on owner switch.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
        static string PathKey(FileTreeNode node) => node.RelativePath.Replace('\\', '/');
    }
}
