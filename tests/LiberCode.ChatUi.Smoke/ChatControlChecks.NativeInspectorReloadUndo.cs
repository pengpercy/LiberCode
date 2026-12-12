using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorReloadUndo()
    {
        // Frozen T3 FilePreviewPanel.browser.test.tsx:331, native edit/reload.
        var fixture = Directory.CreateTempSubdirectory("libercode-inspector-reload-undo-");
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
            var reload = inspector.FindControl<Button>("ReloadInspectorText");
            Require(reload is { IsEffectivelyVisible: true, IsEnabled: true },
                "the active clean native editor has a same-mounted disk reload action");
            Click(window, reload!);
            Await(() => workspace.IsInspectorTextEditing && editor.IsEffectivelyVisible && editor.Text == updated &&
                ReferenceEquals(inspector.FindControl<TextBox>("InspectorTextEditor"), editor),
                "reload delivers new disk bytes without closing, replacing or clearing the actual native editor");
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
            window.KeyTextInput("unsaved ");
            Pump(45);
            File.WriteAllText(path, "const server = 3;\n");
            Require(reload is { IsEnabled: false } && workspace.IsInspectorTextEditing &&
                editor.Text is { } dirty && dirty.Contains("unsaved", StringComparison.Ordinal) && dirty.Contains(updated.TrimEnd(), StringComparison.Ordinal),
                "an externally changed file cannot silently replace a dirty native draft through Reload");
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
            for (var tick = 0; tick < 150 && !ready(); tick++) Pump(20);
            Require(ready(), reason);
        }
    }
}
