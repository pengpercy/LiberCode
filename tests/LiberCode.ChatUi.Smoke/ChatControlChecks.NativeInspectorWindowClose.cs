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
    internal static void NativeInspectorWindowClose()
    {
        // Frozen fileSaveCoordinator.test.ts:49: closing inside the debounce persists "unsaved" exactly once.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-close-file-");
        try
        {
            Run("save");
            Run("conflict");
            Run("navigate");
            Run("inflight");
        }
        finally { fixture.Delete(recursive: true); }

        void Run(string scenario)
        {
            var folder = fixture.CreateSubdirectory(scenario).FullName;
            var path = Path.Combine(folder, "note.txt");
            File.WriteAllText(path, "original");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, scenario + ".db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:local", folder);
            var first = store.CreateThread("local", "Fixture", "Source", Selection);
            var other = store.CreateThread("local", "Fixture", "Destination", Selection);
            var vm = new MainWindowViewModel(store)
            {
                ActiveThread = first, IsTerminalOpen = false, IsRightPanelOpen = true
            };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1320, Height = 850, DataContext = vm };
            var writes = new List<string>();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closed = new List<string>();
            window.Closed += (_, _) => closed.Add(File.ReadAllText(path));
            try
            {
                window.Show();
                window.Activate();
                Pump(250);
                var panel = window.FindControl<RightPanelTabs>("Inspector")!;
                var edit = panel.FindControl<Button>("EditInspectorText")!;
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("note.txt", path, null, "", ""));
                Wait(() => vm.CanStartInspectorTextEdit && edit.IsEffectivelyVisible && edit.Bounds.Width > 0 &&
                    window.InputHitTest(Center(edit, window)) is Visual hit && (hit == edit || edit.IsVisualAncestorOf(hit)),
                    "the real window offers the temporary source file for editing");
                Click(window, edit);
                var editor = panel.FindControl<TextBox>("InspectorTextEditor")!;
                Wait(() => editor.IsEffectivelyVisible && editor.Text == "original", "native editor loaded the note");
                Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = Write;
                typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(vm, writer);
                Require(editor.Focus(), "the file editor has keyboard focus");
                editor.SelectAll();
                window.KeyTextInput("unsaved");
                Pump(20);
                Require(vm.InspectorTextDraft == "unsaved" && writes.Count == 0 && !vm.IsSavingInspectorText,
                    "the native keystroke is still pending inside the debounce window");
                if (scenario == "inflight") Wait(() => vm.IsSavingInspectorText && writes.Count == 1,
                    "the ordinary autosave reached the owned writer before Close");
                window.Close();
                Require(window.IsVisible && closed.Count == 0 && writes.SequenceEqual(new[] { "unsaved" }) &&
                    vm.IsSavingInspectorText && File.ReadAllText(path) == "original",
                    "closing the actual main window must wait for the unsaved file before desktop cleanup");
                window.Close();
                Require(window.IsVisible && closed.Count == 0 && writes.Count == 1,
                    "another close during the held write joins it without closing early or writing twice");
                if (scenario == "conflict") File.WriteAllText(path, "external");
                if (scenario == "navigate") vm.SelectThreadCommand.Execute(other);
                release.SetResult();
                Wait(() => !vm.IsSavingInspectorText && (scenario switch
                {
                    "save" or "inflight" => closed.Count > 0,
                    "navigate" => vm.ActiveThread?.ThreadId == other.ThreadId,
                    _ => panel.FindControl<TextBlock>("InspectorTextSaveStatus")!.IsEffectivelyVisible
                }), "the held real write settles before the close or the newer navigation");
                Pump(650);
                Require(writes.SequenceEqual(new[] { "unsaved" }) && store.GetThread(first.ThreadId)!.Turns.Count == 0,
                    "the elapsed debounce cannot replay the accepted write or dispatch a conversation turn");
                if (scenario is "save" or "inflight")
                    Require(!window.IsVisible && closed.SequenceEqual(new[] { "unsaved" }) &&
                        File.ReadAllBytes(path).AsSpan().SequenceEqual("unsaved"u8),
                        "Closed observes exactly one complete save of the native draft");
                else if (scenario == "conflict")
                {
                    Require(window.IsVisible && closed.Count == 0 && editor.IsEffectivelyVisible &&
                        editor.Text == "unsaved" && !editor.IsReadOnly && File.ReadAllText(path) == "external",
                        "a conflict keeps the draft visible and the external revision untouched");
                    Click(window, panel.FindControl<Button>("CancelInspectorTextEdit")!);
                }
                else
                    Require(window.IsVisible && closed.Count == 0 && vm.ActiveThread?.ThreadId == other.ThreadId &&
                        File.ReadAllText(path) == "unsaved", "a late save cannot close the newly selected conversation");
                if (closed.Count == 0)
                {
                    window.Close();
                    Require(closed.Count == 1 && writes.Count == 1, "a clean window closes immediately without a new write");
                }
            }
            finally
            {
                release.TrySetResult();
                if (window.IsVisible)
                {
                    if (vm.IsSavingInspectorText) Pump(200);
                    if (vm.IsInspectorTextEditing && !vm.IsSavingInspectorText) vm.CancelInspectorTextEditCommand.Execute(null);
                    window.Close();
                }
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            async Task<WorkspaceTextSaveOutcome> Write(WorkspaceTextSnapshot snapshot, string text, CancellationToken token)
            {
                writes.Add(text);
                await release.Task.WaitAsync(token);
                return await WorkspaceTextEdit.SaveAsync(snapshot, text, token);
            }
        }

        static void Wait(Func<bool> ready, string reason)
        {
            for (var tick = 0; tick < 350 && !ready(); tick++) Pump(20);
            Require(ready(), reason);
        }
    }
}
