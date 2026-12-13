using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeUpdateInspectorGuard()
    {
        // Read the same admission check used before preparation and again before handoff.
        // Never call an installer, open a package, or request application shutdown.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var admission = typeof(MainWindowViewModel).GetProperty("HasWorkBlockingUpdate", hidden)!;
        var fixture = Directory.CreateTempSubdirectory("libercode-update-file-");
        try
        {
            var root = fixture.CreateSubdirectory("workspace").FullName;
            var path = Path.Combine(root, "note.txt");
            File.WriteAllText(path, "original");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "test.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:local", root);
            var thread = store.CreateThread("local", "Fixture", "Update admission", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            bool Blocked() => (bool)admission.GetValue(vm)!;
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 810, Height = 585, DataContext = vm, Content = panel };
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writes = new List<string>();
            var results = new List<WorkspaceTextSaveOutcome>();
            try
            {
                window.Show();
                window.Activate();
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("note.txt", path, null, "", ""));
                var edit = panel.FindControl<Button>("EditInspectorText")!;
                Wait(() => vm.CanStartInspectorTextEdit && edit.IsEffectivelyVisible && edit.Bounds.Width > 0 &&
                    window.InputHitTest(Center(edit, window)) is Visual hit && (hit == edit || edit.IsVisualAncestorOf(hit)),
                    "the real inspector offers the temporary file for editing");
                Click(window, edit);
                var editor = panel.FindControl<TextBox>("InspectorTextEditor")!;
                Wait(() => editor.IsEffectivelyVisible && editor.Text == "original", "the native editor has its initial snapshot");
                Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = Write;
                typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(vm, writer);
                Require(!Blocked(), "opening an unchanged file does not block an update");

                Type("first");
                Require(writes.Count == 0 && !vm.IsSavingInspectorText, "the draft is inside the autosave debounce");
                Require(Blocked(), "a pending local edit must block update restart before the first write");
                Wait(() => vm.IsSavingInspectorText && writes.Count == 1, "the first autosave is held");
                Type("original");
                Require(vm.IsSavingInspectorText && Blocked() && File.ReadAllText(path) == "original",
                    "an active write still blocks restart even when the draft matches the old snapshot");
                release.SetResult();
                Wait(() => !vm.IsSavingInspectorText && results.Count == 2, "the newer draft also reaches disk");
                Require(!Blocked() && vm.IsInspectorTextEditing && writes.SequenceEqual(new[] { "first", "original" }) &&
                    results.All(result => result == WorkspaceTextSaveOutcome.Saved) && File.ReadAllText(path) == "original",
                    "after both real writes a clean open editor permits updates again");

                Type("mine");
                File.WriteAllText(path, "external");
                Wait(() => !vm.IsSavingInspectorText && results.Count == 3, "the conflicting autosave settles");
                Require(results[^1] == WorkspaceTextSaveOutcome.Changed && Blocked() && editor.IsEffectivelyVisible &&
                    editor.Text == "mine" && File.ReadAllText(path) == "external",
                    "a conflict keeps restart blocked without overwriting the external revision or discarding the draft");
                Click(window, panel.FindControl<Button>("CancelInspectorTextEdit")!);
                Require(!vm.IsInspectorTextEditing && !Blocked() && writes.Count == 3 && File.ReadAllText(path) == "external",
                    "explicit discard releases the guard without another write");

                void Type(string text)
                {
                    Require(editor.Focus(), "the editable note accepts keyboard focus");
                    editor.SelectAll();
                    window.KeyTextInput(text);
                    Pump(20);
                    Require(vm.InspectorTextDraft == text, "the editor owns the latest typed text");
                }
            }
            finally
            {
                release.TrySetResult();
                if (vm.IsInspectorTextEditing && !vm.IsSavingInspectorText) vm.CancelInspectorTextEditCommand.Execute(null);
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            async Task<WorkspaceTextSaveOutcome> Write(WorkspaceTextSnapshot snapshot, string text, CancellationToken token)
            {
                writes.Add(text);
                await release.Task.WaitAsync(token);
                var result = await WorkspaceTextEdit.SaveAsync(snapshot, text, token);
                results.Add(result);
                return result;
            }
        }
        finally { fixture.Delete(recursive: true); }

        static void Wait(Func<bool> ready, string reason)
        {
            for (var tick = 0; tick < 350 && !ready(); tick++) Pump(20);
            Require(ready(), reason);
        }
    }
}
