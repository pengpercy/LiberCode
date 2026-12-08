using System.Reflection;
using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void WorkspaceFilePreviewRoute()
    {
        // T3 15a3ce8 apps/web/src/components/files/FilePreviewPanel.test.ts:55.
        // Real inline chat actions and native inspector state, not a substitute
        // file resolver. All files and the persisted project are disposable.
        var fixture = Directory.CreateTempSubdirectory("libercode-workspace-preview-routing-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "test.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var directory = fixture.CreateSubdirectory("repo");
            var file = Path.Combine(directory.CreateSubdirectory("src").FullName, "main.ts");
            File.WriteAllText(file, "const previewFixture = true;\n");
            var foreign = Path.Combine(fixture.FullName, "private.txt");
            File.WriteAllText(foreign, "outside workspace");
            store.WriteSetting("project.location:preview-route", directory.FullName);
            var thread = store.CreateThread("preview-route", "Fixture", "File preview routing", Selection);
            vm = new MainWindowViewModel(store) { ActiveThread = thread };
            var rootChip = Chip(directory.FullName, "repo");
            var fileChip = Chip(file, "main.ts");
            var foreignChip = Chip(foreign, "private.txt");
            var panel = new StackPanel { Children = { rootChip, fileChip, foreignChip } };
            window = new Window { Width = 750, Height = 435, DataContext = vm, Content = panel };
            window.Show();
            Pump(200);

            Click(window, (Button)rootChip.Content!);
            Require(vm.IsRightPanelOpen && vm.IsFileTreeVisible && !vm.IsFileViewerVisible &&
                    vm.OpenFiles.Count == 0 && vm.VisibleFileTreeNodes.Any(node => node.Name == "src"),
                "workspace root reveals the actual file explorer without a file tab");

            Click(window, (Button)fileChip.Content!);
            for (var i = 0; i < 35 && !vm.InspectorFileText.Contains("previewFixture", StringComparison.Ordinal); i++) Pump(25);
            Require(vm.IsFileViewerVisible && vm.ActiveInspectorFile?.FullPath == file &&
                    vm.OpenFiles.Count == 1 && vm.InspectorFileText.Contains("previewFixture", StringComparison.Ordinal),
                "nested absolute path selects the corresponding actual read-only file contents");

            Click(window, (Button)foreignChip.Content!);
            Require(vm.ActiveInspectorFile?.FullPath == file && vm.OpenFiles.Count == 1 &&
                    !vm.InspectorFileText.Contains("outside workspace", StringComparison.Ordinal),
                "out-of-scope link cannot select or open another local file");

            Click(window, (Button)rootChip.Content!);
            Require(vm.IsFileTreeVisible && !vm.IsFileViewerVisible && vm.OpenFiles.Count == 1,
                "root returns from a live viewer to the explorer without adding a bogus directory tab");
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, []);
            fixture.Delete(recursive: true);
        }

        static InlineFileChip Chip(string path, string name) => new()
        {
            File = new InlineFileReference(name, path, null, "", "TXT")
        };
    }
}
