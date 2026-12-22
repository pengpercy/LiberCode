using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeRenderedMarkdownFind()
    {
        // Frozen RenderedMarkdownFind.logic.test.ts:46 and :13, exercised through the native window.
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("local").FullName;
        var path = Path.Combine(checkout, "notes.md");
        const string initial = "**cu**e\n\ncue\n\ncue\n";
        File.WriteAllText(path, initial);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("project.location:rendered-find", checkout);
        var conversation = store.CreateThread("rendered-find", "Fixture", "Local Markdown", Selection);
        var workspace = new MainWindowViewModel(store) { ActiveThread = conversation };
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
        var writes = 0;
        Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = (_, _, _) =>
        {
            Interlocked.Increment(ref writes);
            return Task.FromResult(WorkspaceTextSaveOutcome.Unavailable);
        };
        typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(workspace, writer);
        var window = new MainWindow { Width = 1310, Height = 760, DataContext = workspace };
        window.Show();
        try
        {
            workspace.OpenFileInRightPanelCommand.Execute(new InlineFileReference("notes.md", path, null, "", ""));
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var editor = panel.FindControl<TextBox>("InspectorTextEditor")!;
            var toggle = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
            var reload = panel.FindControl<Button>("ReloadInspectorText")!;
            var host = panel.FindControl<Border>("InspectorMarkdownHost")!;
            var viewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            FindTextBlock[] Rows() => host.GetVisualDescendants().OfType<FindTextBlock>().ToArray();
            Await(() => workspace.CanStartInspectorTextEdit && workspace.InspectorFileText.Contains("**cu**e", StringComparison.Ordinal),
                "Files opens a complete local Markdown file");
            Click(window, panel.FindControl<Button>("EditInspectorText")!);
            Await(() => editor.IsEffectivelyVisible && editor.Text == initial && toggle.IsEffectivelyVisible,
                "the real editable Markdown visit exposes the preview toggle");
            Click(window, toggle);
            Await(() => host.IsEffectivelyVisible && !editor.IsEffectivelyVisible && Rows().Length == 3,
                "the displayed Markdown has three selectable paragraphs");
            Require(Rows()[1].Focus() && Rows()[1].IsFocused, "the rendered second paragraph owns input before native Find");
            Press(Key.F, PhysicalKey.F, "f", primary);
            var query = panel.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(t => t.IsFocused && t.IsEffectivelyVisible)!;
            Require(query is not null && query != editor && query != panel.FindControl<TextBox>("FileTreeSearchField") &&
                    !workspace.IsThreadFindOpen && !editor.IsEffectivelyVisible && host.IsEffectivelyVisible,
                "Mod+F from rendered Markdown must focus a file-local Find without leaving the preview");
            window.KeyTextInput("cue");
            var indicator = panel.FindControl<TextBlock>("InspectorMarkdownFindCount")!;
            var active = typeof(FindTextBlock).GetProperty("ActiveFindOffset", hidden)!;
            Match("1/3", 0, 0); // source has only two literal hits; **cu**e contributes one rendered hit
            Step(false);
            Match("2/3", 1, 0);

            var previous = panel.FindControl<Button>("InspectorMarkdownFindPrevious");
            var next = panel.FindControl<Button>("InspectorMarkdownFindNext");
            Require(previous is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
                next is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "native rendered Markdown Find pointer red: a query with multiple matches has visible previous and next controls");
            query!.SelectionStart = 0;
            query.SelectionEnd = 2;
            PointerStep(previous!, "1/3", 0);
            PointerStep(previous!, "3/3", 2);
            PointerStep(next!, "1/3", 0);
            PointerStep(next!, "2/3", 1);

            Press(Key.Tab, PhysicalKey.Tab, "\t", RawInputModifiers.None);
            Await(() => previous!.IsFocused || next!.IsFocused,
                "real Tab moves from the search field to a rendered Find navigation arrow");
            Press(Key.F, PhysicalKey.F, "f", primary);
            Await(() => query.IsFocused && query.Text == "cue" && !workspace.IsThreadFindOpen,
                "Mod+F from the focused arrow returns to the file-local query, not conversation Find");
            Match("2/3", 1, 0);

            Reload("**cu**e\n\nno match here\n\ncue\n");
            Match("2/2", 2, 0);
            Reload(initial);
            Match("3/3", 2, 0); // inserting a match above does not move the active row
            FocusFind();
            Step(true);
            Match("2/3", 1, 0);
            Reload("cue\n");
            Match("1/1", 0, 0);
            FocusFind();
            PointerStep(previous!, "1/1", 0);
            PointerStep(next!, "1/1", 0);

            var sparse = "cue cue\n\nno match here\n\n" + string.Join(" ", Enumerable.Repeat("cue", 3000)) + "\n";
            Reload(sparse);
            Match("1/3002", 0, 0);
            Require(previous!.IsEffectivelyEnabled && next!.IsEffectivelyEnabled,
                "the pointer controls remain enabled when an actual reload brings back multiple matches");
            FocusFind();
            Step(true);
            Match("3002/3002", 2, 2999 * 4);
            Await(() => viewport.Offset.Y > 0 && viewport.Extent.Height - viewport.Viewport.Height - viewport.Offset.Y < 70,
                "the last occurrence is revealed even far below the fold");
            Step(false);
            Match("1/3002", 0, 0);
            Await(() => viewport.Offset.Y < 150, "wrapping to the first occurrence scrolls back to the first paragraph");
            Step(false);
            Match("2/3002", 0, 4);
            Step(false);
            Match("3/3002", 2, 0);
            Step(true);
            Match("2/3002", 0, 4);
            Step(true);
            Match("1/3002", 0, 0);
            Require(query!.IsFocused && query.Text == "cue", "navigation keeps the rendered query focused and unchanged");
            query.SelectAll();
            window.KeyTextInput("absent");
            Await(() => indicator.Text == "0/0" && Rows().All(row => active.GetValue(row) is null),
                "a replaced query clears the old active mark");
            AssertNavigationDisabled("no matches disable both rendered Find pointer controls");
            Require(query.IsFocused && query.Text == "absent", "the actual query remains focused and unmodified with no matches");
            Press(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
            Require(!query.IsEffectivelyVisible && Rows().All(row => string.IsNullOrEmpty(row.FindQuery)) && host.IsEffectivelyVisible,
                "Escape only closes rendered Find and clears its highlights");
            Click(window, toggle);
            Pump(550);
            Require(editor.IsEffectivelyVisible && editor.Text == sparse && !panel.FindControl<TextBox>("InspectorEditorFind")!.IsVisible &&
                    workspace.InspectorTextDraft == sparse && File.ReadAllText(path) == sparse && writes == 0 &&
                    store.GetThread(conversation.ThreadId)!.Turns.Count == 0,
                "source Find stays separate; searching or reloading never edits, autosaves or sends");
            Click(window, panel.FindControl<Button>("CancelInspectorTextEdit")!, settleMs: 0);

            void FocusFind()
            {
                Require(toggle.Focus(), "the preview toolbar is still available after reload");
                Press(Key.F, PhysicalKey.F, "f", primary);
                Require(query!.IsFocused && query.Text == "cue", "Mod+F returns to the existing rendered query");
            }

            void Step(bool back) =>
                Press(Key.Enter, PhysicalKey.Enter, "\r", back ? RawInputModifiers.Shift : RawInputModifiers.None);

            void PointerStep(Button action, string label, int row)
            {
                Await(() => action.IsEffectivelyEnabled && action.Bounds is { Width: > 0, Height: > 0 } &&
                    window.InputHitTest(Center(action, window)) is Visual hit && (ReferenceEquals(hit, action) || action.IsVisualAncestorOf(hit)),
                    "the measured native Find control is the actual target of the pointer click");
                Require(query!.IsFocused, "the rendered query owns focus before clicking a navigation arrow");
                var selection = (query.SelectionStart, query.SelectionEnd);
                Click(window, action);
                Match(label, row, 0);
                Require(query.IsFocused && query.Text == "cue" && (query.SelectionStart, query.SelectionEnd) == selection,
                    "the native pointer step keeps the same query text, focus and selection");
            }

            void AssertNavigationDisabled(string reason) => Await(() =>
                previous is { IsEffectivelyVisible: true, IsEffectivelyEnabled: false } &&
                next is { IsEffectivelyVisible: true, IsEffectivelyEnabled: false }, reason);

            void Reload(string text)
            {
                var old = host.Child;
                File.WriteAllText(path, text);
                Await(() => reload.IsEffectivelyEnabled && workspace.CanReloadInspectorText, "the current visit is clean");
                Click(window, reload);
                Await(() => workspace.InspectorTextDraft == text && host.Child is MarkdownBody && host.Child != old &&
                    host.IsEffectivelyVisible && query!.IsEffectivelyVisible && workspace.CanReloadInspectorText,
                    "same-panel Reload replaces the displayed body while preserving its Find control");
                Require(writes == 0 && File.ReadAllText(path) == text, "the external revision remains untouched");
            }

            void Match(string label, int row, int offset)
            {
                Await(() => indicator.IsEffectivelyVisible && indicator.Text == label && Rows().Length > row &&
                    Rows().Count(r => active.GetValue(r) is int) == 1 && active.GetValue(Rows()[row]) is int actual &&
                    actual == offset && Rows()[row].FindQuery == "cue", $"rendered Find {label} marks row {row}, offset {offset}");
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
        }

        void Press(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physical, symbol);
            window.KeyRelease(key, modifiers, physical, symbol);
            Pump(85);
        }

        static void Await(Func<bool> ready, string reason)
        {
            for (var tick = 0; tick < 180 && !ready(); tick++) Pump(20);
            Require(ready(), reason);
        }
    }
}
