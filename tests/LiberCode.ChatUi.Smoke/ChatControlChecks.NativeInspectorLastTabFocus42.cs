using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorLastTabFocus42() => NativeInspectorLastTabFocus42Core("return");

    internal static void NativeInspectorLastTabFocus42Guards()
    {
        NativeInspectorLastTabFocus42Core("retired");
        NativeInspectorLastTabFocus42Core("nonlast");
        Console.WriteLine("Native last-tab focus 42 guards: unrelated actual focus retires the original claim; nonlast tab removal preserves the remaining pane.");
    }

    private static void NativeInspectorLastTabFocus42Core(string scenario)
    {
        var retired = scenario == "retired";
        var nonlast = scenario == "nonlast";
        // Frozen PreviewPanelShell.browser.test.tsx:42, case 25c875ea29845bd7.
        // Native analogue of unmount: remove the only actual Inspector tab,
        // not the ordinary header collapse already covered by case :33.
        const string draft = "Keep this exact composer draft";
        const int start = 5;
        const int end = 15;
        var store = new InMemoryOrchestrationEngine();
        var thread = store.CreateThread("focus-return", "Fixture", "Inspector Last Tab Focus Return", Selection);
        var workspace = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = thread, IsSidebarOpen = true, IsThreadDetailsOpen = false,
            ActiveRightPanelTab = "Files", IsRightPanelOpen = false, ComposerText = draft
        };
        if (nonlast)
        {
            // Form two inert native tabs without running any product command or provider.
            workspace.ActiveRightPanelTab = "Diff";
            workspace.ActiveRightPanelTab = "Files";
        }
        var window = new MainWindow { Width = 1420, Height = 790, DataContext = workspace };
        window.Show();
        window.Activate();
        try
        {
            Pump(350);
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var files = inspector.FindControl<TextBox>("FileTreeSearchField")!;
            Require(!workspace.IsRightPanelOpen && editor.Focus() && editor.IsFocused &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor),
                "the actual composer owns keyboard focus before opening Inspector");
            editor.CaretIndex = end;
            editor.SelectionStart = start;
            editor.SelectionEnd = end;
            Require(editor.Text == draft && workspace.ComposerText == draft &&
                    editor.SelectedText == draft[start..end] && editor.CaretIndex == end &&
                    editor.SelectionStart == start && editor.SelectionEnd == end,
                "the original editor holds a nonempty unsent selection");
            var owner = workspace.ActiveThread;
            var composerContext = workspace.ComposerContextId;
            var composerVisit = workspace.ComposerDraftVisit;
            var record = store.GetThread(thread.ThreadId);
            var events = store.GetEvents(thread.ThreadId).ToArray();
            Require(owner?.ThreadId == thread.ThreadId && composerContext == thread.ThreadId &&
                    record is not null && record.Turns.Count == 0,
                "the exact local inert conversation holds no sent turns");

            var menu = NativeMenu.GetMenu(window) ?? throw new InvalidOperationException("Missing actual window menu");
            var inspectorMenu = menu.Items.OfType<NativeMenuItem>()
                .SelectMany(item => item.Menu?.Items.OfType<NativeMenuItem>() ?? [])
                .Single(item => ReferenceEquals(item.Command, workspace.ToggleRightPanelCommand));
            var openInspector = inspectorMenu.Command ??
                throw new InvalidOperationException("Missing actual Inspector menu command");
            Require(openInspector.CanExecute(inspectorMenu.CommandParameter),
                "the actual Inspector menu action can open the pane");
            openInspector.Execute(inspectorMenu.CommandParameter);
            Pump(350);
            Require(workspace.IsRightPanelOpen && workspace.IsFilesTab && inspector.IsEffectivelyVisible &&
                    editor.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor),
                "the pane opens through its real menu command from the exact original composer");
            Require(workspace.InspectorTabs.Count == (nonlast ? 2 : 1) &&
                    workspace.InspectorTabs.Count(row => row.IsSelected) == 1 &&
                    workspace.InspectorTabs.Single(row => row.IsSelected).Id == "Files" &&
                    workspace.InspectorTabs.Any(row => row.Id == "Diff") == nonlast,
                "the exact native Files tab is selected with the intended tab count before removal");
            var tab = workspace.InspectorTabs.Single(row => row.IsSelected);
            Require(files.IsEffectivelyVisible && files.Focus() && files.IsFocused &&
                    inspector.IsKeyboardFocusWithin && !editor.IsFocused &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), files),
                "the mounted Files search control owns actual Inspector focus");
            if (retired)
            {
                // This exact ordinary header button belongs outside the Inspector.
                // Focus it without activation, then return to the same Files search.
                // No owner, text, or explicit panel action changed, but the old
                // selection receipt is no longer entitled to reclaim focus.
                var unrelated = window.FindControl<Button>("SidebarToggleButton")!;
                Require(unrelated.IsEffectivelyVisible && unrelated.Focus() && unrelated.IsFocused &&
                        ReferenceEquals(window.FocusManager?.GetFocusedElement(), unrelated) &&
                        files.Focus() && files.IsFocused && !editor.IsFocused,
                    "an intervening unrelated real focus retires the composer-origin claim");
            }
            var strip = window.FindControl<ScrollViewer>("InspectorTabScroll")!;
            var chip = strip.GetVisualDescendants().OfType<Border>().Single(item =>
                item.Classes.Contains("inspectorTabChip") && item.IsEffectivelyVisible &&
                ReferenceEquals(item.DataContext, tab));
            Require(chip.Bounds.Width > 0 && chip.Bounds.Height > 0,
                "the exact selected chip has realized geometry");
            window.MouseMove(Center(chip, window));
            Pump(120);
            var close = chip.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Classes.Contains("tabCloseBtn") &&
                ReferenceEquals(button.Command, workspace.CloseInspectorTabCommand) &&
                ReferenceEquals(button.CommandParameter, tab));
            var point = Center(close, window);
            Require(close.Command!.CanExecute(close.CommandParameter) && close.Bounds.Width > 0 && close.Bounds.Height > 0 &&
                    ReferenceEquals(TopLevel.GetTopLevel(close), window) &&
                    window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, close) || close.IsVisualAncestorOf(hit)) &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), files) &&
                    workspace.ComposerContextId == composerContext && workspace.ComposerDraftVisit == composerVisit,
                "the exact bound last-tab close is physically hit-testable without losing prior Inspector focus");
            if (scenario == "return")
                Console.WriteLine("Native last-tab focus 42: original selection, actual menu origin, exact inspector focus and measured physical last-tab close preflight.");
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            var pressed = window.FocusManager?.GetFocusedElement();
            window.MouseUp(point, MouseButton.Left);
            Pump(350);
            Require(!strip.GetVisualDescendants().Any(visual => ReferenceEquals(visual, close)) && !files.IsFocused &&
                    (nonlast
                        ? workspace.InspectorTabs.Count == 1 && workspace.InspectorTabs[0] is { Id: "Diff", IsSelected: true } &&
                            workspace.ActiveRightPanelTab == "Diff" && workspace.IsRightPanelOpen && inspector.IsEffectivelyVisible && strip.IsEffectivelyVisible
                        : workspace.InspectorTabs.Count == 0 && workspace.ActiveRightPanelTab == "" &&
                            !workspace.IsRightPanelOpen && !inspector.IsEffectivelyVisible && !strip.IsEffectivelyVisible),
                "the actual physical click removed the selected native tab and preserved the correct resulting surface");
            Require(ReferenceEquals(workspace.ActiveThread, owner) && ReferenceEquals(store.GetThread(thread.ThreadId), record) &&
                    workspace.ComposerContextId == composerContext && workspace.ComposerDraftVisit == composerVisit &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.GetEvents(thread.ThreadId).SequenceEqual(events) &&
                    editor.Text == draft && workspace.ComposerText == draft &&
                    ReferenceEquals(window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput"), editor),
                "last-tab removal preserves the exact unsent conversation, original editor and events");
            if (scenario != "return")
            {
                Require(!editor.IsFocused && !ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor),
                    "an unrelated intervening focus or a surviving Inspector tab never restores composer focus");
                Console.WriteLine($"Native last-tab focus 42 guard {scenario}: measured physical close, exact owner/draft/events unchanged, no composer focus return.");
                return;
            }
            Console.WriteLine("Native last-tab focus 42: physical last-tab removal complete; exact owner/draft/events unchanged.");
            Console.WriteLine($"Native last-tab focus 42 diagnostic: pressed={pressed?.GetType().Name ?? "none"}; focused={editor.IsFocused}; current={window.FocusManager?.GetFocusedElement()?.GetType().Name ?? "none"}.");
            if (!editor.IsFocused && !ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor))
                Console.WriteLine("Native last-tab focus 42 old outcome: last tab removed but the original composer did not regain focus.");
            Require(editor.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor),
                "removing the last tab opened from the composer restores focus to the exact original input");
            Require(editor.SelectionStart == start && editor.SelectionEnd == end && editor.CaretIndex == end &&
                    editor.SelectedText == draft[start..end],
                "restored composer focus retains the original source selection and caret");
            Console.WriteLine("Native last-tab focus 42: exact original composer focus and selection restored.");
        }
        finally { window.Close(); }
    }
}
