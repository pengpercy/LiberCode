using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen useThreadListActions.test.ts:645: reschedule one plus one fresh snooze.
    internal static void NativeSidebarBulkSnooze()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-bulk-snooze-");
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.CreateSubdirectory("empty").FullName);
            var db = Path.Combine(fixture.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:p", fixture.CreateSubdirectory("local").FullName);
            var first = store.CreateThread("p", "Fixture", "Already snoozed", Selection);
            var fresh = store.CreateThread("p", "Fixture", "Fresh", Selection);
            var untouched = store.CreateThread("p", "Fixture", "Unselected", Selection);
            var prior = new DateTimeOffset(2099, 1, 1, 8, 0, 0, TimeSpan.Zero);
            var asleep = new ThreadUiState(false, false, false, prior, false, 5, "preserved", null);
            var awake = new ThreadUiState(false, false, false, null, true, 1, null, null);
            store.WriteThreadUiStates([new(first.ThreadId, asleep), new(fresh.ThreadId, awake)]);
            var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, IsSnoozedSectionOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.SelectThreadCommand.Execute(fresh);
            vm.ComposerText = "keep this draft";
            var sidebar = new WorkspaceSidebar { DataContext = vm };
            var window = new Window { Width = 380, Height = 800, Content = sidebar };
            try
            {
                window.Show();
                Pump(260);
                Mark(first.ThreadId);
                Mark(fresh.ThreadId);
                Require(vm.SelectedThreads.Select(t => t.ThreadId).ToHashSet().SetEquals([first.ThreadId, fresh.ThreadId]),
                    "real modifier marks span Snoozed and Active");
                var row = Row(fresh.ThreadId);
                row.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = InputElement.ContextRequestedEvent });
                Pump(110);
                var menu = window.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>().Single(m => m.IsOpen);
                var snooze = menu.Items.OfType<MenuItem>().SingleOrDefault(m => m.Header is "暂缓" or "Snooze");
                Require(snooze is { IsEnabled: true, HasSubMenu: true },
                    "the native multi-selection menu offers a shared snooze deadline");
                var hour = snooze!.Items.OfType<MenuItem>().Single(m => m.Header is "1 小时" or "1 hour");
                menu.Close();
                var before = DateTimeOffset.UtcNow.AddHours(1);
                hour.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump(240);
                using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                var applied = peer.ReadThreadUiStates();
                var until = applied[fresh.ThreadId].SnoozedUntil;
                Require(until >= before && until <= DateTimeOffset.UtcNow.AddHours(1) &&
                    applied[first.ThreadId] == (asleep with { SnoozedUntil = until }) &&
                    applied[fresh.ThreadId] == (awake with { SnoozedUntil = until }) &&
                    !applied.ContainsKey(untouched.ThreadId) && !vm.IsBatchSelection,
                    "one menu action writes the same new deadline for precisely the two marked conversations");
                var undo = sidebar.FindControl<Button>("SidebarUndoBulkSnooze")!;
                Require(undo.IsEffectivelyVisible && undo.IsEffectivelyEnabled &&
                    sidebar.GetVisualDescendants().OfType<TextBlock>().Count(label => label.IsEffectivelyVisible &&
                        label.Text is "已暂缓 2 个会话" or "Snoozed 2 conversations") == 1 &&
                    window.InputHitTest(Center(undo, window)) is Visual hit && (hit == undo || undo.IsVisualAncestorOf(hit)),
                    "one notice reports two changes and offers a clickable Undo");
                var offer = undo.CommandParameter;
                Click(window, undo, 250);
                var restored = peer.ReadThreadUiStates();
                Require(restored[first.ThreadId] == asleep && restored[fresh.ThreadId] == awake &&
                    !restored.ContainsKey(untouched.ThreadId) && !undo.IsEffectivelyVisible &&
                    vm.IsSnoozed(first) && !vm.IsSnoozed(fresh) &&
                    vm.ActiveThread?.ThreadId == fresh.ThreadId && vm.ComposerText == "keep this draft",
                    "one Undo restores the prior wake, clears the fresh one and preserves the active draft");
                Mark(first.ThreadId);
                Mark(fresh.ThreadId);
                Row(fresh.ThreadId).RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = InputElement.ContextRequestedEvent });
                Pump(110);
                var second = window.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>().Single(m => m.IsOpen);
                var halfHour = second.Items.OfType<MenuItem>().Single(m => m.Header is "暂缓" or "Snooze")
                    .Items.OfType<MenuItem>().Single(m => m.Header is "30 分钟" or "30 minutes");
                second.Close();
                halfHour.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump(180);
                undo.Command!.Execute(offer);
                Require(offer is not null && !ReferenceEquals(offer, undo.CommandParameter) &&
                    undo.IsEffectivelyVisible && vm.IsSnoozed(first) && vm.IsSnoozed(fresh),
                    "an obsolete Undo cannot consume the next offer");
                var peerWake = asleep with { SnoozedUntil = null };
                var late = awake with { SnoozedUntil = prior.AddDays(1), SortIndex = 9 };
                peer.WriteThreadUiStates([new(first.ThreadId, peerWake), new(fresh.ThreadId, late)]);
                Click(window, undo, 250);
                var actual = peer.ReadThreadUiStates();
                Require(actual[first.ThreadId] == peerWake && actual[fresh.ThreadId] == late &&
                    !vm.IsSnoozed(first) && vm.SnoozedThreads.Single(r => r.Thread.ThreadId == fresh.ThreadId).SnoozedUntil == late.SnoozedUntil &&
                    !undo.IsEffectivelyVisible, "refused Undo shows the peer wake and reschedule without writing either row");
                hour.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                undo.Command?.Execute(undo.CommandParameter);
                Pump(100);
                Require(peer.ReadThreadUiStates()[fresh.ThreadId] == late &&
                    !undo.IsEffectivelyVisible && peer.ListThreads().All(t => t.Turns.Count == 0),
                    "late menu and consumed Undo cannot replace an independently scheduled wake or submit a turn");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>()
                .Single(b => b.IsEffectivelyVisible && b.Classes.Contains("threadRow") &&
                    b.DataContext is ThreadRow r && r.Thread.ThreadId == id);
            void Mark(string id)
            {
                var point = Center(Row(id), window);
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.MouseDown(point, MouseButton.Left, mod);
                window.MouseUp(point, MouseButton.Left, mod);
                Pump(100);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            fixture.Delete(recursive: true);
        }
    }
}
