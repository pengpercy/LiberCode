using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorExternalReloadUndo()
    {
        // Frozen T3 FilePreviewPanel.browser.test.tsx:331, native same-mounted editor plus real file notification.
        var fixture = Directory.CreateTempSubdirectory("libercode-inspector-external-reload-undo-");
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var checkout = fixture.CreateSubdirectory("local-source").FullName;
            var path = Path.Combine(checkout, "server.ts");
            const string original = "const server = 1;\n";
            const string updated = "const server = 2;\n";
            File.WriteAllText(path, original);
            store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            store.WriteSetting("project.location:undo-fixture", checkout);
            var conversation = store.CreateThread("undo-fixture", "Fixture", "Reload source", Selection);
            workspace = new MainWindowViewModel(store) { ActiveThread = conversation };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var inspector = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 810, Height = 585, DataContext = workspace, Content = inspector };
            window.Show();
            workspace.OpenFileInRightPanelCommand.Execute(new InlineFileReference("server.ts", path, null, "", ""));
            Await(() => workspace.InspectorFileText.Contains(original.TrimEnd(), StringComparison.Ordinal) && workspace.CanStartInspectorTextEdit,
                "the real native preview loads an editable temporary local source file");
            var edit = inspector.FindControl<Button>("EditInspectorText")!;
            var editor = inspector.FindControl<TextBox>("InspectorTextEditor")!;
            Click(window, edit);
            Await(() => editor.IsEffectivelyVisible && editor.Text == original, "the actual native editor opens the first disk revision");
            Require(editor.Focus(), "the actual native source text box takes focus");
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 0;
            window.KeyTextInput("x");
            Pump(70);
            Require(editor.Text == "x" + original && editor.CanUndo, "native typed content leaves an old undo record");
            Await(() => File.ReadAllText(path) == "x" + original && !workspace.IsSavingInspectorText,
                "autosave leaves the native editor mounted with stable disk bytes and a prior undo entry");
            Require(editor.CanUndo, "a successful same-visit save does not erase ordinary native undo");
            File.WriteAllText(path, updated);
            Await(() => workspace.IsInspectorTextEditing && editor.IsEffectivelyVisible && editor.Text == updated &&
                ReferenceEquals(inspector.FindControl<TextBox>("InspectorTextEditor"), editor),
                "W1042 red: the real mounted clean editor must receive the external file revision without a Reload command.");
            Require(editor.Focus(), "the reloaded editor receives the native Undo gesture");
            Undo();
            Require(editor.Text == updated && workspace.InspectorTextDraft == updated && File.ReadAllText(path) == updated,
                "native Mod+Z cannot restore any old source revision over externally reloaded bytes");

            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 0;
            window.KeyTextInput("y");
            Pump(55);
            Require(editor.Text == "y" + updated && editor.CanUndo, "ordinary typing still records an undo in the new editing visit");
            Undo();
            Require(editor.Text == updated && workspace.InspectorTextDraft == updated && File.ReadAllText(path) == updated &&
                store.GetThread(conversation.ThreadId)!.Turns.Count == 0,
                "native undo still works locally on the reloaded revision without changing the file or conversation");
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 0;
            window.KeyTextInput("unsaved ");
            var pending = "unsaved " + updated;
            Require(editor.Text == pending && workspace.InspectorTextDraft == pending,
                "actual native typing has a distinct dirty draft before the external write");
            const string third = "const server = 3;\n";
            File.WriteAllText(path, third);
            Await(() => workspace.InspectorTextSaveStatus is
                    "磁盘上的文件已变更，未覆盖。你的草稿仍在编辑器中。" or
                    "The file changed on disk and was not overwritten. Your draft is still in the editor.",
                "dirty native draft and actual disk write take the existing non-overwriting conflict route");
            Require(workspace.IsInspectorTextEditing && ReferenceEquals(inspector.FindControl<TextBox>("InspectorTextEditor"), editor) &&
                editor.Text == pending && workspace.InspectorTextDraft == pending && File.ReadAllText(path) == third &&
                store.GetThread(conversation.ThreadId)!.Turns.Count == 0,
                "external notifications never replace a dirty draft or write its source after conflict");
            Console.WriteLine("Native inspector external reload: mounted clean revision, fresh undo, preserved dirty conflict.");
            Click(window, inspector.FindControl<Button>("CancelInspectorTextEdit")!, settleMs: 0);

            // Frozen :361–383 is an independent clean reload. Keep the previous
            // dirty-conflict fixture separate and allow the real writer if called.
            var mixedPath = Path.Combine(Directory.CreateDirectory(Path.Combine(checkout, "mixed")).FullName, "server.ts");
            const string mixed = "const server = 2;\r\nconst port = 3;\n";
            var expectedBytes = Encoding.UTF8.GetBytes(mixed);
            File.WriteAllBytes(mixedPath, Encoding.UTF8.GetBytes(original));
            var writerField = typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!;
            var realWriter = (Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>>)
                writerField.GetValue(workspace)!;
            var writeAttempts = 0;
            Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> observedWriter =
                (snapshot, text, token) =>
                {
                    Interlocked.Increment(ref writeAttempts);
                    return realWriter(snapshot, text, token);
                };
            writerField.SetValue(workspace, observedWriter);
            workspace.OpenFileInRightPanelCommand.Execute(new InlineFileReference("server.ts", mixedPath, null, "", ""));
            Await(() => workspace.ActiveInspectorFile?.FullPath == mixedPath && workspace.CanStartInspectorTextEdit &&
                workspace.InspectorFileText.Contains(original.TrimEnd(), StringComparison.Ordinal),
                "the independent mixed-newline fixture opens the initial LF disk revision");
            Click(window, edit);
            Await(() => editor.IsEffectivelyVisible && editor.Text == original,
                "the real native editor is showing the initial LF fixture");
            var revision = workspace.InspectorTextReloadVersion;
            File.WriteAllBytes(mixedPath, expectedBytes); // Same-file in-place external write.
            Await(() => workspace.InspectorTextReloadVersion > revision && workspace.IsInspectorTextEditing &&
                ReferenceEquals(inspector.FindControl<TextBox>("InspectorTextEditor"), editor) &&
                editor.IsEffectivelyVisible && editor.Text?.Replace("\r\n", "\n", StringComparison.Ordinal) ==
                    "const server = 2;\nconst port = 3;\n",
                "mixed-newline reload: the same mounted editor displays both new lines from disk");
            var autosaveDelay = (TimeSpan)typeof(MainWindowViewModel)
                .GetField("InspectorAutosaveDelay", hidden | BindingFlags.Static)!.GetValue(null)!;
            Pump((int)autosaveDelay.TotalMilliseconds + 180);
            Require(Volatile.Read(ref writeAttempts) == 0 && !workspace.IsSavingInspectorText &&
                File.ReadAllBytes(mixedPath).SequenceEqual(expectedBytes),
                "mixed-newline reload never attempts an app write after an autosave interval and preserves every original byte");
            Console.WriteLine("Native inspector mixed-newline reload: two rendered lines, no application write, exact CRLF/LF bytes.");
            Click(window, inspector.FindControl<Button>("CancelInspectorTextEdit")!, settleMs: 0);
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            store?.Dispose();
            fixture.Delete(recursive: true);
        }

        void Undo()
        {
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window!.KeyPress(Key.Z, modifier, PhysicalKey.Z, "z");
            window.KeyRelease(Key.Z, modifier, PhysicalKey.Z, "z");
            Pump(80);
        }

        static void Await(Func<bool> ready, string reason)
        {
            for (var tick = 0; tick < 260 && !ready(); tick++) Pump(20);
            Require(ready(), reason);
        }
    }
}
