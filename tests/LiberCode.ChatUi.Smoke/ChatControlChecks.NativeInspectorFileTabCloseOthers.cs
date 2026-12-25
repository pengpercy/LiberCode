using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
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
    // Frozen RightPanelTabs.tsx:1474-1486,1534-1536; useRightPanelSurfaceClose.ts:182-184.
    // Only the native active-owned local Files subset: distinct inactive tabs
    // close through the existing command without touching the active editor.
    internal static void NativeInspectorFileTabCloseOthers(bool conflict)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-file-tab-close-others", draftA = "Keep original A draft.", draftB = "Keep original B draft.";
        const string firstText = "first exact same-name source", secondText = "second exact same-name source";
        const string thirdText = "active original source", pending = "local unsaved conflict draft", external = "independent external revision";
        var scenario = conflict ? "conflict" : "clean";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("workspace space");
        var first = Path.Combine(root.CreateSubdirectory("left").FullName, "same.txt");
        var second = Path.Combine(root.CreateSubdirectory("right").FullName, "same.txt");
        var third = Path.Combine(root.FullName, "active.txt");
        File.WriteAllText(first, firstText);
        File.WriteAllText(second, secondText);
        File.WriteAllText(third, thirdText);
        var original = new[] { first, second, third }.ToDictionary(path => path, File.ReadAllBytes);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root.FullName);
        var owner = store.CreateThread(project, "Fixture", "Close others A", Selection);
        var peer = store.CreateThread(project, "Fixture", "Close others B", Selection);
        store.WriteComposerDraft(owner.ThreadId, draftA);
        store.WriteComposerDraft(peer.ThreadId, draftB);
        var vm = new MainWindowViewModel(store) { ActiveThread = owner, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        // Observe, never replace or delay the real workspace writer's result.
        // The existing automatic debounce and actual disk identity guard run.
        var writerField = typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!;
        var real = (Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>>)writerField.GetValue(vm)!;
        var attempts = 0;
        WorkspaceTextSaveOutcome? outcome = null;
        Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> observe = async (snapshot, text, token) =>
        {
            ++attempts;
            var result = await real(snapshot, text, token);
            outcome = result;
            return result;
        };
        writerField.SetValue(vm, observe);
        var panel = new RightPanelTabs { DataContext = vm };
        InlineFileChip Chip(string path) => new() { File = new(Path.GetFileName(path), path, null, "", "") };
        var a = Chip(first); var b = Chip(second); var c = Chip(third);
        var chips = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12, Children = { a, b, c } };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { chips, panel } };
        Grid.SetRow(panel, 1);
        var window = new Window { Width = 920, Height = 760, DataContext = vm, Content = layout };
        try
        {
            window.Show(); window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            Open(a, first, firstText);
            Open(b, second, secondText);
            Open(c, third, thirdText);
            WaitFor(() => Order(first, second, third), "actual mounted strip contains distinct same-name files and current third");
            var active = vm.ActiveInspectorFile;
            var activeTab = vm.InspectorOpenFileTabs[2];
            var firstRef = vm.OpenFiles[0]; var secondRef = vm.OpenFiles[1];
            Require(active?.FullPath == third && Selected(third, first, second) &&
                ReferenceEquals(Tab(first)!.Tag, firstRef) && ReferenceEquals(Tab(second)!.Tag, secondRef) &&
                Equals(ToolTip.GetTip(Tab(first)!), first) && Equals(ToolTip.GetTip(Tab(second)!), second),
                "exact same-name inactive references and selected current file are distinct");
            var edit = panel.FindControl<Button>("EditInspectorText")!;
            var editor = panel.FindControl<TextBox>("InspectorTextEditor")!;
            WaitFor(() => vm.CanStartInspectorTextEdit && edit.IsEffectivelyVisible && edit.IsEffectivelyEnabled,
                "actual editable local preview offers Edit");
            Click(edit, window);
            WaitFor(() => vm.IsInspectorTextEditing && editor.IsEffectivelyVisible && editor.Text == thirdText,
                "native editor mounts the original file");
            Require(editor.Focus(), "actual editor receives keyboard input");
            if (conflict)
            {
                editor.SelectAll(); window.KeyTextInput(pending);
                Require(editor.Text == pending && vm.InspectorTextDraft == pending && !vm.IsSavingInspectorText,
                    "actual native typing created a dirty draft before external write");
                File.WriteAllText(third, external);
                // Do not trigger Save or Close, shorten the debounce, wait for
                // a fake error, or cancel the timer: normal autosave must settle.
                WaitFor(() => attempts == 1 && outcome == WorkspaceTextSaveOutcome.Changed &&
                    !vm.IsSavingInspectorText && !vm.IsInspectorTextWriteLocked && !vm.HasInspectorTextSaveFailure &&
                    (vm.InspectorTextSaveStatus is
                        "磁盘上的文件已变更，未覆盖。你的草稿仍在编辑器中。" or
                        "The file changed on disk and was not overwritten. Your draft is still in the editor."),
                    "real normal autosave returns changed-on-disk and settles the external conflict");
            }
            else
            {
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 4;
                Require(attempts == 0 && vm.InspectorTextDraft == thirdText, "clean editor remains unmodified");
            }

            var expectedDraft = conflict ? pending : thirdText;
            var expectedDisk = conflict ? external : thirdText;
            var status = vm.InspectorTextSaveStatus;
            var writes = attempts;
            var menu = OpenMenu(third);
            var caret = editor.CaretIndex;
            var selection = (editor.SelectionStart, editor.SelectionEnd);
            bool EditorIntact(bool preserveCaret = true) => vm.IsInspectorTextEditing && !vm.IsSavingInspectorText && !vm.IsInspectorTextWriteLocked &&
                ReferenceEquals(panel.FindControl<TextBox>("InspectorTextEditor"), editor) && editor.IsEffectivelyVisible &&
                ReferenceEquals(vm.ActiveInspectorFile, active) && editor.Text == expectedDraft &&
                vm.InspectorTextDraft == expectedDraft && vm.InspectorTextSaveStatus == status &&
                (!preserveCaret || editor.CaretIndex == caret && (editor.SelectionStart, editor.SelectionEnd) == selection) &&
                attempts == writes && File.ReadAllText(third) == expectedDisk;
            Require(Order(first, second, third) && Selected(third, first, second) && EditorIntact() && Intact(owner.ThreadId),
                "actual active tab menu preserves all exact owners, editor, disk bytes, and drafts");
            Console.WriteLine($"native file tab close others {scenario} preflight: actual active menu with two distinct inactive refs; real editor and disk/draft/status intact");
            var item = Action(menu);
            if (item is null)
                throw new InvalidOperationException($"native file tab close others {scenario} red: actual mounted active file tab context menu has no Close others action");
            Require(ReferenceEquals(item.Tag, active), "active menu item owns current exact file");
            var removed = new List<InlineFileReference>();
            void OnFilesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
            {
                if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove)
                    removed.AddRange(args.OldItems!.OfType<InlineFileReference>());
            }
            vm.OpenFiles.CollectionChanged += OnFilesChanged;
            try
            {
                Activate(menu, item);
                WaitFor(() => Order(third) && Tab(first) is null && Tab(second) is null,
                    "physical active menu action removes exactly both inactive tabs");
            }
            finally { vm.OpenFiles.CollectionChanged -= OnFilesChanged; }
            Require(removed.Count == 2 && ReferenceEquals(removed[0], firstRef) && ReferenceEquals(removed[1], secondRef) &&
                ReferenceEquals(vm.InspectorOpenFileTabs.Single(), activeTab) && EditorIntact() &&
                Selected(third) && Intact(owner.ThreadId),
                "both exact inactive refs close while same active editor/tab/caret, original sources, drafts and disk revision remain unchanged");

            // One tab cannot offer another close action. Stale event from the
            // retired menu never enters the existing command a second time.
            var single = OpenMenu(third);
            Require(Action(single) is null, "single remaining owned tab does not offer Close others");
            single.Close();
            WaitFor(() => !single.IsOpen, "single tab popup closes");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(120);
            Require(Order(third) && EditorIntact(preserveCaret: false) && Intact(owner.ThreadId), "stale consumed menu action is inert");
            if (!conflict)
            {
                // Clean scenario can dispose its clean editor then navigate.
                // The conflict scenario deliberately never cancels its draft.
                vm.CancelInspectorTextEditCommand.Execute(null);
                WaitFor(() => !vm.IsInspectorTextEditing && Displayed(thirdText), "explicitly end the clean test-only edit");
                Open(a, first, firstText);
                Open(b, second, secondText);
                var inactive = OpenMenu(first);
                Require(Action(inactive) is null, "inactive tab is not an active-anchor Close others action");
                inactive.Close();
                WaitFor(() => !inactive.IsOpen, "inactive popup closes");

                var retiredMenu = OpenMenu(second);
                var retiredItem = Action(retiredMenu) ?? throw new InvalidOperationException("Missing current action.");
                vm.SelectThreadCommand.Execute(peer);
                WaitFor(() => vm.ActiveThread?.ThreadId == peer.ThreadId && vm.OpenFiles.Count == 0,
                    "actual owner navigation retires original visit");
                if (retiredMenu.IsOpen) retiredMenu.Close();
                WaitFor(() => !retiredMenu.IsOpen, "original menu no longer mounted");
                Open(a, first, firstText);
                Open(b, second, secondText);
                var peerActive = vm.ActiveInspectorFile;
                retiredItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump(120);
                Require(ReferenceEquals(vm.ActiveInspectorFile, peerActive) && Order(first, second) && Selected(second, first) &&
                    Intact(peer.ThreadId) && Displayed(secondText), "late old-owner menu event cannot close fresh peer tabs");
                var fresh = OpenMenu(second);
                var freshItem = Action(fresh) ?? throw new InvalidOperationException("Missing fresh active action.");
                Require(ReferenceEquals(freshItem.Tag, peerActive), "fresh action owns exact new active reference");
                Activate(fresh, freshItem);
                WaitFor(() => Order(second) && Tab(first) is null && Selected(second),
                    "fresh physical owned peer action closes only its inactive tab");
                Require(ReferenceEquals(vm.ActiveInspectorFile, peerActive) && Displayed(secondText) && Intact(peer.ThreadId),
                    "fresh peer close keeps its exact active reference and source");
            }
            Console.WriteLine($"native file tab close others {scenario} accepted: two exact inactive refs removed, mounted active editor and disk/draft/caret preserved; stale/single menu refused");

            bool Displayed(string text) => vm.InspectorFileText == "   1  " + text &&
                vm.InspectorFileLines is [{ Number: 1, Text: var literal }] && literal == text;
            bool Intact(string current) => vm.ActiveThread?.ThreadId == current &&
                File.ReadAllBytes(first).SequenceEqual(original[first]) && File.ReadAllBytes(second).SequenceEqual(original[second]) &&
                File.ReadAllText(third) == expectedDisk &&
                store.ReadComposerDraft(owner.ThreadId) == draftA && store.ReadComposerDraft(peer.ThreadId) == draftB &&
                store.GetThread(owner.ThreadId)!.Turns.Count == 0 && store.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerQueue().Count == 0;
            Button? Tab(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("inspector-file-tab") &&
                button.Tag is InlineFileReference file && file.FullPath == path);
            bool Order(params string[] paths) => vm.OpenFiles.Select(file => file.FullPath).SequenceEqual(paths) &&
                vm.InspectorOpenFileTabs.Select(tab => tab.FullPath).SequenceEqual(paths) &&
                paths.All(path => Tab(path) is not null);
            bool Selected(string path, params string[] others) => Tab(path)?.Classes.Contains("selected") == true &&
                others.All(other => Tab(other)?.Classes.Contains("selected") == false);
            void Open(InlineFileChip chip, string path, string text)
            {
                Click((Button)chip.Content!, window);
                WaitFor(() => vm.IsFileViewerVisible && vm.ActiveInspectorFile?.FullPath == path &&
                    Displayed(text) && Tab(path) is not null, "physical source chip opens exact file and tab");
            }
            ContextMenu OpenMenu(string path)
            {
                var tab = Tab(path) ?? throw new InvalidOperationException("Missing exact mounted file tab.");
                tab.BringIntoView();
                var point = PointerTarget(tab, window);
                window.MouseMove(point); window.MouseDown(point, MouseButton.Right); window.MouseUp(point, MouseButton.Right);
                WaitFor(() => tab.ContextMenu is { IsOpen: true }, "actual right-click opens exact mounted tab menu");
                var popup = tab.ContextMenu!;
                var close = popup.Items.OfType<MenuItem>().Single(value => value.Header is "关闭文件" or "Close file" or "Close File");
                Require(ReferenceEquals(close.Tag, tab.Tag), "existing close item witnesses actual exact popup owner");
                _ = PointerTarget(close, TopLevel.GetTopLevel(close) ?? throw new InvalidOperationException("Missing actual popup."));
                return popup;
            }
            MenuItem? Action(ContextMenu value) => value.Items.OfType<MenuItem>().SingleOrDefault(item =>
                item.IsEffectivelyVisible && (item.Header is "关闭其他文件" or "Close others"));
            void Activate(ContextMenu popup, MenuItem action)
            {
                Click(action, TopLevel.GetTopLevel(action) ?? throw new InvalidOperationException("Missing actual popup."));
                WaitFor(() => !popup.IsOpen, "actual physical menu action closes popup");
            }
            static void Click(Control control, TopLevel host)
            {
                var point = PointerTarget(control, host);
                host.MouseMove(point); host.MouseDown(point, MouseButton.Left); host.MouseUp(point, MouseButton.Left);
            }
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
            }, "actual mounted source/tab/menu owns physical pointer hit");
            return owned!.Value;
        }
    }
}
