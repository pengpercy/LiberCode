using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeVisibleFileLegacyRanges()
    {
        // Frozen WorkspaceSearchIndex.test.ts:525–562, reproduced in mounted
        // Files with both supported search modes (not an index/backend claim).
        var fixture = Directory.CreateTempSubdirectory("libercode-content-legacy-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var root = fixture.CreateSubdirectory("project");
            var path = Path.Combine(root.FullName, "latin1.ts");
            var binary = Path.Combine(root.FullName, "nul.ts");
            const string first = "café needle";
            const string second = "caféé needle needle";
            var bytes = Encoding.Latin1.GetBytes(first + "\r\n" + second + "\r\n");
            var binaryBytes = Encoding.Latin1.GetBytes("café\0 needle\r\n");
            File.WriteAllBytes(path, bytes);
            File.WriteAllBytes(binary, binaryBytes);
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:legacy-ranges", root.FullName);
            var thread = store.CreateThread("legacy-ranges", "Fixture", "Files search", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
            try
            {
                window.Show();
                vm.SelectInspectorTabCommand.Execute("Files");
                Pump(160);
                var panel = window.FindControl<RightPanelTabs>("Inspector")!;
                var input = panel.FindControl<TextBox>("VisibleContentQuery")!;
                var submit = panel.FindControl<Button>("FindVisibleContents")!;
                var matchCase = panel.FindControl<ToggleButton>("VisibleContentCaseToggle")!;
                var whole = panel.FindControl<ToggleButton>("VisibleContentWordToggle")!;
                var regex = panel.FindControl<ToggleButton>("VisibleContentRegexToggle")!;
                WaitFor(() => input.IsEffectivelyVisible && submit.Bounds.Width > 0 &&
                    vm.VisibleFileTreeNodes.Any(node => node.FullPath == path) &&
                    vm.VisibleFileTreeNodes.Any(node => node.FullPath == binary),
                    "native Files contains both the legacy source and the NUL fixture");
                SetToggle(matchCase, true);
                SetToggle(whole, false);
                SetToggle(regex, false);
                SearchAndOpen(1, 6, "caf� needle");
                SearchAndOpen(2, 7, "caf�� needle needle");

                SetToggle(whole, true);
                SetToggle(regex, true);
                SearchAndOpen(1, 6, "caf� needle");
                SearchAndOpen(2, 7, "caf�� needle needle");
                Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes) &&
                    File.ReadAllBytes(binary).AsSpan().SequenceEqual(binaryBytes) && vm.ActiveThread?.ThreadId == thread.ThreadId,
                    "literal and regex search/preview leave both raw CRLF sources and the current conversation untouched");

                // Change one invalid byte while keeping the lossy display and all offsets identical.
                // The already-mounted button must still reject the original result by its raw receipt.
                RunSearch();
                var staleButton = Results()[0];
                var mutated = (byte[])bytes.Clone();
                mutated[Array.IndexOf(mutated, (byte)0xe9)] = 0xe8;
                File.WriteAllBytes(path, mutated);
                Require(staleButton.IsEffectivelyVisible && staleButton.IsEffectivelyEnabled &&
                    ReferenceEquals(staleButton, Results()[0]), "the old native result remains mounted after the external byte change");
                Press(staleButton);
                WaitFor(() => !vm.OpenVisibleContentCommand.IsRunning && vm.VisibleContentStatus is
                    ("文件已更改，请重新搜索。" or "File changed. Search again."),
                    "the real old result click reports that the raw source changed although display and offsets are identical");
                Require(!vm.IsFileViewerVisible && vm.OpenFiles.Count == 0 &&
                    File.ReadAllBytes(path).AsSpan().SequenceEqual(mutated), "the stale digest cannot open or overwrite the changed source");

                void RunSearch()
                {
                    WaitFor(() => input.IsEffectivelyVisible, "the Files search comes back after closing the preview");
                    Require(input.Focus(), "the mounted text input accepts focus");
                    input.SelectAll();
                    window.KeyTextInput("needle");
                    WaitFor(() => input.Text == "needle" && vm.VisibleContentQuery == "needle", "native text input reached Files");
                    Press(submit);
                    WaitFor(() => !vm.FindVisibleContentsCommand.IsRunning && !string.IsNullOrEmpty(vm.VisibleContentStatus),
                        "the submitted native content search settled");
                }

                void SearchAndOpen(int line, int column, string source)
                {
                    RunSearch();
                    var controls = Results();
                    Require(vm.VisibleContentResults is [
                        { Path: "latin1.ts", LineNumber: 1, MatchRanges: [{ Start: 5, End: 11 }] },
                        { Path: "latin1.ts", LineNumber: 2, MatchRanges: [{ Start: 6, End: 12 }, { Start: 13, End: 19 }] }] &&
                        controls.Length == 2 && controls.Select(b => b.Content).SequenceEqual(["latin1.ts:1:6", "latin1.ts:2:7"]) &&
                        controls.Select((button, index) => ReferenceEquals(button.CommandParameter, vm.VisibleContentResults[index]) &&
                            ReferenceEquals(button.Command, vm.OpenVisibleContentCommand)).All(exact => exact),
                        "W1018 red: Files must report all three exact ranges from legacy source and reject the visible NUL file.");
                    Press(controls[line - 1]);
                    WaitFor(() => vm.IsFileViewerVisible && vm.ActiveInspectorFile is { } selected &&
                        selected.FullPath == path && selected.LineRange == line.ToString() && selected.Column == column &&
                        panel.FindControl<ItemsControl>("FileLines")?.ContainerFromIndex(line - 1) is
                            { IsEffectivelyVisible: true, DataContext: InspectorFileLine { IsTarget: true } target } &&
                        target.Number == line && target.Text == source,
                        "the real result click opens the same decoded source line at the first match column");
                    Require(!vm.CanStartInspectorTextEdit &&
                        panel.FindControl<Button>("EditInspectorText") is { IsEffectivelyVisible: false },
                        "the lossy native source preview never offers editing or a UTF-8 rewrite");
                    var close = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                        ReferenceEquals(button.Command, vm.CloseFileCommand) &&
                        ReferenceEquals(button.CommandParameter, vm.ActiveInspectorFile));
                    Press(close);
                }

                Button[] Results() => panel.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("visible-content-result")).ToArray();

                void SetToggle(ToggleButton button, bool enabled)
                {
                    if (button.IsChecked != enabled) Press(button);
                    Require(button.IsChecked == enabled, "the mounted Files search option is in the requested mode");
                }

                void Press(Button button)
                {
                    WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 &&
                        window.InputHitTest(Center(button, window)) is Visual hit &&
                        (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "the Files button owns its hit point");
                    Click(window, button);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
