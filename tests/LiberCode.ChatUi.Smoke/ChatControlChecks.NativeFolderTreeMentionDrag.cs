using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen fileTreeDragMention.ts:49-74 and composerMentionDrag.ts:14-20,93-102.
    // Native Linux single directory-row reference (not browser multi-selection or OS attachment DnD).
    internal static void NativeFolderTreeMentionDrag()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-folder-tree-mention";
        const string firstDraft = "Inspect", peerDraft = "Keep this independent draft";
        const string relative = "docs/guide files";
        const string mention = "[guide files](docs/guide%20files)";
        const string expected = firstDraft + " " + mention + " ";
        const string fileMention = "[index.md](docs/index.md)";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout");
        var docs = root.CreateSubdirectory("docs");
        var folder = docs.CreateSubdirectory("guide files");
        var nested = folder.CreateSubdirectory("nested");
        var sentinel = Path.Combine(nested.FullName, "sentinel.txt");
        var file = Path.Combine(docs.FullName, "index.md");
        File.WriteAllText(sentinel, "one existing directory child");
        File.WriteAllText(file, "original ordinary file");
        var sentinelBytes = File.ReadAllBytes(sentinel);
        var fileBytes = File.ReadAllBytes(file);
        var foreignTarget = fixture.Root.CreateSubdirectory("outside checkout");
        var outsideFile = Path.Combine(foreignTarget.FullName, "outside.txt");
        File.WriteAllText(outsideFile, "outside content not accessed by the app");
        var outsideBytes = File.ReadAllBytes(outsideFile);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.sqlite"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root.FullName);
        var a = store.CreateThread(project, "Fixture", "Folder mention A", Selection);
        var b = store.CreateThread(project, "Fixture", "Folder mention B", Selection);
        store.WriteComposerDraft(a.ThreadId, firstDraft);
        store.WriteComposerDraft(b.ThreadId, peerDraft);
        var vm = new MainWindowViewModel(store) { ActiveThread = a, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var files = new RightPanelTabs { DataContext = vm };
        var composer = new Composer { DataContext = vm };
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,450") };
        Grid.SetColumn(files, 1);
        layout.Children.Add(composer);
        layout.Children.Add(files);
        var window = new Window { Width = 1180, Height = 720, DataContext = vm, Content = layout };
        var input = composer.FindControl<Border>("InputCard")!;
        var editor = composer.FindControl<TextBox>("MessageInput")!;
        var sourceFormat = DataFormat.CreateStringApplicationFormat("libercode-composer-file-mention");
        var contextFormat = DataFormat.CreateStringApplicationFormat("libercode-composer-file-mention-grant");
        IDataTransfer? sent = null;
        TaskCompletionSource<DragDropEffects>? transport = null;
        Point last = default;
        var starts = 0;
        typeof(RightPanelTabs).GetProperty("FileMentionDragTransport", hidden)!.SetValue(files,
            (Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>>)((_, data, effect) =>
            {
                Require(effect == DragDropEffects.Move, "owned transport advertises native Move without changing any file");
                starts++;
                sent = data;
                transport = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return transport.Task;
            }));
        Window? foreignWindow = null;
        try
        {
            window.Show(); window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            WaitFor(() => Row("docs") is not null && editor.Text == firstDraft,
                "real local Files tree and exact persisted draft mount");
            ClickRow(Row("docs")!);
            WaitFor(() => Row(relative) is not null && Row("docs/index.md") is not null,
                "parent expands to show actual nested directory plus ordinary file");
            var source = Row(relative)!;
            Require(source.DataContext is FileTreeNode { IsDirectory: true, IsExpanded: false } directory &&
                directory.FullPath == folder.FullName && Row(relative + "/nested") is null,
                "exact contained ordinary directory is mounted and collapsed");
            Require(Row("docs")!.Classes.Contains("selected") && window.IsActive, "prior folder selection and window are current");
            Require(LocalComposerFolderDrop.TryReadLink(root.FullName, folder.FullName) is not null,
                "actual original ordinary directory passes existing metadata-only admission before drag");

            // Establish that the identical real pointer+transport seam is working using a regular file.
            BeginDrag(Row("docs/index.md")!);
            WaitFor(() => sent is not null && vm.IsFileMentionDragActive,
                "actual regular-file row produces native private drag");
            Require(sent!.TryGetValue(sourceFormat) == fileMention &&
                sent.TryGetValue(contextFormat) is { Length: > 0 } &&
                !sent.Formats.Contains(DataFormat.File) && !sent.Formats.Contains(DataFormat.Text),
                "existing exact file reference travels only through private formats");
            FinishDrag(DragDropEffects.None);
            WaitFor(() => Row("docs")?.Classes.Contains("selected") == true && !vm.IsFileMentionDragActive,
                "ordinary file cancel restores previous tree selection");
            Require(Intact(a.ThreadId, firstDraft) && Row(relative + "/nested") is null,
                "preflight selection and original draft/files remain unchanged");
            Console.WriteLine("native folder tree mention preflight: real collapsed directory row, ordinary file drag transport and prior selection witnessed");

            BeginDrag(Row(relative)!);
            WaitFor(() => sent is not null && vm.IsFileMentionDragActive,
                "native folder tree mention red: actual mounted directory drag does not emit its private path reference");
            var canceled = sent!;
            Require(canceled.TryGetValue(sourceFormat) == mention && canceled.TryGetValue(contextFormat) is { Length: > 0 } &&
                starts == 2 && !canceled.Formats.Contains(DataFormat.File) && !canceled.Formats.Contains(DataFormat.Text) &&
                Row(relative)?.Classes.Contains("selected") == true && Row(relative + "/nested") is null,
                "directory drag supplies exact relative literal and fresh private grant, stays collapsed");
            FinishDrag(DragDropEffects.None);
            var canceledReplay = Dispatch(input, DragDrop.DropEvent, canceled);
            Require(canceledReplay.Handled && canceledReplay.DragEffects == DragDropEffects.None &&
                Intact(a.ThreadId, firstDraft) && Row("docs")?.Classes.Contains("selected") == true,
                "cancellation consumes no path and old transfer cannot replay");

            // Synchronous focus ownership changes are an actual reentry boundary:
            // do not append to either draft if the destination changes while Focus() runs.
            BeginDrag(Row(relative)!);
            WaitFor(() => sent is not null && vm.IsFileMentionDragActive, "actual directory drag for focus reentry");
            Require(!editor.IsFocused, "mounted file-tree gesture moved focus away from composer");
            var focusTransfer = sent!;
            var switchedByFocus = false;
            void FocusOwnerChanged(object? sender, FocusChangedEventArgs args)
            {
                switchedByFocus = true;
                vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == b.ThreadId);
            }
            editor.GotFocus += FocusOwnerChanged;
            try
            {
                var delivered = Dispatch(input, DragDrop.DropEvent, focusTransfer);
                Require(delivered.Handled && delivered.DragEffects == DragDropEffects.Move,
                    "real routed folder drop was admitted before its focus observer changes the draft");
                WaitFor(() => switchedByFocus && vm.ActiveThread?.ThreadId == b.ThreadId && editor.Text == peerDraft &&
                    typeof(MainWindowViewModel).GetField("_folderMentionDropReceipt", hidden)!.GetValue(vm) is null,
                    "actual focus callback changed the conversation during folder insertion and retired its receipt");
            }
            finally { editor.GotFocus -= FocusOwnerChanged; }
            FinishDrag(DragDropEffects.Move);
            Require(Intact(b.ThreadId, peerDraft) && store.ReadComposerDraft(a.ThreadId) == firstDraft,
                "focus reentry cannot append the old folder to either original or fresh draft");
            vm.SelectThreadCommand.Execute(a);
            WaitFor(() => vm.ActiveThread?.ThreadId == a.ThreadId && editor.Text == firstDraft,
                "actual source owner returns after focus reentry");
            vm.SelectInspectorTabCommand.Execute("Files");
            WaitFor(() => Row("docs") is not null, "original parent tree row mounts again");
            if (Row("docs")?.Classes.Contains("selected") != true)
            {
                ClickRow(Row("docs")!);
                WaitFor(() => Row("docs")?.Classes.Contains("selected") == true, "normal parent click restores previous selection");
            }
            if (Row(relative) is null) ClickRow(Row("docs")!);
            WaitFor(() => Row(relative) is not null, "original directory row is mounted again");

            BeginDrag(Row(relative)!);
            WaitFor(() => sent is not null && vm.IsFileMentionDragActive, "fresh actual directory drag");
            var current = sent!;
            var forged = new DataTransfer();
            forged.Add(DataTransferItem.Create(sourceFormat, mention));
            forged.Add(DataTransferItem.Create(contextFormat, "foreign-grant"));
            var invalid = Dispatch(input, DragDrop.DropEvent, forged);
            Require(invalid.Handled && invalid.DragEffects == DragDropEffects.None && Intact(a.ThreadId, firstDraft),
                "a foreign private grant is not treated as an attachment or mention");
            var foreignComposer = new Composer { DataContext = vm };
            foreignWindow = new Window { Width = 650, Height = 300, DataContext = vm, Content = foreignComposer };
            foreignWindow.Show(); Pump(100);
            var foreignInput = foreignComposer.FindControl<Border>("InputCard")!;
            invalid = Dispatch(foreignInput, DragDrop.DropEvent, current);
            Require(invalid.Handled && invalid.DragEffects == DragDropEffects.None && Intact(a.ThreadId, firstDraft),
                "actual second mounted window with same workspace cannot consume this private drag");
            foreignWindow.Close(); foreignWindow = null; window.Activate(); Pump(80);
            var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
            presenter.PreeditText = "未确定";
            try
            {
                var composed = Dispatch(input, DragDrop.DropEvent, current);
                Require(composed.Handled && composed.DragEffects == DragDropEffects.None && Intact(a.ThreadId, firstDraft),
                    "synthetic active text preedit refuses folder reference without consuming the exact grant");
            }
            finally { presenter.PreeditText = ""; }
            var over = Dispatch(input, DragDrop.DragOverEvent, current);
            Require(over.Handled && over.DragEffects == DragDropEffects.Move,
                "actual original composer claims current directory reference");
            var drop = Dispatch(input, DragDrop.DropEvent, current);
            Require(drop.Handled && drop.DragEffects == DragDropEffects.Move,
                "exact native composer consumes the real private folder payload");
            var duplicate = Dispatch(input, DragDrop.DropEvent, current);
            Require(duplicate.Handled && duplicate.DragEffects == DragDropEffects.None,
                "same owned grant cannot insert twice while transport is active");
            var positiveReceipt = typeof(MainWindowViewModel).GetField("_folderMentionDropReceipt", hidden)
                ?? throw new InvalidOperationException("Missing actual folder drop receipt.");
            bool LiveFolderAppend() => editor.Text == expected && vm.ComposerText == expected &&
                editor.CaretIndex == expected.Length && editor.SelectionStart == expected.Length &&
                editor.SelectionEnd == expected.Length && positiveReceipt.GetValue(vm) is null &&
                vm.ActiveThread?.ThreadId == a.ThreadId;
            WaitFor(LiveFolderAppend,
                "actual draft and editor append one exact relative folder reference with caret at its end");
            // Drive the existing 400-ms native draft debounce, not a manual
            // flush: render pumping alone does not execute dispatcher timers.
            RunTimerLoop();
            WaitFor(() => LiveFolderAppend() && store.ReadComposerDraft(a.ThreadId) == expected &&
                store.ReadComposerDraft(b.ThreadId) == peerDraft,
                "actual native draft timer persists the exact owned reference and preserves the peer draft");
            FinishDrag(DragDropEffects.Move);
            Require(Intact(a.ThreadId, expected) && Row(relative + "/nested") is null &&
                Row("docs")?.Classes.Contains("selected") == true &&
                Dispatch(input, DragDrop.DropEvent, current).DragEffects == DragDropEffects.None,
                "successful drop preserves original tree expansion, selection, byte content and no extra attachment/send/queue");

            BeginDrag(Row(relative)!);
            WaitFor(() => sent is not null && vm.IsFileMentionDragActive, "another genuine source drag awaits owner change");
            var stale = sent!;
            vm.SelectThreadCommand.Execute(b);
            WaitFor(() => vm.ActiveThread?.ThreadId == b.ThreadId && editor.Text == peerDraft,
                "actual user switches to independent peer draft");
            var rejected = Dispatch(input, DragDrop.DropEvent, stale);
            Require(rejected.Handled && rejected.DragEffects == DragDropEffects.None,
                "old owner cannot insert directory in fresh peer draft");
            FinishDrag(DragDropEffects.None);
            Require(Intact(b.ThreadId, peerDraft) && store.ReadComposerDraft(a.ThreadId) == expected,
                "source and destination drafts remain independently intact");

            // Replace the already mounted directory by a symlink after capturing its
            // grant. No file enumeration/open is needed: metadata admission must deny.
            vm.SelectThreadCommand.Execute(a);
            WaitFor(() => vm.ActiveThread?.ThreadId == a.ThreadId && editor.Text == expected,
                "source owner restores its exact saved draft");
            vm.SelectInspectorTabCommand.Execute("Files");
            WaitFor(() => Row("docs") is not null, "current ordinary parent tree row mounts");
            if (Row(relative) is null) ClickRow(Row("docs")!);
            WaitFor(() => Row(relative) is not null, "current tree has visible directory again");
            BeginDrag(Row(relative)!);
            WaitFor(() => sent is not null && vm.IsFileMentionDragActive, "current ordinary folder grant is captured before replacement");
            var replaced = sent!;
            var moved = Path.Combine(docs.FullName, "original moved");
            Directory.Move(folder.FullName, moved);
            Directory.CreateSymbolicLink(folder.FullName, foreignTarget.FullName);
            try
            {
                Require(LocalComposerFolderDrop.TryReadLink(root.FullName, folder.FullName) is null,
                    "actual replaced symlink is refused by the existing metadata helper (not a test double)");
                var delivered = Dispatch(input, DragDrop.DropEvent, replaced);
                Require(delivered.Handled && delivered.DragEffects == DragDropEffects.Move,
                    "real routed drop consumed the still-current grant after replacement, rather than being rejected as a stale row");
                var receipt = typeof(MainWindowViewModel).GetField("_folderMentionDropReceipt", hidden)
                    ?? throw new InvalidOperationException("Missing actual folder drop receipt.");
                WaitFor(() => receipt.GetValue(vm) is null,
                    "replaced directory drop reaches actual rejection/handoff completion before ending transport");
                Require(editor.Text == expected && vm.ComposerText == expected && vm.Attachments.Count == 0,
                    "replaced directory name cannot admit a symlink to unrelated checkout content");
                FinishDrag(DragDropEffects.None);
            }
            finally
            {
                Directory.Delete(folder.FullName);
                Directory.Move(moved, folder.FullName);
            }
            Require(Intact(a.ThreadId, expected) && store.ReadComposerDraft(b.ThreadId) == peerDraft,
                "both original drafts and underlying ordinary files retain their exact bytes");

            Console.WriteLine("native folder tree mention accepted: actual single directory path drag appends one relative reference; foreign, stale, canceled, focus reentry and replaced grants inert");

            bool Intact(string owner, string draft) => vm.ActiveThread?.ThreadId == owner && editor.Text == draft &&
                vm.ComposerText == draft && vm.Attachments.Count == 0 && vm.OpenFiles.Count == 0 &&
                vm.ActiveInspectorFile is null && vm.IsFileTreeVisible &&
                File.ReadAllBytes(file).SequenceEqual(fileBytes) && File.ReadAllBytes(sentinel).SequenceEqual(sentinelBytes) &&
                File.ReadAllBytes(outsideFile).SequenceEqual(outsideBytes) &&
                store.GetThread(a.ThreadId)!.Turns.Count == 0 && store.GetThread(b.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerQueue().Count == 0;

            Button? Row(string path) => files.GetVisualDescendants().OfType<Button>().SingleOrDefault(node =>
                node.IsEffectivelyVisible && node.Classes.Contains("file-tree-row") &&
                node.DataContext is FileTreeNode value && value.RelativePath == path);
            void ClickRow(Button row)
            {
                var at = Target(row);
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
            }
            void BeginDrag(Button row)
            {
                sent = null;
                transport = null;
                Pump(550);
                var at = Target(row);
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left);
                last = new Point(at.X - 19, at.Y);
                window.MouseMove(last, RawInputModifiers.LeftMouseButton);
                Pump(130);
            }
            void FinishDrag(DragDropEffects effect)
            {
                window.MouseUp(last, MouseButton.Left);
                Require(transport is not null && transport.TrySetResult(effect), "exact native drag transport reaches explicit completion");
                WaitFor(() => !vm.IsFileMentionDragActive, "native drag ends and retires its grant");
                Pump(130);
            }
            Point Target(Button row)
            {
                Point? hit = null;
                WaitFor(() =>
                {
                    if (!row.IsEffectivelyVisible || !row.IsEffectivelyEnabled) return false;
                    foreach (var fraction in new[] { .5, .7, .3 })
                        if (row.TranslatePoint(new Point(row.Bounds.Width * fraction, row.Bounds.Height * .5), window) is { } at &&
                            window.InputHitTest(at) is Visual visual && (ReferenceEquals(visual, row) || row.IsVisualAncestorOf(visual)))
                        { hit = at; return true; }
                    return false;
                }, "actual mounted file-tree row owns physical pointer target");
                return hit!.Value;
            }
        }
        finally
        {
            transport?.TrySetResult(DragDropEffects.None);
            foreignWindow?.Close();
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static DragEventArgs Dispatch(Border target, RoutedEvent<DragEventArgs> routed, IDataTransfer transfer)
        {
            var factory = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(item => item.GetParameters().Any(parameter => parameter.ParameterType == typeof(IDataTransfer)));
            var parameters = factory.GetParameters().Select<ParameterInfo, object>(parameter => parameter.ParameterType switch
            {
                var type when type.IsInstanceOfType(routed) => routed,
                var type when type.IsInstanceOfType(transfer) => transfer,
                var type when type == typeof(Point) => new Point(100, 50),
                var type when type == typeof(KeyModifiers) => KeyModifiers.None,
                var type when type == typeof(DragDropEffects) => DragDropEffects.Move,
                var type when type.IsInstanceOfType(target) => target,
                _ => throw new InvalidOperationException("Unexpected installed Avalonia drag event signature.")
            }).ToArray();
            var delivery = (DragEventArgs)factory.Invoke(parameters);
            target.RaiseEvent(delivery);
            return delivery;
        }
    }
}
