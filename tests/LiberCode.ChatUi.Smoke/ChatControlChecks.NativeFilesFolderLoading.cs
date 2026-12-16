using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesFolderLoading()
    {
        // Native equivalent of the truthful pending-folder projection in
        // frozen useFileTreeEntries.test.tsx:305 (0832b75d538cb256).
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout").FullName;
        var first = Directory.CreateDirectory(Path.Combine(repo, "first")).FullName;
        var retried = Directory.CreateDirectory(Path.Combine(repo, "retried")).FullName;
        var moved = Path.Combine(fixture.Root.FullName, "temporarily-away");
        var sibling = Directory.CreateDirectory(Path.Combine(repo, "sibling")).FullName;
        File.WriteAllText(Path.Combine(first, "real.txt"), "real local content\n");
        File.WriteAllText(Path.Combine(retried, "retry.txt"), "real retry content\n");
        File.WriteAllText(Path.Combine(sibling, "neighbor.txt"), "unchanged sibling\n");

        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        const string project = "files-folder-loading";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, repo);
        var thread = store.CreateThread(project, "Fixture", "Files truthful loading", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);

        // Reserve the actual production bounded local worker slots before
        // native input. This neither injects entries nor bypasses the loader.
        // On the old source the field doesn't exist and a real synchronous read
        // must first return the true child before reaching the semantic red.
        var slots = typeof(MainWindowViewModel).GetField("FileTreeDirectoryReadSlots",
            BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as SemaphoreSlim;
        var held = 0;
        var window = new MainWindow { Width = 1360, Height = 900, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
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

            FileTreeNode Node(string path) => (FileTreeNode)Row(path).CommandParameter!;
            bool HasStatus(string path, string name, string en, string zh) =>
                FindRow(path) is { } row && row.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.IsEffectivelyVisible && label.Bounds.Height > 0 && label.Name == name &&
                    (label.Text == en || label.Text == zh));
            bool Pending(string path) => HasStatus(path, "FileTreeDirectoryLoading", "Loading folder…", "正在加载文件夹…");
            bool Error(string path) => HasStatus(path, "FileTreeDirectoryUnavailable", "Directory unavailable", "目录暂不可用");

            Click(window, Row("sibling"));
            var neighbor = Node("sibling/neighbor.txt");
            var firstNode = Node("first");
            Require(!firstNode.IsExpanded && !Pending("first") && !Error("first") && FindRow("first/real.txt") is null &&
                File.ReadAllText(Path.Combine(first, "real.txt")) == "real local content\n",
                "actual native Files shows a collapsed directory and a real sibling, while exact file exists only on disk");
            ReserveSlots();
            Click(window, Row("first"));
            WaitFor(() => Node("first").IsExpanded && Node("first").IsSelected,
                "actual native folder disclosure expands and selects the exact target");
            if (slots is null)
            {
                // Baseline must really load that child; a missing fixture seam
                // alone cannot satisfy the semantic missing-pending red.
                var baselineChild = Node("first/real.txt");
                Require(baselineChild.Name == "real.txt" && ReferenceEquals(firstNode, Node("first")) &&
                    ReferenceEquals(neighbor, Node("sibling/neighbor.txt")) && !Error("first"),
                    "baseline's real native folder read is synchronous and correct, not an unrelated fixture failure");
            }
            Console.WriteLine("Native Files pending preflight: exact real folder disclosure and independent sibling are mounted.");
            if (slots is not null) WaitFor(() => Pending("first"), "the real queued local read displays owner loading");
            Require(Pending("first") && !Error("first") && FindRow("first/real.txt") is null &&
                !Pending("sibling") && ReferenceEquals(neighbor, Node("sibling/neighbor.txt")),
                "W1063 red: the owned expanded folder alone shows pending before its real child can arrive.");
            ReleaseSlots();
            Row("first/real.txt");
            WaitFor(() => !Pending("first") && !Error("first"), "successful real read replaces only the pending marker");

            ReserveSlots();
            Click(window, Row("retried"));
            WaitFor(() => Pending("retried"), "the second actual disclosure enters its own pending local read");
            Click(window, Row("retried"));
            WaitFor(() => !Node("retried").IsExpanded && !Pending("retried") && !Error("retried"),
                "real collapse immediately retires the pending projection while workers remain held");
            ReleaseSlots();
            Pump(180);
            Require(!Node("retried").IsExpanded && !Pending("retried") && !Error("retried") &&
                FindRow("retried/retry.txt") is null && ReferenceEquals(neighbor, Node("sibling/neighbor.txt")) &&
                FindRow("first/real.txt") is not null,
                "an old queued disclosure cannot publish into the collapsed row or affect other folders");

            ReserveSlots();
            Click(window, Row("retried"));
            WaitFor(() => Pending("retried"), "fresh actual re-expansion owns a new queued read");
            Directory.Move(retried, moved);
            ReleaseSlots();
            WaitFor(() => !Pending("retried") && Error("retried") && FindRow("retried/retry.txt") is null,
                "current read of the genuinely missing disk directory replaces pending with only its local error");
            Directory.Move(moved, retried);
            Click(window, Row("retried"));
            WaitFor(() => !Node("retried").IsExpanded && !Error("retried"), "real collapse hides the failed generation");
            Click(window, Row("retried"));
            Row("retried/retry.txt");
            Require(!Pending("retried") && !Error("retried") && Node("retried").IsSelected &&
                ReferenceEquals(neighbor, Node("sibling/neighbor.txt")) && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                !vm.IsFileViewerVisible && vm.OpenFiles.Count == 0 && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "fresh explicit disclosure restores exact file and selection without changing another folder or conversation");
            Console.WriteLine("Native Files pending: loading before real children, collapse cancels, stale result isolated, failure retry succeeds.");
        }
        finally
        {
            ReleaseSlots();
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        void ReserveSlots()
        {
            if (slots is null) return;
            while (held < 2)
            {
                Require(slots.Wait(0), "the exact two production directory workers are idle and can be held");
                held++;
            }
        }

        void ReleaseSlots()
        {
            if (held == 0) return;
            slots!.Release(held);
            held = 0;
        }
    }
}
