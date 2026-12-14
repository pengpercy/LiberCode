using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.Controls;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeMarkdownTaskRebind()
    {
        // ChatMarkdown.browser.test.tsx:606–634. Only the complete, editable Files surface supplies onTaskListChange.
        const string initial = "- [ ] First\n- [ ] Second";
        const string longer = "- [ ] A longer first task\n- [ ] Second";
        const string edited = "- [ ] A longer first task\n- [x] Second";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var folder = Directory.CreateTempSubdirectory("libercode-markdown-task-rebind-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var root = folder.CreateSubdirectory("project").FullName;
            var path = Path.Combine(root, "tasks.md");
            var other = Path.Combine(root, "other.md");
            File.WriteAllText(path, initial);
            File.WriteAllText(other, longer);
            using var store = new SqliteOrchestrationEngine(Path.Combine(folder.FullName, "state.db"));
            store.WriteSetting("project.location:tasks", root);
            var thread = store.CreateThread("tasks", "Fixture", "Tasks", Selection);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var writes = new List<(string Path, string Before, string After)>();
            Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer =
                (snapshot, text, token) =>
                {
                    writes.Add((snapshot.FilePath, snapshot.Text, text));
                    return WorkspaceTextEdit.SaveAsync(snapshot, text, token);
                };
            typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(vm, writer);
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 850, Height = 585, Content = panel, DataContext = vm };
            window.Show();
            var host = panel.FindControl<Border>("InspectorMarkdownHost")!;
            var reload = panel.FindControl<Button>("ReloadInspectorText")!;
            Open(path, initial);
            var original = Boxes()[1];
            var previousFirst = Boxes()[0];
            File.WriteAllText(path, longer);
            Reload(longer);
            Require(ReferenceEquals(Boxes()[1], original), "the unchanged second checkbox survives a longer first task");
            Require(!ReferenceEquals(Boxes()[0], previousFirst) && original.IsChecked == false &&
                AutomationProperties.GetName(Boxes()[0]) == "A longer first task" && writes.Count == 0,
                "reload only carries forward an unchanged task and performs no edit");

            var clicks = 0;
            original.Click += (_, _) => clicks++;
            Press(original);
            WaitFor(() => vm.CanReloadInspectorText && writes.Count == 1 && File.ReadAllText(path) == edited,
                "the new marker position is saved through the ordinary guarded writer");
            Require(clicks == 1 && vm.InspectorTextDraft == edited && writes.Single() == (path, longer, edited) &&
                ReferenceEquals(Boxes()[1], original) && original.IsChecked == true && Boxes()[0].IsChecked == false,
                "one real click on the original checkbox updates only the current second task");
            File.WriteAllText(path, longer);
            Reload(longer);
            Require(ReferenceEquals(Boxes()[1], original) && original.IsChecked == false && clicks == 1,
                "the same task reflects the externally cleared marker without a synthetic click");

            // An external atomic replacement is not this editor's own successful save.
            var replacement = Path.Combine(root, "replacement.md");
            File.WriteAllText(replacement, longer);
            File.Move(replacement, path, overwrite: true);
            Reload(longer);
            Require(!ReferenceEquals(Boxes()[1], original), "a replacement file at the same path retires old task controls");
            var pressed = Boxes()[1];
            WaitFor(() => Hit(pressed), "a live second task is available for pointer capture");
            var point = Center(pressed, window);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            try
            {
                Require(pressed.IsPressed, "the pointer press is still pending");
                File.WriteAllText(path, initial);
                vm.ReloadInspectorTextFromDiskCommand.Execute(null);
                WaitFor(() => vm.InspectorTextDraft == initial && vm.CanReloadInspectorText && Ready(initial),
                    "the disk revision arrives during the physical press");
                Require(!ReferenceEquals(Boxes()[1], pressed), "a pending press cannot migrate to the refreshed task");
            }
            finally { window.MouseUp(point, MouseButton.Left); }
            WaitFor(() => vm.CanReloadInspectorText && vm.InspectorTextDraft == initial && Boxes()[1].IsChecked == false,
                "release cannot toggle the replacement checkbox");
            File.WriteAllText(path, longer);
            Reload(longer);
            var retired = Boxes()[1];
            Press(panel.FindControl<Button>("CancelInspectorTextEdit")!);
            Open(other, longer);
            Require(!ReferenceEquals(Boxes()[1], retired), "an identical row in a different file has a new owner");
            Pump(600);
            Require(writes.Count == 1 && vm.InspectorTextDraft == longer && File.ReadAllText(path) == longer &&
                File.ReadAllText(other) == longer && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerQueue().Count == 0, "reload, retired pointer release and file changes never save or send");

            CheckBox[] Boxes() => host.GetVisualDescendants().OfType<CheckBox>().Where(b => b.IsEffectivelyVisible).ToArray();
            bool Ready(string text) => host is { IsEffectivelyVisible: true, Child: MarkdownBody body } &&
                body.SourceText == text && Boxes() is [{ IsEnabled: true }, { IsEnabled: true } second] &&
                AutomationProperties.GetName(second) == "Second";
            bool Hit(Button button) => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                window!.InputHitTest(Center(button, window!)) is Avalonia.Visual hit &&
                (hit == button || button.IsVisualAncestorOf(hit));
            void Press(Button button)
            {
                WaitFor(() => Hit(button), "a laid-out task or toolbar button accepts the actual pointer");
                Click(window!, button);
            }
            void Open(string file, string text)
            {
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(file), file, null, "", ""));
                WaitFor(() => vm.CanStartInspectorTextEdit && vm.ActiveInspectorFile?.FullPath == file, "local file is editable");
                Press(panel.FindControl<Button>("EditInspectorText")!);
                WaitFor(() => vm.InspectorTextDraft == text && vm.CanReloadInspectorText, "current complete draft is ready");
                Press(panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!);
                WaitFor(() => Ready(text), "two editable tasks in the real local preview");
            }
            void Reload(string text)
            {
                var previous = host.Child;
                Press(reload);
                WaitFor(() => vm.InspectorTextDraft == text && vm.CanReloadInspectorText && host.Child != previous &&
                    Ready(text), "the same editing visit displays the new complete revision");
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            folder.Delete(recursive: true);
        }
    }
}
