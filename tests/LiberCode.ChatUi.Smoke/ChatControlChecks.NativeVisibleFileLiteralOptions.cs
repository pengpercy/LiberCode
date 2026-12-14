using System.Reflection;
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
    internal static void NativeVisibleFileLiteralOptions()
    {
        // WorkspaceSearchIndex.test.ts:434-454. A literal identifier past the line preview.
        var folder = Directory.CreateTempSubdirectory("libercode-content-literal-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var root = folder.CreateSubdirectory("project");
            var path = Path.Combine(root.FullName, "long.ts");
            var indent = new string(' ', 600);
            var text = $"{indent}user.id\n{indent}user.idle\n{indent}User.Id here\n";
            File.WriteAllText(path, text);
            using var store = new SqliteOrchestrationEngine(Path.Combine(folder.FullName, "workspace.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:literal", root.FullName);
            var thread = store.CreateThread("literal", "Literal", "Search", Selection);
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
                var regex = panel.FindControl<ToggleButton>("VisibleContentRegexToggle")!;
                var status = panel.FindControl<TextBlock>("VisibleContentStatus")!;
                WaitFor(() => input.IsEffectivelyVisible && submit.Bounds.Width > 0 &&
                    vm.VisibleFileTreeNodes.Any(node => node.FullPath == path), "the local Files search is mounted");
                Require(input.Focus(), "Files search takes focus");
                window.KeyTextInput("user.id");
                WaitFor(() => input.Text == "user.id" && vm.VisibleContentQuery == "user.id", "Files receives the query");
                Search(1, 3);
                Console.WriteLine("Files literal default: long.ts [1,3] at UTF-16 [600,607).");
                var matchCase = panel.FindControl<ToggleButton>("VisibleContentCaseToggle");
                var whole = panel.FindControl<ToggleButton>("VisibleContentWordToggle");
                Require(matchCase is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, IsChecked: false } &&
                    whole is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, IsChecked: true } && regex.IsChecked == false,
                    "Files needs independent case and whole-word toggles for literal text");

                Toggle(matchCase!, true);
                Toggle(whole!, false);
                Search(1, 2);
                Toggle(whole!, true);
                Search(1);
                Toggle(regex, true);
                Require(matchCase!.IsEffectivelyEnabled && matchCase.IsChecked == true &&
                    whole!.IsEffectivelyEnabled && whole.IsChecked == true,
                    "switching to regex preserves the active case and whole-word filters");
                Search(1);
                Toggle(regex, false);
                Require(matchCase!.IsEffectivelyEnabled && matchCase.IsChecked == true &&
                    whole!.IsEffectivelyEnabled && whole.IsChecked == true, "returning to literal restores both options");
                Search(1);
                Toggle(matchCase!, false);
                Search(1, 3);

                Press(Results()[1]);
                WaitFor(() => vm.IsFileViewerVisible && vm.ActiveInspectorFile is { LineRange: "3", Column: 601 } file &&
                    file.FullPath == path && panel.FindControl<ItemsControl>("FileLines")?.ContainerFromIndex(2) is
                    { IsEffectivelyVisible: true, DataContext: InspectorFileLine { Number: 3, IsTarget: true } target } &&
                    target.Text == indent + "User.Id here", "a real click opens the matching source at column 601");
                Require(vm.VisibleContentResults.Count == 0 && vm.VisibleContentQuery == "" &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && File.ReadAllText(path) == text,
                    "preview revokes the results without editing the source or switching threads");
                Console.WriteLine("Files literal options: [1,2] / [1] / [1,3]; regex [1]; opened long.ts:3:601.");

                Button[] Results() => panel.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("visible-content-result")).ToArray();
                void Press(Button button)
                {
                    WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 &&
                        window.InputHitTest(Center(button, window)) is Visual hit &&
                        (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "the Files button owns its hit point");
                    Click(window, button);
                }
                void Toggle(ToggleButton button, bool expected)
                {
                    var old = vm.VisibleContentResults.FirstOrDefault();
                    Press(button);
                    Require(button.IsChecked == expected && input.Text == "user.id" && string.IsNullOrEmpty(status.Text) &&
                        Results().Length == 0 && vm.VisibleContentResults.Count == 0, "an option change revokes old rows");
                    if (old is null) return;
                    vm.OpenVisibleContentCommand.Execute(old);
                    Pump(60);
                    Require(!vm.OpenVisibleContentCommand.IsRunning && !vm.IsFileViewerVisible && vm.OpenFiles.Count == 0,
                        "an invalidated click cannot open the old match");
                }
                void Search(params int[] expected)
                {
                    Press(submit);
                    WaitFor(() => !vm.FindVisibleContentsCommand.IsRunning && status.Text == expected.Length.ToString() &&
                        Results().Length == expected.Length, "the submitted search renders the expected number of results");
                    var buttons = Results();
                    Require(vm.VisibleContentResults.Select(row => row.LineNumber).SequenceEqual(expected) &&
                        vm.VisibleContentResults.Select((row, index) => row.Path == "long.ts" &&
                            row.MatchRanges is [{ Start: 600, End: 607 }] &&
                            Equals(buttons[index].Content, $"long.ts:{expected[index]}:601") &&
                            ReferenceEquals(buttons[index].CommandParameter, row) && buttons[index].IsEffectivelyEnabled &&
                            ReferenceEquals(buttons[index].Command, vm.OpenVisibleContentCommand)).All(exact => exact),
                        "ordered native rows must retain their exact source coordinates and command targets");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
