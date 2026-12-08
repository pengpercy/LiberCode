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
            var notebook = Path.Combine(directory.FullName, "exercise.ipynb");
            // Source and HTML contain inert markers. The preview must emit
            // only saved bytes and never start a kernel or load the image.
            File.WriteAllText(notebook, """
                {"nbformat":4,"metadata":{"kernelspec":{"name":"Python3"}},"cells":[
                    {"cell_type":"code","source":["throw_if_executed()"],"outputs":[
                        {"output_type":"stream","name":"stdout","text":["\r10%","\r100% 🚀\n"]},
                        {"data":{"text/html":"<img src='https://example.invalid/notebook-marker'>","text/plain":"unused fallback"}}
                    ]}
                ]}
                """);
            var binary = Path.Combine(directory.FullName, "binary.txt");
            File.WriteAllBytes(binary, "invalid\0text"u8.ToArray());
            var utf16 = Path.Combine(directory.FullName, "utf16.txt");
            File.WriteAllText(utf16, "Valid UTF-16 文", System.Text.Encoding.Unicode);
            var chinese = Path.Combine(directory.FullName, "gbk.txt");
            File.WriteAllBytes(chinese, Convert.FromHexString("2F2F20D6D0CEC4D7A2CACD0A696E742061203D20313B0A"));
            var korean = Path.Combine(directory.FullName, "cp949.txt");
            var koreanTable = Path.Combine(directory.FullName, "cp949.csv");
            var koreanBytes = Convert.FromHexString("B9E8C1A4B9F8C8A32CB0C7C1B62031C1B8204F500A3130323431302C37352E363634380A");
            File.WriteAllBytes(korean, koreanBytes);
            File.WriteAllBytes(koreanTable, koreanBytes);
            var foreign = Path.Combine(fixture.FullName, "private.txt");
            File.WriteAllText(foreign, "outside workspace");
            store.WriteSetting("project.location:preview-route", directory.FullName);
            var thread = store.CreateThread("preview-route", "Fixture", "File preview routing", Selection);
            vm = new MainWindowViewModel(store) { ActiveThread = thread };
            var rootChip = Chip(directory.FullName, "repo");
            var fileChip = Chip(file, "main.ts");
            var foreignChip = Chip(foreign, "private.txt");
            var notebookChip = Chip(notebook, "exercise.ipynb");
            var binaryChip = Chip(binary, "binary.txt");
            var utf16Chip = Chip(utf16, "utf16.txt");
            var chineseChip = Chip(chinese, "gbk.txt");
            var koreanChip = Chip(korean, "cp949.txt");
            var koreanTableChip = Chip(koreanTable, "cp949.csv");
            var panel = new StackPanel { Children = { rootChip, fileChip, foreignChip, notebookChip, binaryChip, utf16Chip,
                chineseChip, koreanChip, koreanTableChip } };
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

            Click(window, (Button)notebookChip.Content!);
            for (var i = 0; i < 60 && !vm.InspectorFileText.Contains("100% 🚀", StringComparison.Ordinal); i++) Pump(25);
            Require(vm.IsFileViewerVisible && vm.ActiveInspectorFile?.FullPath == notebook &&
                    vm.InspectorFileText.Contains("Jupyter Notebook · python", StringComparison.Ordinal) &&
                    vm.InspectorFileText.Contains("throw_if_executed()", StringComparison.Ordinal) &&
                    vm.InspectorFileText.Contains("100% 🚀", StringComparison.Ordinal) &&
                    vm.InspectorFileText.Contains("Out · HTML source", StringComparison.Ordinal) &&
                    vm.InspectorFileLines.Any(line => line.Text.Contains("<img src=", StringComparison.Ordinal)) &&
                    !vm.InspectorFileText.Contains("unused fallback", StringComparison.Ordinal),
                "workspace preview shows saved Jupyter source/output and leaves preferred HTML as inert text");

            // T3 AttachmentFilePreview.browser.test.tsx:430, thread/draft.
            // These chips deliberately have no size label. The native viewer
            // reads the scoped file rather than assuming empty or fetching URL grants.
            VerifyUnknownSizeBinary();
            Click(window, (Button)utf16Chip.Content!);
            for (var i = 0; i < 50 && !vm.InspectorFileText.Contains("UTF-16 文", StringComparison.Ordinal); i++) Pump(25);
            Require(vm.InspectorFileText.Contains("Valid UTF-16 文", StringComparison.Ordinal),
                "binary detection preserves the established BOM-aware Unicode text reader");

            VerifyLegacyText(chineseChip, "// 中文注释");
            VerifyLegacyText(koreanChip, "배정번호,건조 1존 OP");
            VerifyLegacyText(koreanTableChip, "배정번호\t건조 1존 OP");
            Require(vm.InspectorDelimitedSummary.Contains("1", StringComparison.Ordinal) &&
                vm.InspectorDelimitedSummary.Contains("2", StringComparison.Ordinal),
                "CP949 CSV displays decoded columns distinctly without re-encoding");
            Console.WriteLine("T3 text previews: actual local GBK and CP949 paths, explicit BOM preservation, no binary source rendered.");

            typeof(MainWindowViewModel).GetMethod("OpenProjectDraft", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm, [vm.Projects.Single(project => project.Id == thread.ProjectId)]);
            Require(vm.IsProjectDraftOpen && vm.ActiveThread is null, "the independently scoped project draft is active");
            VerifyUnknownSizeBinary();

            void VerifyLegacyText(InlineFileChip chip, string expected)
            {
                Click(window, (Button)chip.Content!);
                for (var i = 0; i < 60 && !vm.InspectorFileText.Contains(expected, StringComparison.Ordinal); i++) Pump(25);
                Require(vm.InspectorFileText.Contains(expected, StringComparison.Ordinal),
                    $"scoped native preview uses the exact strict decoded legacy text for {chip.File?.FileName}; saw {vm.InspectorFileText}");
            }

            void VerifyUnknownSizeBinary()
            {
                Click(window, (Button)binaryChip.Content!);
                for (var i = 0; i < 50 && !vm.InspectorFileText.Contains("二进制", StringComparison.Ordinal) &&
                     !vm.InspectorFileText.Contains("contains binary data", StringComparison.Ordinal); i++) Pump(25);
                Require(vm.ActiveInspectorFile?.FullPath == binary && vm.IsFileViewerVisible &&
                        vm.InspectorFileText is "此文件包含二进制数据，无法以文本显示。" or
                        "This file contains binary data and cannot be shown as text.",
                    "unknown-size binary workspace file shows the binary warning and never publishes its text or an empty state");
            }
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
