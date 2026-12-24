using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen FileBrowserPanel.tsx:306-320 appends the serialized mention at
    // the end of the current composer, keeping its leading boundary. Local
    // cached Files rows only; no attachment, provider or send action.
    internal static void NativeFilesAddConversation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-files-add-conversation", draftA = "Original A draft.", draftB = "Original B draft.\t";
        const string name = "note [v1] %2F.ts", relative = "docs/note [v1] %2F.ts";
        const string expected = "[note &#91;v1&#93; %2F.ts](./docs/note%20%5Bv1%5D%20%252F.ts)";
        const string sentinel = "Unrelated clipboard text";
        const string peerName = "other.txt", peerRelative = "docs/other.txt", peerExpected = "[other.txt](docs/other.txt)";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout space");
        var docs = checkout.CreateSubdirectory("docs");
        var file = Path.Combine(docs.FullName, name);
        var peer = Path.Combine(docs.FullName, peerName);
        File.WriteAllText(file, "const literal = 1;\r\n");
        File.WriteAllText(peer, "ordinary peer\n");
        var original = new[] { file, peer }.ToDictionary(path => path, File.ReadAllBytes);
        Require(ComposerFileLink.SerializeReadableSelection(relative) == expected &&
            ComposerFileLink.SerializeReadableSelection(peerRelative) == peerExpected,
            "the existing composer serialization round-trips brackets, spaces and a literal %2F without changing the file path");
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var a = store.CreateThread(project, "Fixture", "Add conversation A", Selection);
        var b = store.CreateThread(project, "Fixture", "Add conversation B", Selection);
        store.WriteComposerDraft(a.ThreadId, draftA);
        store.WriteComposerDraft(b.ThreadId, draftB);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = a, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(150);
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            vm.SelectInspectorTabCommand.Execute("Files");
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            WaitFor(() => editor.IsEffectivelyVisible && editor.IsEffectivelyEnabled && !editor.IsReadOnly &&
                editor.IsUndoEnabled && editor.Text == draftA && vm.ComposerText == draftA,
                "the exact mounted main editor shows the original writable A draft");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing actual native clipboard.");
            Write(sentinel);
            WaitFor(() => Row("docs") is not null, "actual local Files tree shows docs directory");
            Click(window, Row("docs")!);
            WaitFor(() => Row(relative) is not null && Row(peerRelative) is not null,
                "the actual expanded directory shows both exact local files");
            Require(ReferenceEquals(composer.DataContext, vm) && editor.Focus(), "the current composer owns the real editor");
            editor.CaretIndex = 3;
            editor.SelectionStart = 1;
            editor.SelectionEnd = 3;
            Require(editor.SelectionStart == 1 && editor.SelectionEnd == 3,
                "the actual editor selection is away from the end before opening the Files menu");
            var first = OpenAddToConversation(relative);
            Require(Read() == sentinel && Unchanged(a.ThreadId, draftA, draftB),
                "physical context-menu open neither writes drafts, clipboard, nor opens or sends anything");
            Activate(first.Menu, first.Item);
            RunTimerLoop(); // Drive the existing 400-ms native draft debounce, not merely render pumping.
            WaitFor(() => editor.Text != draftA && vm.ComposerText == editor.Text &&
                observer.ReadComposerDraft(a.ThreadId) == editor.Text, "physical Add to conversation reaches and persists the current main editor");
            var actual = editor.Text!;
            Require(actual.StartsWith(draftA + " ", StringComparison.Ordinal) && actual.EndsWith(' ') &&
                Read() == sentinel && Unchanged(a.ThreadId, actual, draftB),
                "actual append preserves the original draft and changes only the owning draft");
            Console.WriteLine("native Files add conversation preflight: physical owned menu appended to current mounted draft end; source peer clipboard and send unchanged");
            if (actual == draftA + " @" + relative + " ")
                throw new InvalidOperationException("native Files add conversation red: actual appended draft contains raw @relative instead of serialized composer file link");
            Require(actual == draftA + " " + expected + " ",
                "physical Add to conversation appends the exact existing readable composer Markdown with one leading boundary");
            Require(editor.IsFocused && editor.CaretIndex == actual.Length && editor.SelectionStart == actual.Length &&
                editor.SelectionEnd == actual.Length, "the actual editor focuses with its caret at the end of the complete append");
            var modifier = Avalonia.Input.RawInputModifiers.Control;
            window.KeyPress(Key.Z, modifier, PhysicalKey.Z, "z");
            window.KeyRelease(Key.Z, modifier, PhysicalKey.Z, "z");
            RunTimerLoop(); // Drive the existing 400-ms native draft debounce, not merely render pumping.
            WaitFor(() => editor.Text == draftA && vm.ComposerText == draftA &&
                observer.ReadComposerDraft(a.ThreadId) == draftA, "one native undo restores the original owning draft");
            Require(Read() == sentinel && Unchanged(a.ThreadId, draftA, draftB), "undo changes neither peer nor sources nor send");

            var retired = OpenAddToConversation(relative);
            vm.SelectThreadCommand.Execute(b);
            WaitFor(() => vm.ActiveThread?.ThreadId == b.ThreadId && editor.Text == draftB,
                "actual conversation navigation changes the Files and main editor owner");
            if (retired.Menu.IsOpen) retired.Menu.Close();
            WaitFor(() => !retired.Menu.IsOpen && Unchanged(b.ThreadId, draftA, draftB), "the original menu closes on the new owner");
            retired.Item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(120);
            RunTimerLoop(); // Drive the existing 400-ms native draft debounce, not merely render pumping.
            Require(editor.Text == draftB && vm.ComposerText == draftB && Read() == sentinel &&
                Unchanged(b.ThreadId, draftA, draftB), "a late retired menu event cannot append to either draft");

            if (Row(peerRelative) is null)
            {
                WaitFor(() => Row("docs") is not null, "the new local owner shows the directory");
                Click(window, Row("docs")!);
            }
            WaitFor(() => Row(peerRelative) is not null, "the peer's real current row is visible");
            var next = OpenAddToConversation(peerRelative);
            Activate(next.Menu, next.Item);
            RunTimerLoop(); // Drive the existing 400-ms native draft debounce, not merely render pumping.
            var nextExpected = draftB + peerExpected + " ";
            WaitFor(() => editor.Text == nextExpected && vm.ComposerText == nextExpected &&
                observer.ReadComposerDraft(b.ThreadId) == nextExpected,
                "the fresh physical owner appends without adding a redundant boundary after an existing tab");
            Require(editor.IsFocused && editor.CaretIndex == nextExpected.Length && Read() == sentinel &&
                Unchanged(b.ThreadId, draftA, nextExpected), "fresh append keeps the source, first draft, clipboard and send unchanged");
            Console.WriteLine("native Files add conversation accepted: exact physical end append and leading boundary, native caret and undo, retired owner refused, fresh peer whitespace preserved");

            Button? Row(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                button.DataContext is FileTreeNode node && node.RelativePath == path);
            (ContextMenu Menu, MenuItem Item) OpenAddToConversation(string path)
            {
                var row = Row(path) ?? throw new InvalidOperationException("Missing actual Files row " + path);
                row.BringIntoView();
                var point = PointerTarget(row, window);
                window.MouseMove(point); window.MouseDown(point, MouseButton.Right); window.MouseUp(point, MouseButton.Right);
                WaitFor(() => row.ContextMenu is { IsOpen: true }, "physical right-click opens the exact mounted Files context menu");
                var menu = row.ContextMenu!;
                var item = menu.Items.OfType<MenuItem>().Single(value => value.Header is "添加到对话" or "Add to conversation");
                Require(item.Tag is FileTreeNode node && ReferenceEquals(node, row.DataContext) && node.RelativePath == path,
                    "the actual menu action is bound to the exact visible file node");
                return (menu, item);
            }
            void Activate(ContextMenu menu, MenuItem item)
            {
                var popup = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("Missing actual menu popup host.");
                var position = PointerTarget(item, popup);
                popup.MouseMove(position); popup.MouseDown(position, MouseButton.Left); popup.MouseUp(position, MouseButton.Left);
                WaitFor(() => !menu.IsOpen, "physical native menu action closes the popup");
            }
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Write(string value) => clipboard.SetTextAsync(value).GetAwaiter().GetResult();
            bool Unchanged(string current, string expectedA, string expectedB) => original.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                vm.ActiveThread?.ThreadId == current && vm.IsFileTreeVisible && vm.ActiveInspectorFile is null &&
                vm.OpenFiles.Count == 0 && vm.Attachments.Count == 0 && observer.GetThread(a.ThreadId)!.Turns.Count == 0 &&
                observer.GetThread(b.ThreadId)!.Turns.Count == 0 && observer.ReadComposerDraft(a.ThreadId) == expectedA &&
                observer.ReadComposerDraft(b.ThreadId) == expectedB && observer.ReadComposerQueue().Count == 0;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static Point PointerTarget(Control control, TopLevel host)
        {
            Point? owned = null;
            WaitFor(() =>
            {
                if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled ||
                    control.Bounds is not { Width: > 0, Height: > 0 }) return false;
                foreach (var x in new[] { .5, .25, .75 })
                foreach (var y in new[] { .5, .25, .75 })
                    if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), host) is { } at &&
                        host.InputHitTest(at) is Visual hit && (ReferenceEquals(control, hit) || control.IsVisualAncestorOf(hit)))
                    {
                        owned = at;
                        return true;
                    }
                return false;
            }, "actual mounted row/menu popup owns its physical pointer target");
            return owned!.Value;
        }
    }
}
