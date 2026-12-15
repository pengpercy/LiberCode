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
    internal static void NativeFilesRefreshRetainsExpandedRows()
    {
        // Native UI witness for the refresh-retention portion of frozen
        // useDirectoryEntries.browser.test.tsx:122 (b50027fc2380fd93).
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout").FullName;
        var src = Directory.CreateDirectory(Path.Combine(repo, "src"));
        var lib = src.CreateSubdirectory("lib");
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

            File.Delete(old);
            File.WriteAllText(replacement, "export const newValue = true;\n");
            File.WriteAllText(Path.Combine(repo, "root-added.ts"), "export {};\n");
            var refresh = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                ReferenceEquals(button.Command, vm.RefreshFileTreeCommand));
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
            Console.WriteLine("Native Files refresh preserves exact expanded rows and selection while showing fresh root and child mutations.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
