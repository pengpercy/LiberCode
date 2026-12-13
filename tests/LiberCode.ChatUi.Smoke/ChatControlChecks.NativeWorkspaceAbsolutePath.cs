using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorkspaceAbsolutePath()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-relative-");
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            const string file = "cleanup-report.md", draft = "# Edited\n";
            var root = fixture.CreateSubdirectory("project");
            var outside = fixture.CreateSubdirectory("project-other");
            var absolute = Path.Combine(outside.FullName, file);
            File.WriteAllBytes(absolute, "untouched\n"u8.ToArray());
            store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:fixture", root.FullName);
            var thread = store.CreateThread("fixture", "Fixture", "Local report", Selection);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 810, Height = 630, DataContext = vm, Content = panel };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Files");
            Press(panel.FindControl<Button>("OpenWorkspaceTextCreationButton")!);
            var name = panel.FindControl<TextBox>("WorkspaceTextCreationPath")!;
            var contents = panel.FindControl<TextBox>("WorkspaceTextCreationContents")!;
            var save = panel.FindControl<Button>("WorkspaceTextCreationSave")!;
            var feedback = panel.FindControl<TextBlock>("WorkspaceTextCreationFeedback")!;
            Type(name, absolute);
            Type(contents, draft);
            Submit(absolute);
            Await(() => !vm.IsCreatingWorkspaceText && feedback.IsEffectivelyVisible &&
                feedback.Bounds.Height > 0 && !string.IsNullOrEmpty(feedback.Text) &&
                feedback.Text == vm.WorkspaceTextCreationFeedback, "creation shows a visible refusal");
            Require(feedback.Text is "不能使用绝对路径，请输入工作区相对路径。" or
                "Use a workspace-relative path instead of an absolute path.",
                "Files must explain that the absolute destination needs a workspace-relative path");
            Require(vm.IsWorkspaceTextCreationOpen && name.IsEffectivelyVisible && contents.IsEffectivelyVisible &&
                name.Text == absolute && vm.NewWorkspaceTextPath == absolute &&
                contents.Text == draft && vm.NewWorkspaceTextContents == draft &&
                !vm.IsFileViewerVisible && !root.EnumerateFileSystemInfos().Any() && OutsideIntact(),
                "an absolute submission preserves both fields without creating or overwriting either report");

            Type(name, file);
            Submit(file);
            var local = Path.Combine(root.FullName, file);
            Await(() => vm.IsFileViewerVisible && vm.ActiveInspectorFile?.FullPath == local &&
                vm.InspectorFileText.Contains("# Edited", StringComparison.Ordinal),
                "correcting only the path opens the newly created local report");
            Require(!vm.IsWorkspaceTextCreationOpen && vm.WorkspaceTextCreationFeedback.Length == 0 &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                root.EnumerateFileSystemInfos().Count() == 1 && File.ReadAllBytes(local).AsSpan().SequenceEqual("# Edited\n"u8) &&
                OutsideIntact(), "only the current project received the exact UTF-8 draft; nothing was sent");

            bool OutsideIntact() => outside.EnumerateFileSystemInfos().Count() == 1 &&
                File.ReadAllBytes(absolute).AsSpan().SequenceEqual("untouched\n"u8);

            void Type(TextBox field, string text)
            {
                Await(() => field.IsEffectivelyVisible && !field.IsReadOnly && field.Bounds.Width > 0,
                    "the creation field is laid out and editable");
                Require(field.Focus(), "the creation field accepts keyboard input");
                field.SelectAll();
                window.KeyTextInput(text);
                Await(() => field.Text == text, "the real creation field receives the exact text");
            }

            void Submit(string path)
            {
                Await(() => vm.IsWorkspaceTextCreationOpen && vm.NewWorkspaceTextPath == path &&
                    vm.NewWorkspaceTextContents == draft && name.Text == path && contents.Text == draft,
                    "both creation fields bind before submission");
                Press(save);
            }

            void Press(Button button)
            {
                Await(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                    window.InputHitTest(Center(button, window)) is Avalonia.Visual hit &&
                    (hit == button || button.IsVisualAncestorOf(hit)), "live Files pointer target: " + button.Name);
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
