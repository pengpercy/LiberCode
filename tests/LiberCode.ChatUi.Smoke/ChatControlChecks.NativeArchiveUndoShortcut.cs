using System.Reflection;
using Avalonia.Controls;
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
    // Frozen showThreadUndoNotice.test.ts:50, exercised through the actual desktop key route.
    internal static void NativeArchiveUndoShortcut()
    {
        var folder = Directory.CreateTempSubdirectory("archive-undo-shortcut-");
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        try
        {
            var db = Path.Combine(folder.FullName, "archive.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:undo", folder.FullName);
            var editor = store.CreateThread("undo", "Fixture", "Keep writing", Selection);
            var first = store.CreateThread("undo", "Fixture", "First archive", Selection);
            var second = store.CreateThread("undo", "Fixture", "Second archive", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = editor };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1280, Height = 830, DataContext = vm };
            try
            {
                window.Show();
                Pump(250);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var notice = sidebar.FindControl<Button>("SidebarUndoArchive")!;
                var input = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                Require(input.Focus(), "the native composer owns the unsent text");
                window.KeyTextInput("before");
                Pump(120);
                Archive(first.ThreadId);
                Require(input.Text == "before", "archiving a peer preserves this editor's undo history");
                Undo(repeat: true);
                Require(!Archived(first.ThreadId) && !notice.IsEffectivelyVisible && Row(first.ThreadId) is not null &&
                    input.Text == "before" && vm.ActiveThread?.ThreadId == editor.ThreadId,
                    "the visible archive notice claims Mod+Z before the focused composer and swallows held repeats");
                Undo();
                Require(string.IsNullOrEmpty(input.Text), "the next independent keypress reaches the editor's previous undo");

                Archive(first.ThreadId);
                window.KeyTextInput("typed after archive");
                Pump(120);
                Require(input.Text == "typed after archive", "a native input without KeyDown edits the composer");
                Undo();
                Require(Archived(first.ThreadId) && notice.IsEffectivelyVisible && string.IsNullOrEmpty(input.Text),
                    "input releases the gesture to text undo but leaves the explicit archive action intact");

                Archive(second.ThreadId);
                Undo();
                Require(Archived(first.ThreadId) && !Archived(second.ThreadId) && !notice.IsEffectivelyVisible,
                    "a replacement notice acquires a new shortcut and restores only the latest archive");

                Archive(second.ThreadId);
                vm.ToggleSidebarCommand.Execute(null);
                Pump(300);
                Require(!vm.IsSidebarOpen && input.Focus(), "collapse returns ownership to the editor");
                Undo();
                Require(Archived(second.ThreadId) && vm.HasSidebarArchiveUndo && vm.ActiveThread?.ThreadId == editor.ThreadId,
                    "a hidden notice cannot intercept editor undo");
                vm.ToggleSidebarCommand.Execute(null);
                Pump(300);
                Click(window, notice);
                using var reopened = new SqliteOrchestrationEngine(db);
                var states = reopened.ReadThreadUiStates();
                Require(states[first.ThreadId].IsArchived && !states[second.ThreadId].IsArchived &&
                    reopened.ListThreads().All(thread => thread.Turns.Count == 0) && reopened.ReadComposerQueue().Count == 0,
                    "the original explicit action remains usable and only the selected durable archive changes");
                Console.WriteLine("Native archive Undo: visible claim, held key, text release, replacement and collapsed sidebar.");

                bool Archived(string id) => store.ReadThreadUiStates()[id].IsArchived;
                Button? Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == id);

                void Archive(string id)
                {
                    var button = Row(id) ?? throw new InvalidOperationException("The peer conversation must be visible.");
                    var point = Center(button, window);
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Right);
                    window.MouseUp(point, MouseButton.Right);
                    Pump(130);
                    var menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single(menu => menu.IsOpen);
                    var archive = menu.Items.OfType<MenuItem>().Single(item => item.Header is "归档" or "Archive");
                    Require(archive.Focus(), "the real archive menu item accepts focus");
                    var host = TopLevel.GetTopLevel(archive)!;
                    host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                    host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                    Pump(160);
                    var confirm = window.OwnedWindows.Single(dialog => dialog.IsVisible);
                    Click(confirm, confirm.GetVisualDescendants().OfType<Button>().Single(item => item.IsDefault), 240);
                    Require(Archived(id) && notice.IsEffectivelyVisible && notice.IsEffectivelyEnabled &&
                        vm.ActiveThread?.ThreadId == editor.ThreadId && input.Focus(),
                        "the confirmed native menu archives the peer and offers Undo beside the active editor");
                }

                void Undo(bool repeat = false)
                {
                    Require(input.IsKeyboardFocusWithin, "Mod+Z starts in the real message input");
                    window.KeyPress(Key.Z, mod, PhysicalKey.Z, "z");
                    if (repeat) window.KeyPress(Key.Z, mod, PhysicalKey.Z, "z");
                    window.KeyRelease(Key.Z, mod, PhysicalKey.Z, "z");
                    Pump(180);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
