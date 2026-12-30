using Avalonia;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarShortcut()
    {
        const string draft = "Keep this draft intact.";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("sidebar-keys", "Fixture", "Sidebar shortcuts", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var window = new MainWindow { Width = 1200, Height = 740, DataContext = vm };
        window.Show();
        try
        {
            var pane = window.FindControl<Grid>("PaneGrid")!;
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var toggle = window.FindControl<Grid>("LeadingToolbar")!.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, vm.ToggleSidebarCommand));
            vm.ComposerText = draft;
            Pump(260);
            double Width() => pane.ColumnDefinitions[0].Width.Value;
            var width = Width();
            Require(width >= 200 && sidebar.IsEffectivelyVisible && vm.IsSidebarOpen &&
                    editor.Focus() && editor.Text == draft, "the real composer and sidebar are mounted with an unsent draft");
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            void Down(RawInputModifiers modifiers) => window.KeyPress(Key.B, modifiers, PhysicalKey.B, "b");
            void Up(RawInputModifiers modifiers) => window.KeyRelease(Key.B, modifiers, PhysicalKey.B, "b");
            void Press(RawInputModifiers modifiers)
            {
                Down(modifiers);
                Up(modifiers);
                Pump(260);
            }

            editor.SelectionStart = 5;
            editor.SelectionEnd = 9;
            Press(primary);
            Require(editor.IsFocused && editor.SelectedText == "this" && vm.IsSidebarOpen && sidebar.IsEffectivelyVisible,
                "a nonempty composer selection owns the formatting chord instead of collapsing navigation");
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 9;
            Press(primary | RawInputModifiers.Shift);
            Require(vm.IsSidebarOpen && editor.IsFocused && editor.SelectionStart == editor.SelectionEnd,
                "an extra modified chord does not toggle the sidebar");
            // This chord now opens details; dismiss it before testing the sidebar outside a popup.
            Press(primary | RawInputModifiers.Shift);
            Down(primary);
            Pump(260);
            Require(!vm.IsSidebarOpen && !sidebar.IsEffectivelyVisible && Width() == 0,
                "primary B with a collapsed composer selection hides the actual sidebar");
            Down(primary);
            Pump(260);
            Require(!vm.IsSidebarOpen && editor.IsFocused && editor.CaretIndex == 9,
                "holding the key cannot oscillate the sidebar or displace the draft caret");
            Up(primary);
            Press(primary);
            Require(vm.IsSidebarOpen && sidebar.IsEffectivelyVisible && editor.IsFocused,
                "a fresh chord reopens the hidden sidebar from the editor");
            Near(Width(), width, "the restored sidebar keeps its prior width");
            Require(toggle.Focus() && toggle.IsFocused, "the ordinary toolbar can own keyboard focus without an editor");
            Press(primary);
            Require(!vm.IsSidebarOpen && !sidebar.IsEffectivelyVisible && Width() == 0,
                "primary B also works with no text input focused");
            Press(primary);
            Require(vm.IsSidebarOpen && sidebar.IsEffectivelyVisible && vm.ComposerText == draft && editor.Text == draft &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "only sidebar visibility changes, leaving the unsent draft and conversation untouched");
        }
        finally { window.Close(); }

        if (OperatingSystem.IsLinux())
        {
            CheckTerminalSidebarShortcut(mac: true);
            CheckTerminalSidebarShortcut(mac: false);
            Console.WriteLine("Terminal sidebar chord: injected Mac and Linux, F6 local, redirected bytes 2 and 1.");
            Console.WriteLine("Native sidebar F6 regression: both injected policies retain exact Linux ESC[17~ bytes before physical Ctrl+B and Ctrl+A, without an extra byte.");
        }
        CheckSidebarShortcutAssignment();
    }

    private static void CheckSidebarShortcutAssignment()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-sidebar-shortcut-assignment";
        const string key = "client.shortcuts.sidebarToggle";
        const string draft = "Leave this unsent while changing the keybinding.";
        using var fixture = new TempInspectorFindDirectory();
        var path = Path.Combine(fixture.Root.FullName, "shortcut.sqlite");
        string id;
        using (var seed = new SqliteOrchestrationEngine(path))
        {
            seed.WriteSetting("project.location:" + project, fixture.Root.FullName);
            seed.WriteSetting("providers.enableUpdateChecks", "false");
            seed.WriteSetting("providers.configured", "[]");
            id = seed.CreateThread(project, "Fixture", "Shortcut assignment", Selection).ThreadId;
            seed.WriteComposerDraft(id, draft);
        }

        Mount((window, vm, toggle, openSettings, closeSettings, press, value) =>
        {
            press();
            Require(!vm.IsSidebarOpen && value() is null, "clean workspace has the real default Mod+B assignment without storing it");
            press();
            Require(vm.IsSidebarOpen, "default Mod+B reopens the sidebar before editing the assignment");
            var settings = openSettings();
            var assignment = AssignmentSwitch(settings);
            Require(assignment is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, IsChecked: true },
                "native sidebar shortcut unassign red: the real Keybindings page exposes an Unassign action for Sidebar Toggle");
            SettingClick(settings, assignment!);
            WaitFor(() => assignment!.IsChecked == false && value() == "false",
                "physically unassigning the chord immediately commits the disabled preference");
            closeSettings(settings);
            press();
            Require(vm.IsSidebarOpen, "unassigned physical Mod+B no longer toggles the mounted sidebar");
            Click(window, toggle);
            Require(!vm.IsSidebarOpen, "ordinary sidebar toolbar click remains active without a keybinding");
            Click(window, toggle);
            Require(vm.IsSidebarOpen, "toolbar can also reopen the sidebar while Mod+B is unassigned");
        });

        Mount((_, vm, _, openSettings, closeSettings, press, value) =>
        {
            press();
            Require(vm.IsSidebarOpen && value() == "false", "a fresh desktop owner reads the unassigned shortcut from the same store");
            var settings = openSettings();
            var assignment = AssignmentSwitch(settings);
            Require(assignment is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, IsChecked: false },
                "reopened actual Settings shows the available Restore default action for the unassigned chord");
            SettingClick(settings, assignment!);
            WaitFor(() => assignment!.IsChecked == true && value() == "true",
                "physically restoring the default commits the enabled preference");
            closeSettings(settings);
            press();
            Require(!vm.IsSidebarOpen, "restoring the default makes the original physical Mod+B work again");
            press();
            Require(vm.IsSidebarOpen, "the restored shortcut reopens the same sidebar without touching the conversation");
        });

        void Mount(Action<MainWindow, MainWindowViewModel, Button, Func<SettingsWindow>, Action<SettingsWindow>, Action, Func<string?>> check)
        {
            using var owner = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var vm = new MainWindowViewModel(owner) { IsSidebarOpen = true, ActiveThread = owner.GetThread(id) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1200, Height = 760, DataContext = vm };
            try
            {
                window.Show(); window.Activate();
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var toggle = window.FindControl<Grid>("LeadingToolbar")!.GetVisualDescendants().OfType<Button>()
                    .Single(button => ReferenceEquals(button.Command, vm.ToggleSidebarCommand));
                WaitFor(() => window.IsActive && toggle.IsEffectivelyVisible && vm.ComposerText == draft,
                    "the local desktop owner mounts its actual toolbar and unsent persisted draft");
                check(window, vm, toggle, OpenSettings, CloseSettings, Press, () => observer.ReadSetting(key));
                Require(vm.ActiveThread?.ThreadId == id && vm.ComposerText == draft && observer.ReadComposerDraft(id) == draft &&
                    observer.GetThread(id)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0,
                    "shortcut assignment and visibility preserve exact active draft, transcript and queue");

                SettingsWindow OpenSettings()
                {
                    vm.Settings.OpenPage("Keybindings");
                    var actual = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.ToggleSettingsCommand));
                    Click(window, actual);
                    SettingsWindow? settings = null;
                    WaitFor(() => vm.IsSettingsOpen && (settings = window.OwnedWindows.OfType<SettingsWindow>()
                        .SingleOrDefault(candidate => candidate.IsVisible)) is { IsActive: true },
                        "the real footer button opens the owned Keybindings Settings window");
                    return settings!;
                }

                void CloseSettings(SettingsWindow settings)
                {
                    settings.Close(); window.Activate();
                    WaitFor(() => !vm.IsSettingsOpen && window.IsActive, "closing actual Settings returns to the main shell");
                }

                void Press()
                {
                    Require(toggle.IsFocused || toggle.Focus(), "the real toolbar receives keyboard focus outside the composer");
                    var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(Key.B, modifier, PhysicalKey.B, "b");
                    window.KeyRelease(Key.B, modifier, PhysicalKey.B, "b");
                    Pump(160);
                }
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }

        static ToggleSwitch? AssignmentSwitch(SettingsWindow window) => window.GetVisualDescendants().OfType<ToggleSwitch>()
            .SingleOrDefault(control => control.IsEffectivelyVisible && control.DataContext is SettingRowViewModel
                { Name: "侧边栏切换快捷键" or "Sidebar toggle shortcut" });

        static void SettingClick(SettingsWindow settings, Button button)
        {
            button.BringIntoView();
            Pump(130);
            var hit = settings.InputHitTest(Center(button, settings)) as Visual;
            Require(hit is not null && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                "the visible shortcut action receives the actual Settings pointer hit");
            Click(settings, button);
        }
    }

    private static void CheckTerminalSidebarShortcut(bool mac)
    {
        // Frozen keybindings.test.ts:492,508. Only the sidebar policy varies; the byte reader
        // is a local redirected process, not a user shell, and no global OS state changes.
        using var tab = new TerminalTab("sidebar-keys", "Local byte reader", "");
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("terminal-keys", "Fixture", "Sidebar", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true)
        {
            ActiveThread = thread, ActiveTerminal = tab, IsTerminalOpen = true, IsRightPanelOpen = false,
            IsSidebarOpen = true, IsThreadDetailsOpen = false, ComposerText = "unsent"
        };
        vm.Terminals.Add(tab);
        var window = (MainWindow)typeof(MainWindow).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            null, [typeof(bool)], null)!.Invoke([mac]);
        window.Width = 1280;
        window.Height = 800;
        window.DataContext = vm;
        var fixture = Directory.CreateTempSubdirectory("lc-sidebar-keys-");
        try
        {
            using var session = AttachControlByteReader(tab, fixture);
            window.Show();
            window.Activate();
            Pump(320);
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var pane = window.FindControl<Grid>("PaneGrid")!;
            var width = pane.ColumnDefinitions[0].Width.Value;
            var add = drawer.FindControl<Button>("TerminalAddButton")!;
            var toolbar = window.FindControl<Grid>("LeadingToolbar")!.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, vm.ToggleSidebarCommand));
            Require(window.IsActive && width >= 200 && sidebar.IsEffectivelyVisible && toolbar.Focus() && toolbar.IsFocused,
                "the workspace toolbar is mounted beside the open sidebar");
            void Down(RawInputModifiers mods) => window.KeyPress(Key.B, mods, PhysicalKey.B, "b");
            void Up(RawInputModifiers mods) => window.KeyRelease(Key.B, mods, PhysicalKey.B, "b");
            void Press(RawInputModifiers mods) { Down(mods); Up(mods); }
            const RawInputModifiers meta = RawInputModifiers.Meta;
            var primary = mac ? meta : RawInputModifiers.Control;
            Press(primary);
            Require(!vm.IsSidebarOpen, "the same injected policy already works outside the terminal");
            Press(primary);
            Pump(320);
            Require(vm.IsSidebarOpen && add.Focus() && add.IsFocused, "the drawer toolbar owns the next press");
            Press(meta);
            Require(vm.IsSidebarOpen && canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, tab) &&
                canvas.Focus() && canvas.IsFocused, "a drawer button is not the terminal input surface");
            Press(meta | RawInputModifiers.Shift);
            window.KeyPress(Key.ImeProcessed, meta, PhysicalKey.B, "b");
            window.KeyRelease(Key.ImeProcessed, meta, PhysicalKey.B, "b");
            Require(vm.IsSidebarOpen && !vm.IsThreadDetailsOpen && canvas.IsFocused, "modified and IME keys stay local");
            Down(meta);
            Require(vm.IsSidebarOpen != mac, "focused terminal: only the Mac Cmd+B chord hides the sidebar");
            Down(meta);
            Up(meta);
            Pump(320);
            Require(vm.IsSidebarOpen != mac && sidebar.IsEffectivelyVisible != mac && canvas.IsFocused &&
                pane.ColumnDefinitions[0].Width.Value == (mac ? 0 : width), "held Cmd+B cannot toggle twice or move focus");
            window.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
            window.KeyRelease(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
            Require(canvas.IsFocused && vm.IsSidebarOpen != mac, "F6 stays in the terminal after the sidebar chord");
            Press(meta);
            Pump(320);
            Require(vm.IsSidebarOpen && sidebar.IsEffectivelyVisible && canvas.IsFocused, "a fresh press restores the sidebar");
            Near(pane.ColumnDefinitions[0].Width.Value, width, "terminal shortcut restores the same sidebar width");
            // The actual Linux canvas intentionally forwards plain F6 even
            // under an injected Mac shell shortcut policy. Assert the exact
            // existing five-byte frame before the next original physical key.
            Require(Enumerable.Range(0, 5).Select(row =>
                    tab.ScreenBuffer.ExtractText(row, 0, row, 35, 0).Trim())
                .SequenceEqual(["BYTE=27", "BYTE=91", "BYTE=49", "BYTE=55", "BYTE=126"]) &&
                tab.ScreenBuffer.ExtractText(5, 0, 5, 35, 0).Trim().Length == 0,
                "the exact intentional Linux F6 frame precedes Ctrl+B without another byte");
            Press(RawInputModifiers.Control);
            Require(ReadControlByte(tab, 5, 2), "Ctrl+B reaches the terminal as the tmux prefix on both policies");
            if (!mac)
            {
                // Exact frozen Linux sequence: the focused terminal owns Ctrl+B;
                // then the same physical key on the mounted outside toolbar
                // collapses the sidebar. Focus the button without invoking it.
                Require(vm.IsSidebarOpen && sidebar.IsEffectivelyVisible && canvas.IsFocused &&
                    ReferenceEquals(canvas.Session, tab) && pane.ColumnDefinitions[0].Width.Value == width,
                    "frozen Mod+B leaves the focused Linux terminal sidebar expanded and unchanged");
                Require(toolbar.IsEffectivelyVisible && toolbar.Focus() && toolbar.IsFocused && !canvas.IsFocused,
                    "the actual mounted outside toolbar button now owns keyboard focus");
                Press(RawInputModifiers.Control);
                Pump(320);
                Require(!vm.IsSidebarOpen && !sidebar.IsEffectivelyVisible && toolbar.IsFocused &&
                    pane.ColumnDefinitions[0].Width.Value == 0 &&
                    tab.ScreenBuffer.ExtractText(6, 0, 6, 35, 0).Trim().Length == 0,
                    "same physical outside Mod+B collapses the sidebar without adding a terminal byte");
                Press(RawInputModifiers.Control);
                Pump(320);
                Require(vm.IsSidebarOpen && sidebar.IsEffectivelyVisible && toolbar.IsFocused &&
                    canvas.Focus() && canvas.IsFocused && ReferenceEquals(canvas.Session, tab),
                    "a fresh outside chord restores the sidebar and original terminal owner");
                Near(pane.ColumnDefinitions[0].Width.Value, width, "the exact outside cycle restores the same original sidebar width");
            }
            window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            Require(ReadControlByte(tab, 6, 1) && vm.IsSidebarOpen && canvas.IsFocused && vm.ComposerText == "unsent" &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "no duplicate byte, draft mutation or conversation change");
            if (!mac) Pump(160);
            Require(tab.ScreenBuffer.ExtractText(7, 0, 7, 35, 0).Trim().Length == 0,
                "outside key sent no extra terminal byte after the exact F6, Ctrl+B and Ctrl+A sequence");
            if (!mac)
                Console.WriteLine("Native frozen sidebar :25: focused Linux terminal Ctrl+B retained the expanded sidebar and byte 0x02; same key outside collapsed without an additional byte.");
        }
        finally
        {
            window.Close();
            fixture.Delete();
        }
    }
}
