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
    // Frozen FileBrowserPanel.tsx:238-240,291-294 copies the same serialized
    // composer file link as composerTrigger.ts:49-53. Local cached Files
    // rows only; no file open, external action or new read authority.
    internal static void NativeFilesCopyMention()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-files-copy-mention", draftA = "Original A draft.", draftB = "Original B draft.";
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
        var a = store.CreateThread(project, "Fixture", "Copy mention A", Selection);
        var b = store.CreateThread(project, "Fixture", "Copy mention B", Selection);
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
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing actual native clipboard.");
            Write(sentinel);
            WaitFor(() => Row("docs") is not null, "actual local Files tree shows docs directory");
            Click(window, Row("docs")!);
            WaitFor(() => Row(relative) is not null && Row(peerRelative) is not null,
                "the actual expanded directory shows both exact local files");
            var first = OpenCopyMention(relative);
            Require(Read() == sentinel && Unchanged(a.ThreadId),
                "physical context-menu open neither copies nor opens files, writes the draft or sends anything");
            Activate(first.Menu, first.Item);
            WaitFor(() => Read() != sentinel, "the actual physical Copy Mention writes a clipboard value");
            var old = Read();
            Require(Unchanged(a.ThreadId), "actual copy changes only the clipboard");
            Console.WriteLine("native Files copy mention preflight: physical owned menu copied exact local special-character row; source and both drafts unchanged");
            if (old == "@" + relative)
                throw new InvalidOperationException("native Files copy mention red: actual clipboard contains raw @relative instead of serialized composer file link");
            Require(old == expected, "physical Copy Mention returns the exact existing readable composer Markdown, including literal percent escaping");

            Write(sentinel);
            var retired = OpenCopyMention(relative);
            // Use the real public conversation selection route for the actual
            // owner change, then simulate only the late retired menu event.
            // All positive clipboard actions are real pointer clicks.
            vm.SelectThreadCommand.Execute(b);
            WaitFor(() => vm.ActiveThread?.ThreadId == b.ThreadId, "actual conversation navigation changes the Files owner visit");
            if (retired.Menu.IsOpen) retired.Menu.Close();
            WaitFor(() => !retired.Menu.IsOpen && Unchanged(b.ThreadId), "the original menu is closed on the new owner");
            retired.Item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(120);
            Require(Read() == sentinel && Unchanged(b.ThreadId), "a late stale Copy Mention cannot write into the new owner's clipboard visit");

            if (Row(peerRelative) is null)
            {
                WaitFor(() => Row("docs") is not null, "the new local owner shows the directory");
                Click(window, Row("docs")!);
            }
            WaitFor(() => Row(peerRelative) is not null, "the peer's real current row is visible");
            var next = OpenCopyMention(peerRelative);
            Activate(next.Menu, next.Item);
            WaitFor(() => Read() == peerExpected, "the new physical owner receives its own fresh serialized mention");
            Require(Unchanged(b.ThreadId), "fresh copy is still clipboard-only");
            Console.WriteLine("native Files copy mention accepted: exact special-path serialized clipboard, stale retired owner refused, fresh peer copies independently, sources and both drafts unchanged");

            Button? Row(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                button.DataContext is FileTreeNode node && node.RelativePath == path);
            (ContextMenu Menu, MenuItem Item) OpenCopyMention(string path)
            {
                var row = Row(path) ?? throw new InvalidOperationException("Missing actual Files row " + path);
                row.BringIntoView();
                var point = PointerTarget(row, window);
                window.MouseMove(point); window.MouseDown(point, MouseButton.Right); window.MouseUp(point, MouseButton.Right);
                WaitFor(() => row.ContextMenu is { IsOpen: true }, "physical right-click opens the exact mounted Files context menu");
                var menu = row.ContextMenu!;
                var item = menu.Items.OfType<MenuItem>().Single(value => value.Header is "复制提及" or "Copy Mention");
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
            bool Unchanged(string current) => original.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                vm.ActiveThread?.ThreadId == current && vm.IsFileTreeVisible && vm.ActiveInspectorFile is null &&
                vm.OpenFiles.Count == 0 && observer.GetThread(a.ThreadId)!.Turns.Count == 0 &&
                observer.GetThread(b.ThreadId)!.Turns.Count == 0 && observer.ReadComposerDraft(a.ThreadId) == draftA &&
                observer.ReadComposerDraft(b.ThreadId) == draftB && observer.ReadComposerQueue().Count == 0;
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
