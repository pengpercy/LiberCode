using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesFolderRetry()
    {
        // Frozen useDirectoryEntries.browser.test.tsx (6f3cf53c58471e40):
        // fail the first real folder read; retry only through another disclosure.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout").FullName;
        var src = Directory.CreateDirectory(Path.Combine(repo, "src")).FullName;
        var moved = Path.Combine(fixture.Root.FullName, "temporarily-away");
        var sibling = Directory.CreateDirectory(Path.Combine(repo, "sibling")).FullName;
        File.WriteAllText(Path.Combine(src, "original.ts"), "export const original = true;\n");
        File.WriteAllText(Path.Combine(sibling, "unchanged.ts"), "export const unchanged = true;\n");

        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        const string project = "files-folder-retry";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, repo);
        var thread = store.CreateThread(project, "Fixture", "Files folder retry", Selection);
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

            FileTreeNode Node(string path) => (FileTreeNode)Row(path).CommandParameter!;
            bool HasError() => panel.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.IsEffectivelyVisible && label.Bounds.Height > 0 &&
                label.Name == "FileTreeDirectoryUnavailable" &&
                label.Text is ("Directory unavailable" or "目录暂不可用") &&
                ReferenceEquals(label.FindAncestorOfType<Button>(), FindRow("src")));

            var initialSrc = Node("src");
            Require(initialSrc.IsDirectory && !initialSrc.IsExpanded && !HasError() && FindRow("src/original.ts") is null,
                "actual mounted src starts collapsed with no child or error");
            Click(window, Row("sibling"));
            var siblingChild = Node("sibling/unchanged.ts");
            Directory.Move(src, moved);
            var missing = false;
            try { _ = Directory.GetFileSystemEntries(src); }
            catch (DirectoryNotFoundException) { missing = true; }
            Require(missing, "real OS enumeration fails for the exact mounted path after its folder is moved");
            Click(window, Row("src"));
            WaitFor(() => Node("src").IsExpanded && Node("src").IsSelected,
                "the actual Files gesture expands and selects the exact missing directory");
            Require(ReferenceEquals(initialSrc, Node("src")) && FindRow("src/original.ts") is null &&
                ReferenceEquals(siblingChild, Node("sibling/unchanged.ts")),
                "the failed folder read has no child and leaves the independent sibling snapshot");
            Console.WriteLine("Native Files retry preflight: actual expanded src failed real directory enumeration, sibling intact.");
            WaitFor(HasError, "W1060 red: the real failed folder disclosure must render its local read error.");

            Directory.Move(moved, src);
            Require(File.Exists(Path.Combine(src, "original.ts")), "the same folder and child have been restored on disk");
            // Force two real list rebuilds via the sibling disclosure, not via Refresh
            // or the failed folder. Neither may silently retry the still-expanded src.
            Click(window, Row("sibling"));
            WaitFor(() => !Node("sibling").IsExpanded && FindRow("sibling/unchanged.ts") is null,
                "mounted sibling collapse rebuilds the list");
            Click(window, Row("sibling"));
            Require(ReferenceEquals(siblingChild, Node("sibling/unchanged.ts")) &&
                Node("src").IsExpanded && HasError() && FindRow("src/original.ts") is null,
                "unrelated real list rebuilds retain the same error and do not retry the restored folder");

            Click(window, Row("src"));
            WaitFor(() => !Node("src").IsExpanded && !HasError(), "actual collapse hides the per-folder error");
            Click(window, Row("src"));
            var child = Node("src/original.ts");
            Require(!HasError() && Node("src").IsExpanded && Node("src").IsSelected &&
                ReferenceEquals(siblingChild, Node("sibling/unchanged.ts")),
                "a fresh disclosure after failure loads the exact restored child and clears only its error");

            File.WriteAllText(Path.Combine(src, "added.ts"), "export const added = true;\n");
            Click(window, Row("src"));
            WaitFor(() => !Node("src").IsExpanded && FindRow("src/original.ts") is null,
                "successfully loaded row really collapses before testing its cache");
            Click(window, Row("src"));
            Require(ReferenceEquals(child, Node("src/original.ts")) && FindRow("src/added.ts") is null && !HasError(),
                "ordinary re-expansion after success uses the real existing child snapshot");

            var refresh = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                ReferenceEquals(button.Command, vm.RefreshFileTreeCommand));
            Click(window, refresh);
            Row("src/added.ts");
            Require(Node("src").IsExpanded && Node("src").IsSelected && Node("sibling").IsExpanded &&
                Row("sibling/unchanged.ts") is not null && Row("src/original.ts") is not null && !HasError() &&
                vm.VisibleFileTreeNodes.Count(node => node.IsSelected) == 1 && !vm.IsFileViewerVisible &&
                vm.OpenFiles.Count == 0 && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "deliberate refresh finds the new child and keeps the selected folder, sibling and conversation intact");
            Console.WriteLine("Native Files retry: per-folder error, explicit disclosure recovery, and successful cache until refresh.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
