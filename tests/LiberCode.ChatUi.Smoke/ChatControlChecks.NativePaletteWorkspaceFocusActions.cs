using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteWorkspaceFocusActions()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "palette-focus-actions";
        const string originalDraft = "Keep this local draft.";
        const string peerDraft = "Retain separate peer draft.";
        const string nextLabel = "Focus Next Workspace Area", previousLabel = "Focus Previous Workspace Area";
        const string historyKey = "palette.thread-picks.v1";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("project").FullName;
        var source = Path.Combine(checkout, "unchanged.txt");
        File.WriteAllText(source, "No focus command may touch this file.");
        var bytes = File.ReadAllBytes(source);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "focus.db"));
        store.WriteSetting("language", "English");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout);
        var owner = store.CreateThread(project, "Fixture", "Local focus owner", Selection);
        var peer = store.CreateThread(project, "Fixture", "Local focus peer", Selection);
        store.WriteComposerDraft(owner.ThreadId, originalDraft);
        store.WriteComposerDraft(peer.ThreadId, peerDraft);
        var vm = new MainWindowViewModel(store)
        {
            ActiveThread = store.GetThread(owner.ThreadId), IsSidebarOpen = true,
            IsThreadDetailsOpen = false, IsRightPanelOpen = true, IsTerminalOpen = false
        };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var ui = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var language = ui.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var oldLanguage = (string)language.GetValue(null)!;
        var setLanguage = ui.GetMethod("SetLanguage")!;
        setLanguage.Invoke(null, ["English"]);
        var main = new MainWindow { Width = 1440, Height = 820, DataContext = vm };
        var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        main.Show();
        main.Activate();
        try
        {
            var sidebar = main.FindControl<WorkspaceSidebar>("Sidebar")!;
            var start = sidebar.FindControl<Button>("NewConversationButton")!;
            var timeline = main.FindControl<MessagesTimeline>("Timeline")!.FindControl<ScrollViewer>("MessageScroll")!;
            var composer = main.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var panel = main.FindControl<Button>("AddPanelButton")!;
            var flyout = (Flyout)panel.Flyout!;
            WaitFor(() => main.IsActive && composer.Text == originalDraft && start.IsEffectivelyVisible &&
                timeline.IsEffectivelyVisible && panel.IsEffectivelyVisible && composer.IsEffectivelyVisible &&
                !vm.IsProjectDraftOpen && vm.ActiveThread?.ThreadId == owner.ThreadId,
                "actual four workspace regions and durable original draft mount in the local main window");
            Pump(140);
            Require(start.Focus() && start.IsFocused && !flyout.IsOpen, "real sidebar control is the initial noneditable focus owner");
            composer.SelectionStart = 5;
            composer.SelectionEnd = 9;
            var offset = timeline.Offset;
            var originalTab = vm.ActiveRightPanelTab;
            var picks = store.ReadSetting(historyKey);
            var locations = store.ReadProjectLocations().OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
            NavigationMethod? arrival = null;
            timeline.GotFocus += (_, e) =>
            {
                if (ReferenceEquals(e.NewFocusedElement, timeline)) arrival = e.NavigationMethod;
            };
            Press(main, Key.F6, PhysicalKey.F6);
            Require(timeline.IsFocused && arrival == NavigationMethod.Directional,
                "actual physical F6 enters the empty timeline with directional focus");
            Press(main, Key.F6, PhysicalKey.F6, RawInputModifiers.Shift);
            Require(start.IsFocused, "actual physical Shift+F6 returns to the sidebar");
            Press(main, Key.F6, PhysicalKey.F6, RawInputModifiers.Shift);
            Require(panel.IsFocused && !flyout.IsOpen, "actual physical backward cycle wraps to inspector without clicking");
            Press(main, Key.F6, PhysicalKey.F6);
            Require(start.IsFocused && Unchanged() && composer.SelectionStart == 5 && composer.SelectionEnd == 9,
                "existing physical cycle returns to same sidebar, preserving parked composer selection and original local state");
            var (popup, query, results) = OpenAndSearch("focus next workspace area");
            Require(Unchanged(), "settled action search has not moved owner or changed durable local state");
            Console.WriteLine("native palette workspace focus preflight: real local four-area F6 and Shift+F6 cycle, empty timeline directional focus, parked selection and independent drafts, actual filtered command root settled");
            var forward = results.Items.Cast<object>().SingleOrDefault(item => Label(item) == nextLabel);
            if (forward is null)
                throw new InvalidOperationException("native palette workspace focus red: root lacks Focus Next Workspace Area action");
            arrival = null;
            Choose(popup, results, forward, "F6");
            WaitFor(() => Popup() is null && main.IsActive && timeline.IsFocused &&
                ReferenceEquals(main.FocusManager?.GetFocusedElement(), timeline) && arrival == NavigationMethod.Directional,
                "explicit next action closes its same popup and advances focus from previous sidebar to actual timeline");
            Require(Unchanged() && composer.SelectionStart == 5 && composer.SelectionEnd == 9,
                "palette direction moves only focus and preserves the parked composer selection");

            (popup, query, results) = OpenAndSearch("focus previous workspace area");
            var backward = Find(results, previousLabel);
            Choose(popup, results, backward, "Shift+F6");
            WaitFor(() => Popup() is null && main.IsActive && start.IsFocused,
                "explicit previous action moves the actual timeline focus back to sidebar");
            (popup, query, results) = OpenAndSearch("focus previous workspace area");
            Choose(popup, results, Find(results, previousLabel), "Shift+F6");
            WaitFor(() => Popup() is null && main.IsActive && panel.IsFocused && !flyout.IsOpen,
                "previous action wraps from sidebar to the actual inspector control without opening its menu");
            (popup, query, results) = OpenAndSearch("focus next workspace area");
            Choose(popup, results, Find(results, nextLabel), "F6");
            WaitFor(() => Popup() is null && main.IsActive && start.IsFocused,
                "next action wraps inspector focus to sidebar");
            Require(Unchanged() && composer.SelectionStart == 5 && composer.SelectionEnd == 9,
                "all palette directions reuse logical focus cycle and preserve original route, draft, parked selection and history");

            // Closing the inspector while the prior sidebar remains focused
            // retires that stop; a later explicit move must use the visible regions.
            vm.IsRightPanelOpen = false;
            WaitFor(() => !panel.IsEffectivelyVisible && start.IsFocused, "real inspector has closed and its old focus target is hidden");
            (popup, query, results) = OpenAndSearch("focus previous workspace area");
            Choose(popup, results, Find(results, previousLabel), "Shift+F6");
            WaitFor(() => Popup() is null && main.IsActive && composer.IsFocused,
                "reverse action skips closed inspector and focuses the actual composer");
            Require(PersistentUnchanged() && composer.Text == originalDraft && !vm.IsRightPanelOpen &&
                composer.SelectionStart == 5 && composer.SelectionEnd == 9 && timeline.Offset == offset,
                "hidden-stop navigation preserves parked text, exact selection and conversation scroll");
            // Establish the editable-origin positive case with the same hidden
            // inspector: an ordinary composer Next must wrap to sidebar.
            (popup, query, results) = OpenAndSearch("focus next workspace area");
            Choose(popup, results, Find(results, nextLabel), "F6");
            WaitFor(() => Popup() is null && main.IsActive && start.IsFocused,
                "actual ordinary editable-origin action moves to sidebar");
            (popup, query, results) = OpenAndSearch("focus previous workspace area");
            Choose(popup, results, Find(results, previousLabel), "Shift+F6");
            WaitFor(() => Popup() is null && main.IsActive && composer.IsFocused,
                "actual reverse action returns to the same editor before synthetic composition");

            // Native raw F6 yields to a composing source. The modal can outlive
            // the arrival of synthetic preedit on that very prior presenter;
            // an explicit palette selection must not override it on return.
            CheckSyntheticComposition(beginWhileModal: true);
            Require(composer.IsFocused || composer.Focus(), "same editor is ready for focus-return composition");
            CheckSyntheticComposition(beginWhileModal: false);
            Require(start.Focus(), "restore noneditable source for explicit cancellation");
            (popup, query, results) = OpenAndSearch("focus next workspace area");
            Press(popup, Key.Escape, PhysicalKey.Escape);
            WaitFor(() => Popup() is null && main.IsActive && start.IsFocused,
                "escaping a visible focus command does not navigate");
            Require(PersistentUnchanged(), "ordinary cancellation has no durable side effects");

            // An explicit application navigation may replace the conversation
            // while a modal remains open. The now stale root may not claim a
            // directional focus action for the new visit.
            (popup, query, results) = OpenAndSearch("focus next workspace area");
            vm.SelectThreadCommand.Execute(store.GetThread(peer.ThreadId));
            WaitFor(() => vm.ActiveThread?.ThreadId == peer.ThreadId && composer.Text == peerDraft,
                "production navigation command replaced the original owner with the real peer");
            Pump(180);
            Require(ReferenceEquals(Popup(), popup) && query.IsFocused && query.Text == "focus next workspace area",
                "the original native action selection still belongs to the now-stale modal visit");
            var newTimeline = main.FindControl<MessagesTimeline>("Timeline")!.FindControl<ScrollViewer>("MessageScroll")!;
            var staleMoves = 0;
            newTimeline.GotFocus += (_, e) =>
            {
                if (ReferenceEquals(e.NewFocusedElement, newTimeline) && e.NavigationMethod == NavigationMethod.Directional) staleMoves++;
            };
            Choose(popup, results, Find(results, nextLabel), "F6");
            WaitFor(() => Popup() is null && main.IsActive,
                "stale action can close its original modal without opening another window");
            Pump(180);
            Require(staleMoves == 0 && !newTimeline.IsFocused && vm.ActiveThread?.ThreadId == peer.ThreadId &&
                composer.Text == peerDraft && PersistentUnchanged(),
                "retired visit cannot redirect the new conversation's focus or modify either owner");
            Console.WriteLine("native palette workspace focus accepted: actual next and previous palette selection shares directional cycle, wraps and skips hidden inspector; synthetic prior/focus-return preedit, cancellation and stale conversation refuse focus change, durable drafts and scroll preserved");

            void CheckSyntheticComposition(bool beginWhileModal)
            {
                Require(composer.IsFocused && composer.Text == originalDraft,
                    "the exact prior editor owns focus before physical command opening");
                var presenter = composer.GetVisualDescendants().OfType<TextPresenter>().Single();
                const string pending = "未确定";
                var (modal, modalQuery, list) = OpenAndSearch("focus next workspace area");
                Require(modalQuery.IsFocused && !composer.IsFocused && string.IsNullOrEmpty(presenter.PreeditText),
                    "actual native modal search has focus, original presenter is mounted and initially not composing");
                var reentryObserved = false;
                var directionalMoves = 0;
                void SeedCompositionOnReturn(object? sender, FocusChangedEventArgs args)
                {
                    if (!ReferenceEquals(args.NewFocusedElement, composer)) return;
                    reentryObserved = true;
                    presenter.PreeditText = pending;
                }
                void TrackDirectionalMove(object? sender, FocusChangedEventArgs args)
                {
                    if (ReferenceEquals(args.NewFocusedElement, start) && args.NavigationMethod == NavigationMethod.Directional)
                        directionalMoves++;
                }

                // In the first case, preedit already exists on the parked
                // presenter at the explicit choice. Reassert if the framework
                // itself refocuses the editor. In the second, a real focus
                // observer establishes it only during the native return.
                composer.GotFocus += SeedCompositionOnReturn;
                start.GotFocus += TrackDirectionalMove;
                try
                {
                    if (beginWhileModal) presenter.PreeditText = pending;
                    Require(modalQuery.IsFocused && (beginWhileModal ? presenter.PreeditText == pending :
                        string.IsNullOrEmpty(presenter.PreeditText)), "controlled synthetic preedit state immediately before selection");
                    Choose(modal, list, Find(list, nextLabel), "F6");
                    WaitFor(() => Popup() is null && main.IsActive,
                        "selection closes its real native command modal during synthetic editor composition");
                    Pump(140);
                    Require((beginWhileModal || reentryObserved) && presenter.PreeditText == pending &&
                        directionalMoves == 0 && !start.IsFocused && composer.Text == originalDraft &&
                        timeline.Offset == offset && PersistentUnchanged(),
                        "prior or synchronously established preedit prevents the palette from taking directional focus away");
                    Console.WriteLine($"native palette workspace focus synthetic preedit: {(beginWhileModal ? "prior-presenter" : "focus-return")} refused with original draft unchanged");
                }
                finally
                {
                    start.GotFocus -= TrackDirectionalMove;
                    composer.GotFocus -= SeedCompositionOnReturn;
                    presenter.PreeditText = "";
                }
            }

            bool PersistentUnchanged() => store.ReadComposerDraft(owner.ThreadId) == originalDraft &&
                store.ReadComposerDraft(peer.ThreadId) == peerDraft && store.ReadComposerQueue().Count == 0 &&
                store.ListThreads().Count == 2 && store.ListThreads().All(thread => thread.Turns.Count == 0) &&
                store.ReadSetting(historyKey) == picks && !vm.IsSettingsOpen && !vm.IsProjectDraftOpen && !vm.IsAddProjectOpen &&
                store.ReadProjectLocations().OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(locations) &&
                File.ReadAllBytes(source).SequenceEqual(bytes);
            bool Unchanged() => PersistentUnchanged() && vm.ActiveThread?.ThreadId == owner.ThreadId &&
                composer.Text == originalDraft && vm.ActiveRightPanelTab == originalTab &&
                timeline.Offset == offset && vm.IsRightPanelOpen && vm.IsSidebarOpen && !flyout.IsOpen;
            Window? Popup() => main.OwnedWindows.SingleOrDefault(child => child.IsVisible &&
                Named<TextBox>(child, "PaletteSearchBox") is not null);
            (Window, TextBox, ListBox) OpenAndSearch(string value)
            {
                main.KeyPress(Key.P, primary | RawInputModifiers.Shift, PhysicalKey.P, "p");
                WaitFor(() => Popup() is { } window && Named<TextBox>(window, "PaletteSearchBox") is { IsFocused: true } &&
                    Named<ListBox>(window, "PaletteResults") is { ItemCount: > 0 },
                    "actual physical command shortcut opens owned root");
                var popup = Popup()!;
                popup.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
                Pump(100);
                var input = Named<TextBox>(popup, "PaletteSearchBox")!;
                var list = Named<ListBox>(popup, "PaletteResults")!;
                WaitFor(() => input.IsFocused && string.IsNullOrEmpty(input.Text) &&
                    list.Items.Cast<object>().Any(item => Label(item) == "Search conversations" && Mounted(list, item)) &&
                    VisibleTexts(list).Contains("Search conversations"), "prior actual mounted root action is established");
                var previous = list.ItemsSource;
                popup.KeyTextInput(value);
                Pump(100);
                WaitFor(() =>
                {
                    if (input.Text != value || !input.IsFocused || list.ItemsSource is null ||
                        ReferenceEquals(list.ItemsSource, previous) ||
                        list.Items.Cast<object>().Any(item => Label(item) == "Search conversations") ||
                        VisibleTexts(list).Contains("Search conversations")) return false;
                    if (list.ItemCount == 0)
                        return list.SelectedIndex == -1 && VisibleTexts(popup).Contains("No matching commands.") &&
                            !list.GetVisualDescendants().OfType<ListBoxItem>().Any(row => row.IsEffectivelyVisible && row.DataContext is not null);
                    return !VisibleTexts(popup).Contains("Searching thread messages…") &&
                        list.Items.Cast<object>().Any(item => Mounted(list, item)) &&
                        VisibleTexts(popup).Contains("Use arrow keys to navigate, Enter to run, and Escape to close.");
                }, "actual filtered root has replaced its obsolete mounted actions and visibly settled");
                return (popup, input, list);
            }
            static object Find(ListBox list, string label) => list.Items.Cast<object>().Single(item => Label(item) == label);
            static void Choose(Window window, ListBox list, object action, string shortcut)
            {
                for (var i = 0; i <= list.ItemCount && !ReferenceEquals(list.SelectedItem, action); i++)
                    Press(window, Key.Down, PhysicalKey.ArrowDown);
                WaitFor(() => ReferenceEquals(list.SelectedItem, action) && list.GetVisualDescendants().OfType<ListBoxItem>().Any(row =>
                    row.IsEffectivelyVisible && row.Bounds.Width > 0 && row.Bounds.Height > 0 &&
                    ReferenceEquals(row.DataContext, action) && AutomationProperties.GetName(row) == Label(action) &&
                    AutomationProperties.GetHelpText(row)?.EndsWith(" · " + shortcut, StringComparison.Ordinal) == true),
                    "the exact searchable keyboard action is mounted, selected and exposes existing shortcut to accessibility");
                Press(window, Key.Enter, PhysicalKey.Enter);
            }
            static string? Label(object item) => item.GetType().GetProperty("Label")?.GetValue(item) as string;
            static bool Mounted(ListBox list, object item) => list.GetVisualDescendants().OfType<ListBoxItem>().Any(row =>
                row.IsEffectivelyVisible && row.Bounds.Width > 0 && row.Bounds.Height > 0 && ReferenceEquals(row.DataContext, item));
            static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, physical, null);
                if (window.IsVisible) window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump(100);
            }
        }
        finally
        {
            foreach (var popup in main.OwnedWindows.ToArray()) popup.Close();
            main.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            setLanguage.Invoke(null, [oldLanguage]);
        }

        static T? Named<T>(Window owner, string name) where T : Control =>
            owner.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.Name == name);
        static IEnumerable<string> VisibleTexts(Control control) => control.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible).Select(text => text.Text is { Length: > 0 } content ? content : string.Concat(
                text.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text) ?? []));
    }
}
