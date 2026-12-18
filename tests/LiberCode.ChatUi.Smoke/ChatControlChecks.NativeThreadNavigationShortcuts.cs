using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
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
    // Frozen Sidebar.shortcuts.browser.test.tsx:48; this is the native
    // main-Composer Ctrl+E/Q slice, not browser routing or Mod+number.
    internal static void NativeThreadNavigationShortcuts()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string next = "keybindings:thread.next";
        const string previous = "keybindings:thread.previous";
        var root = Directory.CreateTempSubdirectory("native-thread-navigation-shortcuts-");
        try
        {
            var db = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:fixture", root.CreateSubdirectory("project").FullName);
            store.WriteSetting(next, "ctrl+e");
            store.WriteSetting(previous, "ctrl+q");
            store.WriteNewThreadDraft("fixture", "Unsent palette project draft", null);
            var rootThreads = Enumerable.Range(1, 3).Select(i =>
                store.CreateThread("fixture", "Fixture", $"Literal thread {i}", Selection)).ToArray();
            var drafts = rootThreads.Select((thread, index) => (thread.ThreadId, Literal: $"Unsent literal {index + 1}"))
                .ToDictionary(item => item.ThreadId, item => item.Literal);
            foreach (var (id, literal) in drafts) store.WriteComposerDraft(id, literal);
            var parent = rootThreads[0];
            var side = store.CreateLocalSideChat(parent.ThreadId, parent.ProjectId, "Own side chat", Selection,
                parent.RuntimeMode, parent.InteractionMode)!;
            Require(side.LocalSideChatParentId == parent.ThreadId, "preflight: real SQLite side row has exact parent ownership");
            store.WriteThreadUiStates(new[] { parent, side, rootThreads[1], rootThreads[2] }
                .Select((thread, index) => new KeyValuePair<string, ThreadUiState>(thread.ThreadId,
                    new(false, false, false, null, true, 10 + index * 10, null, null))));
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var shelf = vm.VisibleRecentThreads.Select(row => row.Thread).ToArray();
            var rows = shelf.Where(row => drafts.ContainsKey(row.ThreadId)).ToArray();
            Require(rows.Length == 3 && vm.Threads.Count == 4 && shelf.Select(row => row.ThreadId).SequenceEqual(
                    [parent.ThreadId, side.ThreadId, rootThreads[1].ThreadId, rootThreads[2].ThreadId]),
                "preflight: three exact top-level rows with a real visible side row interleaved before the second root");
            vm.ActiveThread = rows[0];
            var main = new MainWindow { Width = 1280, Height = 880, DataContext = vm };
            main.Show();
            main.Activate();
            try
            {
                var editor = main.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                FocusEditor(0);
                Require(reopened.ReadSetting(next) == "ctrl+e" && reopened.ReadSetting(previous) == "ctrl+q" &&
                    drafts.All(pair => reopened.ReadComposerDraft(pair.Key) == pair.Value) &&
                    !vm.IsSettingsOpen, "preflight: exact configured keys with focused main input and independent stored drafts");
                Console.WriteLine("Native configured thread navigation preflight passed.");
                var observed = 0;
                void ObserveRawChord(object? sender, KeyEventArgs args)
                {
                    if (args.Source is Visual routed && routed.GetSelfAndVisualAncestors().Contains(editor) &&
                        args.Key == Key.E && args.KeyModifiers == KeyModifiers.Control &&
                        args.PhysicalKey == PhysicalKey.E) observed++;
                }
                editor.AddHandler(InputElement.KeyDownEvent, ObserveRawChord,
                    RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
                try { Press(main, Key.E); }
                finally { editor.RemoveHandler(InputElement.KeyDownEvent, ObserveRawChord); }
                Pump(280);
                Require(observed > 0, "preflight: real Ctrl+E reached the exact focused TextBox route");
                Console.WriteLine("Native configured thread navigation exact chord received.");
                Require(vm.ActiveThread?.ThreadId == rows[1].ThreadId,
                    "Configured Ctrl+E did not move from the first to the second thread in the focused composer.");
                Require(vm.ActiveThread?.ThreadId != side.ThreadId, "the visible owned side row was never the neighboring target");
                FocusEditor(1);
                Press(main, Key.E);
                WaitFor(() => vm.ActiveThread?.ThreadId == rows[2].ThreadId, "second Ctrl+E selects third thread");
                FocusEditor(2);
                Press(main, Key.Q);
                WaitFor(() => vm.ActiveThread?.ThreadId == rows[1].ThreadId, "Ctrl+Q returns to second thread");
                FocusEditor(1);

                // Another real native widget can claim a primary digit.
                // Without the palette owner this digit would select rows[0].
                vm.OpenCommandPaletteCommand.Execute(null);
                Window? palette = null;
                WaitFor(() => (palette = typeof(MainWindow).GetField("_commandPalette", hidden)!.GetValue(main) as Window)
                    is { IsVisible: true }, "actual owned command palette opened");
                var picker = palette!;
                var paletteQuery = picker.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                var paletteItems = picker.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "PaletteResults");
                Require(paletteQuery.Focus(), "actual palette search owns focus");
                paletteQuery.Text = ">new thread in";
                WaitFor(() => (paletteItems.SelectedIndex = Array.FindIndex(Labels(), label =>
                    label is "在项目中新建会话…" or "New conversation in…")) >= 0, "real New conversation in chooser is available");
                picker.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                picker.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                WaitFor(() => paletteQuery.IsKeyboardFocusWithin && Labels().Contains("Fixture"),
                    "actual picker focused on its numbered local project choice");
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                picker.KeyPress(Key.D1, primary, PhysicalKey.Digit1, "1");
                // The picker may close on key down; key up then belongs to
                // the remaining desktop window, never a disposed TopLevel.
                if (picker.IsVisible) picker.KeyRelease(Key.D1, primary, PhysicalKey.Digit1, "1");
                else main.KeyRelease(Key.D1, primary, PhysicalKey.Digit1, "1");
                WaitFor(() => !picker.IsVisible && vm.IsNewThreadOpen && vm.NewThreadProject?.Id == "fixture" &&
                    vm.NewThreadPrompt == "Unsent palette project draft",
                    "focused native project chooser owns Mod+1 and opens its project draft");
                Require(vm.ActiveThread?.ThreadId == rows[1].ThreadId,
                    "the claimed primary digit did not select the sidebar's unrelated first row");
                vm.CloseOverlayCommand.Execute(null);
                main.Activate();
                FocusEditor(1);

                string[] Labels() => paletteItems.Items.Cast<object>().Select(item =>
                    (string)item.GetType().GetProperty("Label")!.GetValue(item)!).ToArray();

                vm.IsSidebarOpen = false;
                Pump(150);
                FocusEditor(1);
                Press(main, Key.E);
                Pump(150);
                Require(vm.ActiveThread?.ThreadId == rows[1].ThreadId, "a hidden shelf produces no navigation target");
                vm.IsSidebarOpen = true;

                using var tab = new TerminalTab("native-thread-navigation-inert", "Inert owned terminal", "");
                vm.Terminals.Add(tab);
                vm.ActiveTerminal = tab;
                vm.IsTerminalOpen = true;
                var canvas = main.FindControl<TerminalDrawer>("Terminal")!.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                WaitFor(() => canvas.IsEffectivelyVisible && canvas.Bounds.Height > 0 && canvas.Focus() && canvas.IsFocused,
                    "real terminal surface owns keyboard focus without a shell session");
                Press(main, Key.E);
                Press(main, Key.Q);
                Pump(120);
                Require(canvas.IsFocused && vm.ActiveThread?.ThreadId == rows[1].ThreadId,
                    "actual mounted terminal input does not navigate threads");
                vm.IsTerminalOpen = false;
                vm.ActiveTerminal = null;
                vm.Terminals.Remove(tab);

                vm.Settings.OpenPage("Keybindings");
                vm.IsSettingsOpen = true;
                SettingsWindow? settings = null;
                WaitFor(() => (settings = main.OwnedWindows.OfType<SettingsWindow>().SingleOrDefault(child => child.IsVisible))
                    is not null && vm.Settings.SelectedPage?.Name == "Keybindings",
                    "actual owned keybindings settings window opened");
                settings!.Activate();
                Record("Next", Key.E, next, "ctrl+e");
                Record("Previous", Key.Q, previous, "ctrl+q");
                Require(vm.ActiveThread?.ThreadId == rows[1].ThreadId,
                    "the actual Settings recorder consumed the same chords without switching conversations");
                settings.Close();
                main.Activate();
                FocusEditor(1);
                Press(main, Key.E);
                WaitFor(() => vm.ActiveThread?.ThreadId == rows[2].ThreadId, "recaptured binding works in the main composer");
                if (OperatingSystem.IsLinux())
                {
                    // Genuine competing opt-in: on Linux Mod+E is Ctrl+E.
                    vm.Settings.OpenPage("Keybindings");
                    vm.IsSettingsOpen = true;
                    SettingsWindow? usageSetup = null;
                    WaitFor(() => (usageSetup = main.OwnedWindows.OfType<SettingsWindow>().SingleOrDefault(child => child.IsVisible))
                        is not null && vm.Settings.SelectedPage?.Name == "Keybindings", "real settings opens before collision check");
                    usageSetup!.Activate();
                    var enable = usageSetup.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "EnableUsageOpenShortcut");
                    PressButton(usageSetup, enable);
                    WaitFor(() => reopened.ReadSetting("keybindings:usage.open") == "mod+e", "real control stores the competing Usage binding");
                    usageSetup.Close();
                    main.Activate();
                    FocusEditor(2);
                    // Start on the middle row, where navigation would have an actual target.
                    vm.ActiveThread = rows[1];
                    FocusEditor(1);
                    Press(main, Key.E);
                    WaitFor(() => vm.IsSettingsOpen && vm.Settings.SelectedPage?.Name == "Usage" &&
                        main.OwnedWindows.OfType<SettingsWindow>().Any(child => child.IsVisible),
                        "pre-existing Usage owns the competing Ctrl+E instead of navigating");
                    Require(vm.ActiveThread?.ThreadId == rows[1].ThreadId && reopened.ReadSetting(next) == "ctrl+e",
                        "collision did not erase the independently configured navigation preference");
                }
                Require(drafts.All(pair => reopened.ReadComposerDraft(pair.Key) == pair.Value) &&
                    reopened.ReadNewThreadDraft("fixture")?.Body == "Unsent palette project draft" &&
                    reopened.ReadComposerQueue().Count == 0 &&
                    reopened.ListThreads().Count == 4 && reopened.ListThreads().All(thread => thread.Turns.Count == 0) &&
                    reopened.GetThread(side.ThreadId)?.LocalSideChatParentId == parent.ThreadId,
                    "navigation and recording preserve exact drafts, do not send and do not add threads");
                Console.WriteLine("Native configured thread navigation and Settings ownership passed.");

                void FocusEditor(int index)
                {
                    WaitFor(() => main.IsActive && vm.ActiveThread?.ThreadId == rows[index].ThreadId &&
                        editor.IsEffectivelyVisible && editor.IsEffectivelyEnabled &&
                        editor.Text == drafts[rows[index].ThreadId], "the exact draft is mounted in the actual active main composer");
                    var point = Center(editor, main);
                    Require(main.InputHitTest(point) is Visual hit &&
                        (ReferenceEquals(hit, editor) || editor.IsVisualAncestorOf(hit)), "physical click targets exact editor");
                    main.MouseMove(point);
                    main.MouseDown(point, MouseButton.Left);
                    main.MouseUp(point, MouseButton.Left);
                    Require(editor.IsFocused, "physical click actually focuses the main editor");
                }

                void Record(string name, Key key, string storage, string expected)
                {
                    var panel = settings!;
                    var reset = panel.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ResetThread" + name + "Shortcut");
                    var record = panel.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "RecordThread" + name + "Shortcut");
                    var idle = record.Content?.ToString();
                    PressButton(panel, reset);
                    WaitFor(() => reopened.ReadSetting(storage) == "off", "actual visible reset writes only the chosen key");
                    PressButton(panel, record);
                    WaitFor(() => record.IsFocused && record.Content?.ToString() is { Length: > 0 } armed && armed != idle,
                        "physical click arms the actual settings key recorder");
                    Press(panel, key);
                    WaitFor(() => reopened.ReadSetting(storage) == expected && vm.ActiveThread?.ThreadId == rows[1].ThreadId,
                        "actual focused recorder persists the exact control chord without routing it to the other window");

                }

                void PressButton(SettingsWindow panel, Button button)
                {
                    button.BringIntoView();
                    WaitFor(() => panel.IsActive && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                        button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                        panel.InputHitTest(Center(button, panel)) is Visual hit &&
                        (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "actual settings button is under the pointer");
                    Click(panel, button);
                }
            }
            finally
            {
                foreach (var child in main.OwnedWindows.ToArray()) child.Close();
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }

        static void Press(Window window, Key key)
        {
            var physical = key == Key.E ? PhysicalKey.E : PhysicalKey.Q;
            window.KeyPress(key, RawInputModifiers.Control, physical, null);
            window.KeyRelease(key, RawInputModifiers.Control, physical, null);
        }
    }
}
