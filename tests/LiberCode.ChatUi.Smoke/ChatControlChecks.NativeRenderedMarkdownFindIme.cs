using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeRenderedMarkdownFindIme()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "isolated Linux native rendered Markdown Find synthetic composition fixture");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("local").FullName;
        var path = Path.Combine(checkout, "notes.md");
        const string source = "**cu**e\n\ncue\n\ncue\n";
        const string draft = "Keep the existing composer draft.";
        File.WriteAllText(path, source);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:rendered-find-ime", checkout);
        var thread = store.CreateThread("rendered-find-ime", "Fixture", "Rendered Markdown Find composition", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var active = typeof(FindTextBlock).GetProperty("ActiveFindOffset", hidden)!;
        var spans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
        var window = new MainWindow { Width = 1310, Height = 760, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var editor = panel.FindControl<TextBox>("InspectorTextEditor")!;
            var toggle = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
            var host = panel.FindControl<Border>("InspectorMarkdownHost")!;
            var query = panel.FindControl<TextBox>("InspectorMarkdownFind")!;
            var count = panel.FindControl<TextBlock>("InspectorMarkdownFindCount")!;
            FindTextBlock[] Rows() => host.GetVisualDescendants().OfType<FindTextBlock>().ToArray();
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("notes.md", path, null, "", ""));
            WaitFor(() => vm.CanStartInspectorTextEdit && vm.InspectorFileText.Contains("**cu**e", StringComparison.Ordinal),
                "current real local Markdown file admits ordinary clean edit/preview visit");
            Click(window, panel.FindControl<Button>("EditInspectorText")!);
            WaitFor(() => editor.IsEffectivelyVisible && editor.Text == source && toggle.IsEffectivelyVisible,
                "actual editor exposes its ordinary preview toggle");
            Click(window, toggle);
            WaitFor(() => host.IsEffectivelyVisible && !editor.IsEffectivelyVisible && Rows().Length == 3,
                "the actual rendered Markdown has three selectable paragraphs");
            var body = host.Child;
            var file = vm.ActiveInspectorFile;
            Require(file?.FullPath == path && Rows()[1].Focus(), "current actual rendered row owns native input");
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control, "f");
            WaitFor(() => query.IsFocused && query.IsEffectivelyVisible, "actual Mod+F focuses the rendered Markdown query");
            window.KeyTextInput("cue");
            WaitFor(() => At(1), "real query matches all three rendered paragraphs, including split source markup");
            Press(Key.Enter, PhysicalKey.Enter);
            WaitFor(() => At(2), "ordinary raw Enter advances to the second actual rendered match");
            Require(Unchanged(), "ordinary native Find preflight preserves the current source, edit draft, composer draft and turn/queue");
            Console.WriteLine("native rendered Markdown Find IME preflight: actual mounted query 2/3 after raw Enter, current rendered owner and three cue hits");

            // Synthetic TextPresenter preedit is intentional: no external IME
            // service or OS input method is invoked by this deterministic smoke.
            var presenter = query.GetVisualDescendants().OfType<TextPresenter>().Single();
            var enter = ComposeKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
            var enterWrong = At(3);
            Require(enter || enterWrong, "raw candidate Enter either kept match two or demonstrably advanced to match three");
            RestoreMiddle(enterWrong, back: true);

            var shiftEnter = ComposeKey(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            var shiftWrong = At(1);
            Require(shiftEnter || shiftWrong, "raw candidate Shift+Enter either kept match two or demonstrably advanced backward to match one");
            RestoreMiddle(shiftWrong, back: false);

            var escape = ComposeKey(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
            var escapeWrong = !query.IsEffectivelyVisible && string.IsNullOrEmpty(query.Text) &&
                string.IsNullOrEmpty(count.Text) && Rows().All(row => active.GetValue(row) is null &&
                    string.IsNullOrEmpty(row.FindQuery)) && host.IsEffectivelyVisible && !editor.IsEffectivelyVisible;
            Require(escape || escapeWrong, "raw candidate Escape either kept the same query or demonstrably closed its Find only");
            Require(Unchanged(), "candidate keys perform no source, draft or session write");
            if (enterWrong && shiftWrong && escapeWrong)
                throw new InvalidOperationException("native rendered Markdown Find IME red: raw candidate Enter and Shift+Enter navigate and Escape closes the actual query");
            Require(enter && shiftEnter && escape && At(2),
                "synthetic active preedit leaves raw Enter, Shift+Enter and Escape with the query, never stepping or closing");

            Press(Key.Enter, PhysicalKey.Enter);
            WaitFor(() => At(3), "once preedit is cleared ordinary raw Enter still advances");
            Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            WaitFor(() => At(2), "once preedit is cleared ordinary raw Shift+Enter still reverses");
            Press(Key.Escape, PhysicalKey.Escape);
            WaitFor(() => !query.IsEffectivelyVisible && string.IsNullOrEmpty(query.Text) &&
                Rows().All(row => active.GetValue(row) is null && string.IsNullOrEmpty(row.FindQuery)),
                "once preedit is cleared ordinary raw Escape still closes the actual local Find");
            Require(Unchanged(), "existing rendered owner, current editor and independent SQLite remain untouched by navigation");
            Click(window, toggle);
            WaitFor(() => editor.IsEffectivelyVisible && editor.Text == source && vm.InspectorTextDraft == source,
                "return to the actual editor retains the original text exactly");
            Click(window, panel.FindControl<Button>("CancelInspectorTextEdit")!);
            Require(File.ReadAllText(path) == source && observer.ReadComposerDraft(thread.ThreadId) == draft &&
                observer.GetThread(thread.ThreadId) is { Turns.Count: 0 } && observer.ReadComposerQueue().Count == 0,
                "leaving the clean edit/preview does not persist any search text");
            Console.WriteLine("native rendered Markdown Find IME accepted: synthetic preedit preserves actual query and match for raw Enter, Shift+Enter and Escape; ordinary keys and original source/session unchanged");

            bool At(int index)
            {
                var rows = Rows();
                if (!query.IsFocused || query.Text != "cue" || !query.IsEffectivelyVisible ||
                    count.Text != $"{index}/3" || rows.Length != 3 ||
                    rows.Count(row => active.GetValue(row) is int) != 1 ||
                    rows.Any(row => row.FindQuery != "cue" ||
                        !((ValueTuple<int, int>[])spans.Invoke(row, [])!).SequenceEqual([(0, 3)]))) return false;
                var row = rows[index - 1];
                return row.FindQuery == "cue" && active.GetValue(row) is 0 &&
                    ((ValueTuple<int, int>[])spans.Invoke(row, [])!).SequenceEqual([(0, 3)]);
            }
            bool Unchanged() => ReferenceEquals(host.Child, body) && ReferenceEquals(vm.ActiveInspectorFile, file) &&
                host.IsEffectivelyVisible && vm.IsInspectorTextEditing && !editor.IsEffectivelyVisible &&
                vm.InspectorTextDraft == source && File.ReadAllText(path) == source &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.GetThread(thread.ThreadId) is { Turns.Count: 0 } &&
                observer.ReadComposerQueue().Count == 0 && !vm.IsThreadFindOpen;
            bool ComposeKey(Key key, PhysicalKey physical, RawInputModifiers modifiers)
            {
                const string synthetic = "未确定";
                Require(At(2) && ReferenceEquals(query.GetVisualDescendants().OfType<TextPresenter>().Single(), presenter) &&
                    string.IsNullOrEmpty(presenter.PreeditText), "same focused actual query has no prior synthetic composition");
                presenter.PreeditText = synthetic;
                try
                {
                    Require(query.IsFocused && presenter.PreeditText == synthetic && At(2),
                        "actual TextPresenter has synthetic preedit immediately before the physical raw key");
                    Press(key, physical, modifiers);
                    return At(2);
                }
                finally { presenter.PreeditText = ""; }
            }
            void RestoreMiddle(bool moved, bool back)
            {
                if (moved) Press(Key.Enter, PhysicalKey.Enter,
                    back ? RawInputModifiers.Shift : RawInputModifiers.None);
                WaitFor(() => At(2), "actual ordinary key returns to middle match without hidden state");
            }
            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None, string? symbol = null)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol);
                Pump(70);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
