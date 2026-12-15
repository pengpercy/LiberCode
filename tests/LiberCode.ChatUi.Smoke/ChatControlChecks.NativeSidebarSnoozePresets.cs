using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarSnoozePresets()
    {
        const string key = "sidebar.snooze-presets.v1";
        const string saved = "4:1080;2:1260;0:360;0:180";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-snooze-presets-");
        var path = Environment.GetEnvironmentVariable("PATH");
        var language = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText")!;
        var prior = (string)language.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.CreateSubdirectory("empty").FullName);
            var db = Path.Combine(fixture.FullName, "local.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:p", fixture.CreateSubdirectory("local").FullName);
            var source = store.CreateThread("p", "Fixture", "Preset target", Selection);
            var sibling = store.CreateThread("p", "Fixture", "Do not snooze", Selection);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            Window? window = null;
            WorkspaceSidebar? sidebar = null;
            MainWindowViewModel? vm = null;
            try
            {
                Open();
                var initial = OpenSnooze();
                var manage = initial.Items.OfType<MenuItem>().SingleOrDefault(i => i.Header is "Manage snooze presets…");
                Require(manage is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "an actual sidebar snooze menu must offer editable presets");
                Require(sidebar!.GetType().GetProperty("SnoozeClock", hidden) is not null, "instance owns the snooze clock");
                ActivateItem(manage!);
                var editor = Editor();
                Set(editor, 0, 5, "18:00");  // Monday
                Set(editor, 1, 3, "21:00");  // Tomorrow
                Set(editor, 2, 1, "360");    // After
                Set(editor, 3, 1, "180");
                Click(editor, Find<Button>(editor, "CancelSidebarSnoozePresets"));
                Require(!editor.IsVisible && peer.ReadSetting(key) is null, "cancel never writes the draft presets");
                editor = Manage();
                Set(editor, 0, 5, "18:00");
                Set(editor, 1, 3, "21:00");
                Set(editor, 2, 1, "360");
                Set(editor, 3, 1, "180");
                Click(editor, Find<Button>(editor, "SaveSidebarSnoozePresets"));
                Require(!editor.IsVisible && peer.ReadSetting(key) == saved, "native Save persists exactly four validated rows");

                editor = Manage();
                Set(editor, 0, 1, "4");
                peer.WriteSetting(key, "0:77");
                Click(editor, Find<Button>(editor, "SaveSidebarSnoozePresets"));
                Require(editor.IsVisible && Find<TextBlock>(editor, "SidebarSnoozePresetFeedback").IsEffectivelyVisible &&
                    peer.ReadSetting(key) == "0:77", "a peer edit is not overwritten by a stale open editor");
                Click(editor, Find<Button>(editor, "CancelSidebarSnoozePresets"));
                editor = Manage();
                Set(editor, 0, 5, "18:00");
                Set(editor, 1, 3, "21:00");
                Set(editor, 2, 1, "360");
                Set(editor, 3, 1, "180");
                Click(editor, Find<Button>(editor, "SaveSidebarSnoozePresets"));
                Require(!editor.IsVisible && peer.ReadSetting(key) == saved, "a fresh editor can save after a peer change");
                Close();
                Open();

                var choices = OpenSnooze();
                Require(choices.Items.OfType<MenuItem>().Select(item => item.Header?.ToString()).Take(4).SequenceEqual(
                    ["In 3 hours 23:00", "In 6 hours Thu 2:00", "Tomorrow 21:00", "Next week Mon 18:00"]),
                    "the real menu reads settings back in wake order and labels the rollover day");
                var obsolete = choices.Items.OfType<MenuItem>().ElementAt(1);
                choices.Close();
                peer.WriteSetting(key, "0:77");
                obsolete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump(80);
                Require(peer.ReadThreadUiStates().GetValueOrDefault(source.ThreadId)?.SnoozedUntil is null &&
                    peer.ReadThreadUiStates().GetValueOrDefault(sibling.ThreadId)?.SnoozedUntil is null,
                    "a stale popup cannot change either stored deadline");
                // Restore the actual editor's saved value after the intentional peer race.
                peer.WriteSetting(key, saved);
                choices = OpenSnooze();
                var replaced = choices.Items.OfType<MenuItem>().ElementAt(1);
                choices.Close();
                vm!.RenameThread(source, "Renamed preset target");
                Pump(130);
                replaced.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Require(peer.ReadThreadUiStates().GetValueOrDefault(source.ThreadId)?.SnoozedUntil is null,
                    "a replacement row with the same thread ID cannot inherit the old menu action");
                choices = OpenSnooze();
                ActivateItem(choices.Items.OfType<MenuItem>().ElementAt(1));
                var state = peer.ReadThreadUiStates();
                Require(state[source.ThreadId].SnoozedUntil == new DateTimeOffset(2032, 4, 8, 2, 0, 0, TimeSpan.Zero) &&
                    state.GetValueOrDefault(sibling.ThreadId)?.SnoozedUntil is null &&
                    peer.ListThreads().All(t => t.Turns.Count == 0), "actual preset click writes only the target's exact deadline");
                var peerMenu = OpenSnooze(sibling.ThreadId);
                var peerItem = peerMenu.Items.OfType<MenuItem>().ElementAt(1);
                peerMenu.Close();
                var peerWake = new ThreadUiState(false, false, false,
                    new DateTimeOffset(2032, 4, 10, 3, 0, 0, TimeSpan.Zero), false, 91, null, null);
                peer.WriteThreadUiStates([new(sibling.ThreadId, peerWake)]);
                peerItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump(90);
                Require(peer.ReadThreadUiStates()[sibling.ThreadId] == peerWake && peer.ReadSetting(key) == saved,
                    "a same-thread peer deadline and other UI state are preserved despite unchanged presets");
                Console.WriteLine("Native snooze presets: saved, reopened, sorted, exact click and stale writes refused.");
            }
            finally { Close(); }

            void Open()
            {
                vm = new MainWindowViewModel(store) { IsSidebarOpen = true };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                language.GetMethod("SetLanguage")!.Invoke(null, ["English"]);
                sidebar = new WorkspaceSidebar { DataContext = vm };
                typeof(WorkspaceSidebar).GetProperty("SnoozeClock", hidden)?.SetValue(sidebar, new SidebarPresetClock());
                window = new Window { Width = 410, Height = 860, Content = sidebar };
                window.Show();
                Pump(240);
            }

            void Close()
            {
                foreach (var child in window?.OwnedWindows.ToArray() ?? []) child.Close();
                window?.Close();
                if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                window = null;
                vm = null;
            }

            ContextMenu OpenSnooze(string? target = null)
            {
                var id = target ?? source.ThreadId;
                var row = sidebar!.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && b.Classes.Contains("threadRow") &&
                    b.DataContext is ThreadRow r && r.Thread.ThreadId == id);
                var owner = window!;
                owner.MouseMove(Center(row, owner));
                Pump(110);
                var actions = row.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Classes.Contains("rowActions"));
                var action = actions.Children.OfType<Button>().First();
                var hit = owner.InputHitTest(Center(action, owner)) as Visual;
                Require(action.IsEffectivelyVisible && hit is not null && (hit == action || action.IsVisualAncestorOf(hit)),
                    "the mounted snooze button owns its native hit");
                Click(owner, action);
                return owner.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>().Single(m => m.IsOpen);
            }

            Window Editor() => window!.OwnedWindows.Single(dialog => dialog.IsVisible && dialog.Name == "SidebarSnoozePresetEditor");
            Window Manage()
            {
                var menu = OpenSnooze();
                ActivateItem(menu.Items.OfType<MenuItem>().Single(i => i.Header is "Manage snooze presets…"));
                return Editor();
            }
            static T Find<T>(Window owner, string name) where T : Control =>
                owner.GetVisualDescendants().OfType<T>().Single(control => control.Name == name && control.IsEffectivelyVisible);
            static void Set(Window owner, int row, int index, string value)
            {
                Find<ComboBox>(owner, $"SidebarSnoozeMode{row}").SelectedIndex = index;
                Find<TextBox>(owner, $"SidebarSnoozeValue{row}").Text = value;
            }
            static void ActivateItem(MenuItem item)
            {
                var popup = TopLevel.GetTopLevel(item)!;
                var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
                popup.MouseMove(point);
                popup.MouseDown(point, MouseButton.Left);
                popup.MouseUp(point, MouseButton.Left);
                Pump(160);
            }
        }
        finally
        {
            language.GetMethod("SetLanguage")!.Invoke(null, [prior]);
            Environment.SetEnvironmentVariable("PATH", path);
            fixture.Delete(recursive: true);
        }
    }

    private sealed class SidebarPresetClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2032, 4, 7, 20, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
