using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLauncherTyping()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string original = "Keep writing ";
        var folder = Directory.CreateTempSubdirectory("libercode-launcher-typing-");
        try
        {
            var db = Path.Combine(folder.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:launcher", folder.FullName);
            var thread = store.CreateThread("launcher", "Fixture", "Keep writing", Selection);
            var other = store.CreateThread("launcher", "Fixture", "Another draft", Selection);
            store.WriteComposerDraft(thread.ThreadId, original);
            store.WriteComposerDraft(other.ThreadId, "Unrelated");
            var workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var window = new MainWindow { Width = 1280, Height = 790, DataContext = workspace };
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            try
            {
                window.Show();
                workspace.IsRightPanelOpen = true;
                workspace.ActiveRightPanelTab = "";
                Pump(260);
                var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                var add = window.FindControl<Button>("AddPanelButton")!;
                var flyout = (Flyout)add.Flyout!;
                var menu = (StackPanel)flyout.Content!;
                Require(editor.Text == original && editor.Focus(), "the real editor owns its restored SQLite draft");
                editor.CaretIndex = 4;
                editor.SelectionStart = 0;
                editor.SelectionEnd = 4;
                OpenFromComposer();
                var popup = TopLevel.GetTopLevel(menu)!;
                popup.KeyPress(Key.A, mod, PhysicalKey.A, "a");
                popup.KeyRelease(Key.A, mod, PhysicalKey.A, "a");
                Pump(50);
                Require(flyout.IsOpen && menu.IsKeyboardFocusWithin && editor.Text == original,
                    "a modified key is not ordinary typing");
                popup.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
                Require(!flyout.IsOpen && editor.IsFocused && editor.Text == original &&
                        editor.SelectionStart == original.Length && editor.SelectionEnd == original.Length,
                    "an unclaimed launcher letter returns focus to the original draft end before platform text input");
                window.KeyTextInput("a");
                window.KeyRelease(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
                Pump(90);
                Require(editor.Text == original + "a" && workspace.ComposerText == editor.Text && !workspace.IsFilesTab,
                    "the native text event appends once without replacing a selection or opening a panel");
                window.KeyPress(Key.Z, mod, PhysicalKey.Z, null);
                window.KeyRelease(Key.Z, mod, PhysicalKey.Z, null);
                Pump(100);
                Require(editor.Text == original && workspace.ComposerText == original,
                    "one normal native undo restores the original draft");

                // Reproduce the edit, then use the actual owner transition to flush the
                // draft instead of assuming a wall-clock delay advances a headless timer.
                OpenFromComposer();
                TopLevel.GetTopLevel(menu)!.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
                window.KeyTextInput("a");
                window.KeyRelease(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
                Pump(90);
                Require(editor.Text == original + "a" && workspace.ComposerText == editor.Text,
                    "a fresh launcher visit produces exactly the same edit");
                OpenFromComposer();
                workspace.SelectThreadCommand.Execute(other);
                for (var i = 0; i < 120 && workspace.ActiveThread?.ThreadId != other.ThreadId; i++) Pump(20);
                Pump(140);
                Require(workspace.ActiveThread?.ThreadId == other.ThreadId && editor.Text == "Unrelated",
                    "switching the active draft replaces its owner while the launcher was open");
                if (flyout.IsOpen && menu.IsKeyboardFocusWithin)
                {
                    var stale = TopLevel.GetTopLevel(menu)!;
                    stale.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
                    stale.KeyTextInput("a");
                    stale.KeyRelease(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
                    Pump(100);
                }
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                Require(editor.Text == "Unrelated" && reopened.ReadComposerDraft(thread.ThreadId) == original + "a" &&
                    reopened.ReadComposerDraft(other.ThreadId) == "Unrelated" &&
                    reopened.ListThreads().All(item => item.Turns.Count == 0) && reopened.ReadComposerQueue().Count == 0,
                    "only the original draft persists the typed letter, with no changes to a different thread, queue or send");

                void OpenFromComposer()
                {
                    Require(editor.IsFocused && !flyout.IsOpen && add.IsEffectivelyVisible, "start on the real editor");
                    window.KeyPress(Key.T, mod, PhysicalKey.T, "t");
                    window.KeyRelease(Key.T, mod, PhysicalKey.T, "t");
                    Pump(210);
                    Require(flyout.IsOpen && menu.IsKeyboardFocusWithin, "the actual Add surface menu acquired keyboard focus");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
