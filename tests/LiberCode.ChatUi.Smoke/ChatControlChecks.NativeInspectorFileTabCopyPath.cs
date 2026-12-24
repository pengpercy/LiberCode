using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen RightPanelTabs.tsx:1444-1446,1513-1516 and
    // useRightPanelActions.ts:304-321 and mediaActions.ts:4: project-relative
    // literal Linux clipboard value, not the native Files-tree absolute path.
    internal static void NativeInspectorFileTabCopyPath()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-file-tab-copy-path", draftA = "Keep original A draft.", draftB = "Keep original B draft.";
        const string sentinel = "Unrelated clipboard text";
        const string firstRelative = "left [v1] %2F/same.txt", secondRelative = "right/same.txt";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("workspace space");
        var left = root.CreateSubdirectory("left [v1] %2F");
        var right = root.CreateSubdirectory("right");
        var first = Path.Combine(left.FullName, "same.txt");
        var second = Path.Combine(right.FullName, "same.txt");
        var third = Path.Combine(root.FullName, "active.txt");
        const string firstText = "first exact same-name source", secondText = "second exact same-name source", thirdText = "active original source";
        File.WriteAllText(first, firstText);
        File.WriteAllText(second, secondText);
        File.WriteAllText(third, thirdText);
        var original = new[] { first, second, third }.ToDictionary(path => path, File.ReadAllBytes);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root.FullName);
        var owner = store.CreateThread(project, "Fixture", "Tab copy A", Selection);
        var peer = store.CreateThread(project, "Fixture", "Tab copy B", Selection);
        store.WriteComposerDraft(owner.ThreadId, draftA);
        store.WriteComposerDraft(peer.ThreadId, draftB);
        var vm = new MainWindowViewModel(store) { ActiveThread = owner, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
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
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native clipboard.");
            Write(sentinel);
            Open(a, first, firstText);
            Open(b, second, secondText);
            Open(c, third, thirdText);
            WaitFor(() => Order(first, second, third), "actual native file strip contains both distinct same-name files and current third");
            var active = vm.ActiveInspectorFile;
            Require(active?.FullPath == third && Selected(third, first, second) &&
                ReferenceEquals(Tab(first)!.Tag, vm.OpenFiles[0]) && ReferenceEquals(Tab(second)!.Tag, vm.OpenFiles[1]) &&
                Equals(ToolTip.GetTip(Tab(first)!), first) && Equals(ToolTip.GetTip(Tab(second)!), second),
                "both inactive same-name tabs have distinct exact owned file references and absolute paths");

            var menu = OpenMenu(first);
            Require(Read() == sentinel && Intact(owner.ThreadId) && Order(first, second, third) &&
                ReferenceEquals(vm.ActiveInspectorFile, active) && Displayed(thirdText) && Selected(third, first, second),
                "actual inactive tab menu opens without changing selected current file, sources, clipboard or either draft");
            Console.WriteLine("native file tab copy path preflight: actual physical inactive same-name tab context menu owns exact file, current third selected and clipboard/sources/drafts unchanged");
            var item = CopyItem(menu);
            if (item is null)
                throw new InvalidOperationException("native file tab copy path red: actual mounted inactive file tab context menu has no Copy Path action");
            Require(ReferenceEquals(item.Tag, Tab(first)!.Tag), "Copy Path item owns exact inactive file reference");
            Activate(menu, item);
            WaitFor(() => Read() == firstRelative, "physical native Copy Path copies exact inactive project-relative literal path with spaces/brackets/percent");
            Require(Intact(owner.ThreadId) && Order(first, second, third) &&
                ReferenceEquals(vm.ActiveInspectorFile, active) && Displayed(thirdText) && Selected(third, first, second),
                "actual inactive Copy Path changes only clipboard and never selects or closes the target");

            Write(sentinel);
            var retiredMenu = OpenMenu(first);
            var retiredItem = CopyItem(retiredMenu) ?? throw new InvalidOperationException("Missing original Copy Path item.");
            // Actual public conversation navigation retires the menu owner.
            // Only the late retired event is synthetic; positive actions are physical.
            vm.SelectThreadCommand.Execute(peer);
            WaitFor(() => vm.ActiveThread?.ThreadId == peer.ThreadId && vm.OpenFiles.Count == 0,
                "real owner navigation retires the exact original file-strip visit");
            if (retiredMenu.IsOpen) retiredMenu.Close();
            WaitFor(() => !retiredMenu.IsOpen, "original menu closed after actual owner switch");
            Open(b, second, secondText);
            var peerActive = vm.ActiveInspectorFile;
            Require(Order(second) && Selected(second) && Intact(peer.ThreadId), "actual fresh peer owns its distinct same-name file and draft");
            retiredItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(120);
            Require(Read() == sentinel && Intact(peer.ThreadId) && Order(second) &&
                ReferenceEquals(vm.ActiveInspectorFile, peerActive) && Displayed(secondText) && Selected(second),
                "late stale Copy Path event cannot write the clipboard or mutate fresh peer");
            var next = OpenMenu(second);
            var nextItem = CopyItem(next) ?? throw new InvalidOperationException("Missing fresh Copy Path item.");
            Require(ReferenceEquals(nextItem.Tag, Tab(second)!.Tag), "fresh menu action owns distinct current peer file reference");
            Activate(next, nextItem);
            WaitFor(() => Read() == secondRelative, "fresh physical peer menu copies only its own distinct project-relative path");
            Require(Intact(peer.ThreadId) && Order(second) && ReferenceEquals(vm.ActiveInspectorFile, peerActive) &&
                Displayed(secondText) && Selected(second), "fresh copy is clipboard-only");
            Console.WriteLine("native file tab copy path accepted: actual physical exact inactive literal path and fresh peer, stale event refused, active tabs/source/drafts unchanged");

            bool Displayed(string text) => vm.InspectorFileText == "   1  " + text &&
                vm.InspectorFileLines is [{ Number: 1, Text: var literal }] && literal == text;
            bool Intact(string current) => vm.ActiveThread?.ThreadId == current &&
                original.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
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
                var point = PointerTarget((Button)chip.Content!, window);
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                WaitFor(() => vm.IsFileViewerVisible && vm.ActiveInspectorFile?.FullPath == path &&
                    Displayed(text) && Tab(path) is not null, "physical source chip opens exact file and tab");
            }
            ContextMenu OpenMenu(string path)
            {
                var tab = Tab(path) ?? throw new InvalidOperationException("Missing exact mounted file tab.");
                tab.BringIntoView();
                var point = PointerTarget(tab, window);
                window.MouseMove(point); window.MouseDown(point, MouseButton.Right); window.MouseUp(point, MouseButton.Right);
                WaitFor(() => tab.ContextMenu is { IsOpen: true }, "actual right-click opens the exact mounted tab menu");
                var popup = tab.ContextMenu!;
                var close = popup.Items.OfType<MenuItem>().Single(value => value.Header is "关闭文件" or "Close file" or "Close File");
                Require(ReferenceEquals(close.Tag, tab.Tag), "actual existing close menu witnesses exact popup file ownership");
                _ = PointerTarget(close, TopLevel.GetTopLevel(close) ?? throw new InvalidOperationException("Missing actual popup."));
                return popup;
            }
            MenuItem? CopyItem(ContextMenu value) => value.Items.OfType<MenuItem>().SingleOrDefault(item =>
                item.IsEffectivelyVisible && (item.Header is "复制路径" or "Copy path" or "Copy Path"));
            void Activate(ContextMenu popup, MenuItem action)
            {
                var host = TopLevel.GetTopLevel(action) ?? throw new InvalidOperationException("Missing actual menu item popup.");
                var point = PointerTarget(action, host);
                host.MouseMove(point); host.MouseDown(point, MouseButton.Left); host.MouseUp(point, MouseButton.Left);
                WaitFor(() => !popup.IsOpen, "actual physical menu action closes popup");
            }
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Write(string value) => clipboard.SetTextAsync(value).GetAwaiter().GetResult();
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
            }, "actual mounted source/tab/menu owns its physical pointer hit");
            return owned!.Value;
        }
    }
}
