using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Diagnostics;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesPathTooltipSelection()
    {
        // Frozen tooltip.browser.test.tsx:27 (841cbffcdc2e5ce1), on
        // LiberCode's existing Files file-name result hover only.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string name = "quarterly-summary.png";
        const string draft = "Separate authored unsent draft.";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout space");
        var reports = root.CreateSubdirectory("reports");
        var file = Path.Combine(reports.FullName, name);
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/2XcAAAAASUVORK5CYII=");
        File.WriteAllBytes(file, bytes);
        var relative = Path.GetRelativePath(root.FullName, file);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        const string project = "native-file-path-tooltip";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root.FullName);
        var thread = store.CreateThread(project, "Fixture", "Files path tooltip", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1250, Height = 785, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var search = panel.FindControl<TextBox>("FileTreeSearchField")!;
            Require(search.IsEffectivelyVisible && search.Focus(), "actual Files filename control receives physical input");
            window.KeyTextInput("quarterly");
            Button? Result() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                button.DataContext is FileTreeNode { IsNameSearchResult: true, IsDirectory: false } node && node.FullPath == file);
            WaitFor(() => Result() is not null && vm.FileTreeSearchQuery == "quarterly",
                "real local filename search mounts the exact authorized image result");
            var row = Result()!;
            Require(ToolTip.GetTip(row) is FileTreeMatchText { Value: var path } && path == relative,
                "the exact pre-existing filename path-tooltip metadata remains on the genuine row");
            var hover = Center(row, window);
            Require(window.InputHitTest(hover) is Visual hit && (hit == row || row.IsVisualAncestorOf(hit)),
                "native row owns the precise hover hit, not another inspector action");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native test clipboard.");
            clipboard.SetTextAsync("before native path selection").GetAwaiter().GetResult();

            var popup = panel.FindControl<Popup>("FileTreePathHintPopup");
            SelectableTextBlock? PathText()
            {
                if (popup is not { IsOpen: true, Child: { } child }) return null;
                IEnumerable<Visual> visuals = child.GetVisualDescendants().Prepend(child);
                return visuals.OfType<SelectableTextBlock>().SingleOrDefault(value =>
                    value.Name == "FileTreeSelectablePath" && value.IsEffectivelyVisible && value.IsAttachedToVisualTree());
            }
            window.MouseMove(hover);
            RunTimerLoop();
            WaitFor(() =>
                ToolTip.GetIsOpen(row) && row.GetValue(ToolTipDiagnostics.ToolTipProperty) is
                    ToolTip { IsEffectivelyVisible: true, Content: FileTreeMatchText { Value: var shown } } && shown == relative ||
                PathText() is { } text && (text.Inlines?.Text ?? text.Text) == file,
                "real native hover mounts the exact established path hint, not a manually opened tooltip");
            Require(vm.ActiveInspectorFile is null && !vm.IsFileViewerVisible && vm.OpenFiles.Count == 0 &&
                store.ReadComposerDraft(thread.ThreadId) == draft,
                "real path hint opens without activating the file, changing any draft or grabbing a separate action");
            Console.WriteLine("Native Files path tooltip preflight: actual hover visibly renders the exact existing path hint.");
            var selectable = PathText();
            Require(selectable is not null,
                "W1067 red: the existing Files path hover must mount a real pointer-selectable popup.");
            var live = selectable!;
            var mountedPopup = popup!;
            Require((live.Inlines?.Text ?? live.Text) == file && live.SelectedText is null or "",
                "the visible popup contains the entire literal native path, initially unselected");

            var popupHost = TopLevel.GetTopLevel(live) ?? throw new InvalidOperationException("Missing actual popup TopLevel.");
            var caret = live.TextLayout.HitTestTextPosition(Math.Max(1, file.Length - name.Length + 3));
            var textPoint = live.TranslatePoint(new Point(live.Padding.Left + caret.Left + .5,
                live.Padding.Top + caret.Center.Y), popupHost) ?? throw new InvalidOperationException("Popup path is detached.");
            Require(popupHost.InputHitTest(textPoint) is Visual over && (over == live || live.IsVisualAncestorOf(over)),
                "the actual mounted popup owns the physical text hit independently of the row below");
            var outside = Center(search, window);
            var clicks = new List<int>();
            live.AddHandler(InputElement.PointerPressedEvent, (_, input) => clicks.Add(input.ClickCount),
                RoutingStrategies.Tunnel, handledEventsToo: true);
            if (!ReferenceEquals(popupHost, window)) window.MouseMove(outside);
            popupHost.MouseMove(textPoint);
            Pump(130);
            Require(popup is { IsOpen: true } && live.IsPointerOver && !row.IsPointerOver,
                "real pointer transfer from the original row to the sibling popup preserves the hint");
            for (var click = 0; click < 3; click++)
            {
                popupHost.MouseDown(textPoint, MouseButton.Left, RawInputModifiers.None);
                popupHost.MouseUp(textPoint, MouseButton.Left, RawInputModifiers.None);
            }
            WaitFor(() => clicks.SequenceEqual([1, 2, 3]) && live.SelectedText == file && mountedPopup.IsOpen,
                "three real native clicks select the exact entire literal path without dismissing its hover");
            var keys = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(k => k.Key == Key.C)
                .KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            popupHost.KeyPress(Key.C, keys, PhysicalKey.C, null);
            popupHost.KeyRelease(Key.C, keys, PhysicalKey.C, null);
            WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == file,
                "native copy gesture transfers only the full selected physical path");

            if (!ReferenceEquals(popupHost, window)) popupHost.MouseMove(new Point(-20, -20));
            window.MouseMove(outside);
            WaitFor(() => !mountedPopup.IsOpen && !live.IsAttachedToVisualTree(), "leaving both physical hit areas dismisses the actual popup");
            Require(vm.FileTreeSearchQuery == "quarterly" && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                vm.OpenFiles.Count == 0 && vm.ActiveInspectorFile is null && !vm.IsFileViewerVisible &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.ReadComposerDraft(thread.ThreadId) == draft &&
                File.ReadAllBytes(file).SequenceEqual(bytes), "selection never navigates, rewrites the file, sends or alters the draft");
            Console.WriteLine("Native Files path tooltip: exact full path selected and copied by real triple click; pointer exit dismisses.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
