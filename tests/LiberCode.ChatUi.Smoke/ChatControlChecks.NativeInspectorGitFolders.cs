using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorGitFolders()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-files-policy-");
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var root = fixture.CreateSubdirectory("project");
            var archive = root.CreateSubdirectory("archive");
            var inbox = archive.CreateSubdirectory("inbox");
            var path = Path.Combine(inbox.FullName, "note.txt");
            const string original = "ordinary note\n", draft = "private draft\n";
            File.WriteAllText(path, original);
            store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:fixture", root.FullName);
            var thread = store.CreateThread("fixture", "Fixture", "Local notes", Selection);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 810, Height = 630, DataContext = vm, Content = panel };
            window.Show();
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("note.txt", path, null, "", ""));
            Await(() => vm.CanStartInspectorTextEdit && vm.InspectorFileText.Contains("ordinary note", StringComparison.Ordinal),
                "the ordinary note opens in the native file inspector");
            Press(panel.FindControl<Button>("EditInspectorText")!, "Edit");
            var editor = panel.FindControl<TextBox>("InspectorTextEditor")!;
            var status = panel.FindControl<TextBlock>("InspectorTextSaveStatus")!;
            Await(() => editor.IsEffectivelyVisible && editor.Text == original, "native editor captured the original local note");
            // Only dummy markers in a disposable, non-repository folder. The note itself hasn't changed.
            File.WriteAllText(Path.Combine(archive.FullName, "HEAD"), "fixture");
            archive.CreateSubdirectory("refs");
            editor.Text = draft;
            Press(panel.FindControl<Button>("SaveInspectorText")!, "Save");
            Await(() => !vm.IsSavingInspectorText && (!vm.IsInspectorTextEditing ||
                status.Text?.Contains("draft", StringComparison.OrdinalIgnoreCase) == true ||
                status.Text?.Contains("草稿", StringComparison.Ordinal) == true), "the save reaches a visible outcome");
            Require(File.ReadAllText(path) == original && editor.IsEffectivelyVisible && editor.Text == draft &&
                status.IsEffectivelyVisible && vm.InspectorTextDraft == draft && inbox.EnumerateFiles().Count() == 1,
                "the native editor preserves the note and draft when its folder becomes Git-managed");
            Press(panel.FindControl<Button>("CancelInspectorTextEdit")!, "discard the editor draft");
            Await(() => !vm.IsInspectorTextEditing, "the declined edit is explicitly discarded");
            var back = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.BackToInspectorFileTreeCommand));
            Press(back, "return to Files");
            Press(panel.FindControl<Button>("OpenWorkspaceTextCreationButton")!, "open the Files creation form");
            var name = panel.FindControl<TextBox>("WorkspaceTextCreationPath")!;
            var contents = panel.FindControl<TextBox>("WorkspaceTextCreationContents")!;
            var confirm = panel.FindControl<Button>("WorkspaceTextCreationSave")!;
            var feedback = panel.FindControl<TextBlock>("WorkspaceTextCreationFeedback")!;
            Await(() => vm.IsWorkspaceTextCreationOpen && name.IsEffectivelyVisible && contents.IsEffectivelyVisible &&
                name.Bounds.Width > 0 && contents.Bounds.Width > 0, "the real Files creation form is open");
            const string refused = "archive/inbox/new.txt";
            name.Text = refused;
            contents.Text = draft;
            Confirm(refused);
            Await(() => !vm.IsCreatingWorkspaceText && feedback.IsEffectivelyVisible && feedback.Text == vm.WorkspaceTextCreationFeedback &&
                feedback.Text is "无法在当前工作区新建此文件。" or "Could not create this file in the current workspace.",
                "creation in a managed folder gives the precise workspace refusal");
            Require(vm.IsWorkspaceTextCreationOpen && name.Text == refused && vm.NewWorkspaceTextPath == refused &&
                contents.Text == draft && vm.NewWorkspaceTextContents == draft && File.ReadAllText(path) == original &&
                !File.Exists(Path.Combine(inbox.FullName, "new.txt")) && inbox.EnumerateFileSystemInfos().Count() == 1,
                "refusal leaves the creation form, draft and original folder intact");
            var docs = root.CreateSubdirectory("docs");
            File.WriteAllText(Path.Combine(docs.FullName, "HEAD"), "chapter heading");
            File.WriteAllText(Path.Combine(docs.FullName, "refs"), "bibliography");
            const string allowed = "docs/.github/new.txt";
            name.Text = allowed;
            Confirm(allowed);
            var sibling = Path.Combine(docs.FullName, ".github", "new.txt");
            Await(() => vm.ActiveInspectorFile?.FullPath == sibling && vm.IsFileViewerVisible,
                "the same form accepts a normal sibling and opens the created note");
            Require(File.ReadAllText(sibling) == draft && File.ReadAllText(path) == original &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0, "only the intended sibling changes; nothing is sent");

            void Confirm(string relative)
            {
                Await(() => vm.IsWorkspaceTextCreationOpen && vm.NewWorkspaceTextPath == relative &&
                    vm.NewWorkspaceTextContents == draft && name.Text == relative && contents.Text == draft,
                    "both creation fields bind before submitting " + relative);
                Press(confirm, "submit " + relative);
            }

            void Press(Button button, string action)
            {
                Await(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                    window.InputHitTest(Center(button, window)) is Avalonia.Visual hit &&
                    (hit == button || button.IsVisualAncestorOf(hit)), "live pointer target: " + action);
                Click(window, button);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            store?.Dispose();
            fixture.Delete(recursive: true);
        }

        static void Await(Func<bool> ready, string reason)
        {
            for (var tick = 0; tick < 300 && !ready(); tick++) Pump(20);
            Require(ready(), reason);
        }
    }
}
