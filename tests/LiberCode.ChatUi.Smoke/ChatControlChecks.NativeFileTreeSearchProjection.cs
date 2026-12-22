using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFileTreeSearchProjection()
    {
        // Frozen T3 15a3ce8 apps/mobile/src/features/files/fileTree.test.ts:5.
        var fixture = Directory.CreateTempSubdirectory("libercode-file-tree-projection-");
        MainWindow? window = null;
        MainWindowViewModel? vm = null;
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        try
        {
            var workspace = fixture.CreateSubdirectory("workspace").FullName;
            foreach (var relative in new[] { "root/a/hidden.txt", "root/b/match-findme.txt", "root/b/other.txt", "root/c/hidden.txt", "tail-findme.txt" })
            {
                var path = Path.Combine(workspace, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "actual local contents " + relative);
            }
            using var engine = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.db"));
            engine.WriteSetting("project.location:tree-fixture", workspace);
            var thread = engine.CreateThread("tree-fixture", "Fixture", "Find project paths", Selection);
            vm = new MainWindowViewModel(engine) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            window = new MainWindow { Width = 1320, Height = 780, DataContext = vm };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Files");
            Pump(150);
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var search = inspector.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "FileTreeSearchField");
            string[] Rows() => vm.VisibleFileTreeNodes.Select(row => $"{row.Depth}:{row.RelativePath.Replace(Path.DirectorySeparatorChar, '/')}").ToArray();
            Button Row(string relative) => inspector.GetVisualDescendants().OfType<Button>().Single(btn =>
                btn.IsEffectivelyVisible && btn.DataContext is FileTreeNode item &&
                item.RelativePath.Replace(Path.DirectorySeparatorChar, '/') == relative &&
                ReferenceEquals(btn.Command, vm.ActivateFileTreeNodeCommand));
            Require(Rows().SequenceEqual(["0:root", "0:tail-findme.txt"]), "normal collapsed Files view only shows its root rows");
            Click(window, Row("root"));
            Click(window, Row("root/a"));
            Click(window, Row("root/b"));
            Click(window, Row("root/c"));
            var expanded = Rows();
            Require(expanded.SequenceEqual(["0:root", "1:root/a", "2:root/a/hidden.txt", "1:root/b",
                "2:root/b/match-findme.txt", "2:root/b/other.txt", "1:root/c", "2:root/c/hidden.txt", "0:tail-findme.txt"]),
                "native disclosure controls preserve folder ordering and show the real depths before filtering");

            Query("findme");
            for (var tick = 0; tick < 60 && !Rows().Contains("2:root/b/match-findme.txt"); tick++)
            {
                if (vm.VisibleFileTreeNodes.Any(row => row.RelativePath.EndsWith("match-findme.txt", StringComparison.Ordinal)))
                    break;
                Pump(15);
            }
            Require(Rows().SequenceEqual(["0:root", "1:root/b", "2:root/b/match-findme.txt", "0:tail-findme.txt"]),
                "native path filter preserves both matching files and the true ancestor/depth chain while pruning unmatched siblings");

            Click(window, Row("root/b"));
            Require(Rows().SequenceEqual(["0:root", "1:root/b", "2:root/b/match-findme.txt", "0:tail-findme.txt"]),
                "clicking a search-forced ancestor does not reveal pruned rows or alter saved disclosure");
            Query("root/b");
            for (var tick = 0; tick < 60 && !Rows().SequenceEqual(["0:root", "1:root/b"]); tick++) Pump(15);
            Require(Rows().SequenceEqual(["0:root", "1:root/b"]), "a matched directory does not implicitly admit its descendants");
            Require(vm.VisibleFileTreeNodes.Single(node => node.Name == "b").IsSelected,
                "a selected directory still owns the highlight when the filter replaces its visible row");
            var phases = new List<string>();
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == "FileTreeSearchStatus" &&
                    typeof(MainWindowViewModel).GetProperty(args.PropertyName)?.GetValue(vm) is string status)
                    phases.Add(status);
            };
            Query("this-does-not-exist");
            TextBlock? Status() => inspector.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(item => item.Name == "FileTreeSearchStatusLabel" && item.IsEffectivelyVisible);
            // A pending search clears the display before publishing its empty result.
            WaitFor(() => Status()?.Text is "没有匹配的文件。" or "No matching files.",
                "an exhausted native file search explicitly reports no matching files");
            Require(Rows().Length == 0, "an empty result shows no ancestors");
            Require(typeof(MainWindowViewModel).GetField("_selectedFileTreeNode", hidden)!.GetValue(vm) is null,
                "an absent row cannot remain the selected directory for subsequent file actions");
            Require(phases.Count >= 2 && (phases[^2] is "正在搜索文件…" or "Searching files…") &&
                (phases[^1] is "没有匹配的文件。" or "No matching files."),
                "the pending state precedes the exact query's empty result");
            Query("");
            Require(Status() is null, "clearing the native file query also clears its empty state");
            Require(Rows().SequenceEqual(expanded), "clearing native search restores all user disclosure exactly");
            vm.CollapseAllFileTreeFoldersCommand.Execute(null);
            Query("findme");
            for (var tick = 0; tick < 60 && Rows().Length < 4; tick++) Pump(15);
            Require(Rows().SequenceEqual(["0:root", "1:root/b", "2:root/b/match-findme.txt", "0:tail-findme.txt"]),
                "even previously collapsed ancestors expand in the filtered projection");
            for (var item = 0; item < 80; item++)
                File.WriteAllText(Path.Combine(workspace, $"limitdemocommon{item:D3}.txt"), "fixture");
            File.WriteAllText(Path.Combine(workspace, "limitdemoedge.txt"), "fixture");
            bool MoreShown() => inspector.GetVisualDescendants().OfType<TextBlock>().Any(item =>
                item.Name == "FileTreeSearchLimitHint" && item.IsEffectivelyVisible);
            Query("limitdemocommon");
            WaitFor(() => Rows().Length == 80, "an exact-size real search returns all eighty matches");
            Require(!MoreShown(), "exactly eighty results are not reported as truncated");
            Query("limitdemo");
            WaitFor(() => Rows().Length == 80, "the native file-name result count stays capped");
            Require(MoreShown(), "the capped native file-name search reports that more matches exist");
            Query("limitdemoedge");
            WaitFor(() => Rows().SequenceEqual(["0:limitdemoedge.txt"]), "a narrower native query returns the omitted match");
            Require(!MoreShown(), "the narrower query cannot inherit the old result-limit hint");
            Query("findme");
            WaitFor(() => Rows().Length == 4, "the original ancestor projection can be restored");

            if (OperatingSystem.IsLinux())
            {
                var savedMode = File.GetUnixFileMode(workspace);
                Button? Retry() => inspector.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(item => item.Name == "FileTreeSearchRetryButton" && item.IsEffectivelyVisible);
                try
                {
                    File.SetUnixFileMode(workspace, UnixFileMode.None);
                    Query("match-findme");
                    WaitFor(() => Retry() is not null, "a failed root listing exposes a real native retry button");
                    Require(Status()?.Text is "无法搜索文件。点击重试。" or "Could not search files. Click to retry." ||
                        Status() is null, "an unreadable root is not reported as an empty result");
                }
                finally { File.SetUnixFileMode(workspace, savedMode); }
                Click(window, Retry()!);
                WaitFor(() => Retry() is null && Rows().SequenceEqual(["0:root", "1:root/b", "2:root/b/match-findme.txt"]),
                    "the native retry reruns the same query after the root is readable again");
            }
            vm.OpenThreadFindCommand.Execute(null);
            var threadFind = window.FindControl<MessagesTimeline>("Timeline")!.FindControl<TextBox>("ThreadFindField")!;
            WaitFor(() => vm.IsThreadFindOpen && threadFind.IsFocused, "conversation Find has applied its deferred focus request");
            Require(search.Focus() && search.Text?.Length > 0, "the Files query has keyboard focus before Escape");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(60);
            Require(search.IsFocused && string.IsNullOrEmpty(search.Text) && vm.FileTreeSearchQuery == "" &&
                vm.IsThreadFindOpen, "Escape clears its focused file search without closing conversation Find");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(40);
            Require(vm.IsThreadFindOpen, "a held Escape still belongs to the file search");
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            vm.CloseThreadFindCommand.Execute(null);
            Query("findme");
            WaitFor(() => Rows().Length == 4, "returning to the query restores the filtered file rows");
            Click(window, Row("root/b/match-findme.txt"));
            for (var tick = 0; tick < 60 && !vm.IsFileViewerVisible; tick++) Pump(15);
            Require(vm.IsFileViewerVisible && vm.ActiveInspectorFile?.FullPath == Path.Combine(workspace, "root/b/match-findme.txt"),
                "the actual nested file row still opens the exact authorized file");

            void Query(string text)
            {
                Require(search.Focus(), "the actual Files search accepts keyboard input");
                search.SelectAll();
                if (text.Length > 0) window.KeyTextInput(text);
                else
                {
                    window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                    window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                }
                Pump(60);
                Require(vm.FileTreeSearchQuery == text, "keyboard text reached the real project path filter");
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            fixture.Delete(recursive: true);
        }
    }
}
