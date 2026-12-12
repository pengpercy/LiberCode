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
    internal static void NativeInspectorEditorFind()
    {
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("local-source").FullName;
        var path = Path.Combine(checkout, "server.ts");
        const string source = "const server = 1;\n";
        File.WriteAllText(path, source);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("project.location:editor-find-fixture", checkout);
        var conversation = store.CreateThread("editor-find-fixture", "Fixture", "Local source", Selection);
        var workspace = new MainWindowViewModel(store) { ActiveThread = conversation };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(workspace.Settings, null);
        var window = new MainWindow { Width = 1150, Height = 760, DataContext = workspace };
        window.Show();
        try
        {
            workspace.OpenFileInRightPanelCommand.Execute(new InlineFileReference("server.ts", path, null, "", ""));
            Await(() => workspace.CanStartInspectorTextEdit && workspace.InspectorFileText.Contains("const server", StringComparison.Ordinal),
                "the actual project Files surface loads the temporary TypeScript source");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var editor = panel.FindControl<TextBox>("InspectorTextEditor")!;
            Click(window, panel.FindControl<Button>("EditInspectorText")!);
            Await(() => editor.IsEffectivelyVisible && editor.Text == source && workspace.IsFilesTab,
                "the actual editable Files preview is attached to the native window");
            Require(editor.Focus() && editor.IsFocused, "the current source editor owns native keyboard focus");
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 0;
            window.KeyTextInput("x");
            Pump(36);
            Require(editor.Text == "x" + source, "real typing edits the active local source before Find");
            Press(Key.F, PhysicalKey.F, "f", OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
            var search = panel.FindControl<TextBox>("InspectorEditorFind");
            Require(search is { IsFocused: true, IsEffectivelyVisible: true } &&
                    panel.FindControl<TextBox>("FileTreeSearchField") is { IsFocused: false } &&
                    !workspace.IsThreadFindOpen,
                "native Mod+F hands focus to the current file editor's own query, not Files-tree or thread search");
            window.KeyTextInput("server");
            Pump(35);
            Require(search!.Text == "server" && editor.Text == "x" + source,
                "typing in source Find changes only the search query, never the source draft");
            panel.Focus();
            Await(() => editor.IsFocused,
                "refocusing the native Files panel transfers focus into the mounted source editor");
            window.KeyTextInput("ab");
            Pump(40);
            Require(editor.Text == "xab" + source && editor.IsFocused && search.Text == "server",
                "native typing after panel refocus extends the same file while preserving its find query");
            Require(store.GetThread(conversation.ThreadId)!.Turns.Count == 0,
                "local source focus and search never send or enqueue a conversation prompt");
            Press(Key.F, PhysicalKey.F, "f", OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
            Press(Key.Enter, PhysicalKey.Enter, "\r", RawInputModifiers.None);
            Require(editor.IsFocused && editor.Text![Math.Min(editor.SelectionStart, editor.SelectionEnd)..
                    Math.Max(editor.SelectionStart, editor.SelectionEnd)] == "server",
                "Enter in native source Find selects the matching local draft text");
            Click(window, panel.FindControl<Button>("CancelInspectorTextEdit")!, settleMs: 0);
            Require(!search.IsEffectivelyVisible,
                "when this editing visit ends its local source Find closes");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, []);
        }

        void Press(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physical, symbol);
            window.KeyRelease(key, modifiers, physical, symbol);
            Pump(75);
        }

        static void Await(Func<bool> ready, string reason)
        {
            for (var tick = 0; tick < 150 && !ready(); tick++) Pump(20);
            Require(ready(), reason);
        }
    }

    private sealed class TempInspectorFindDirectory : IDisposable
    {
        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("libercode-editor-find-");
        public void Dispose() => Root.Delete(recursive: true);
    }
}
