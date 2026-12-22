using System.Reflection;
using Avalonia;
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
    // Frozen useThreadListActions.test.ts:407: undo an ordinary new Snooze.
    internal static void NativeSidebarSingleSnoozeUndo()
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string Draft = "Unrelated active draft";
        var fixture = Directory.CreateTempSubdirectory("native-single-snooze-undo-");
        try
        {
            var db = Path.Combine(fixture.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:p", fixture.CreateSubdirectory("project").FullName);
            var foreground = store.CreateThread("p", "Fixture", "Foreground", Selection);
            var target = store.CreateThread("p", "Fixture", "Ordinary snooze target", Selection);
            var awake = new ThreadUiState(false, false, false, null, false, 2, "preserved branch", null);
            store.WriteThreadUiStates([new(target.ThreadId, awake)]);
            store.WriteComposerDraft(foreground.ThreadId, Draft);
            var workspace = new MainWindowViewModel(store) { IsSidebarOpen = true, IsSnoozedSectionOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", Hidden)!.Invoke(workspace.Settings, null);
            workspace.SelectThreadCommand.Execute(foreground);
            var sidebar = new WorkspaceSidebar { DataContext = workspace };
            var window = new Window { Width = 510, Height = 800, Content = sidebar };
            try
            {
                window.Show();
                window.Activate();
                Pump(270);
                Require(workspace.ActiveThread?.ThreadId == foreground.ThreadId && workspace.ComposerText == Draft &&
                    !workspace.IsBatchSelection && !workspace.IsSnoozed(target),
                    "the ordinary idle target starts awake beside the independently active draft");
                var undo = sidebar.FindControl<Button>("SidebarUndoBulkSnooze")!;
                var before = DateTimeOffset.UtcNow.AddHours(1);
                ChooseHour();
                var applied = peer.ReadThreadUiStates()[target.ThreadId];
                Require(applied.SnoozedUntil is { } expiry && expiry >= before &&
                    expiry <= DateTimeOffset.UtcNow.AddHours(1) && applied == (awake with { SnoozedUntil = expiry }) &&
                    InSnoozedShelf() && !peer.ReadThreadUiStates().ContainsKey(foreground.ThreadId) &&
                    workspace.ActiveThread?.ThreadId == foreground.ThreadId && workspace.ComposerText == Draft,
                    "the actual preset snoozes only the exact background row and preserves prior metadata and foreground draft");
                Require(undo.IsEffectivelyVisible && undo.IsEffectivelyEnabled && undo.CommandParameter is not null,
                    "native single sidebar snooze undo red: the actual ordinary preset offers a visible one-shot Undo");
                Require(sidebar.GetVisualDescendants().OfType<TextBlock>().Count(label => label.IsEffectivelyVisible &&
                    label.Text is "已暂缓 1 个会话" or "Snoozed 1 conversation") == 1 &&
                    window.InputHitTest(Center(undo, window)) is Visual hit && (hit == undo || undo.IsVisualAncestorOf(hit)),
                    "the single notice has the exact singular text and owns the actual Undo pointer target");
                var firstOffer = undo.CommandParameter;
                var command = undo.Command!;
                Click(window, undo, 180);
                Require(peer.ReadThreadUiStates()[target.ThreadId] == awake && !workspace.IsSnoozed(target) &&
                    !InSnoozedShelf() && !undo.IsEffectivelyVisible,
                    "one actual Undo wakes the exact original row and restores its untouched metadata");

                // Start a new real snooze with the same row. Replaying the old
                // token must not consume the new offer or touch the new deadline.
                ChooseHour();
                var second = peer.ReadThreadUiStates()[target.ThreadId];
                Require(undo.IsEffectivelyVisible && second.SnoozedUntil is not null && !ReferenceEquals(firstOffer, undo.CommandParameter),
                    "a later real snooze has an independent live undo notice");
                var secondOffer = undo.CommandParameter;
                command.Execute(firstOffer);
                Pump(70);
                Require(undo.IsEffectivelyVisible && ReferenceEquals(secondOffer, undo.CommandParameter) &&
                    peer.ReadThreadUiStates()[target.ThreadId] == second,
                    "a consumed older receipt cannot undo or replace the next offer");
                var peerRescheduled = awake with { SnoozedUntil = DateTimeOffset.UtcNow.AddDays(2), SortIndex = 90 };
                peer.WriteThreadUiStates([new(target.ThreadId, peerRescheduled)]);
                Click(window, undo, 190);
                command.Execute(secondOffer);
                Pump(70);
                var final = peer.ReadThreadUiStates();
                Require(final[target.ThreadId] == peerRescheduled && !final.ContainsKey(foreground.ThreadId) &&
                    !undo.IsEffectivelyVisible && workspace.IsSnoozed(target) && InSnoozedShelf() &&
                    workspace.ActiveThread?.ThreadId == foreground.ThreadId && workspace.ComposerText == Draft &&
                    peer.ReadComposerDraft(foreground.ThreadId) == Draft && peer.ReadComposerQueue().Count == 0 &&
                    peer.ListThreads().All(thread => thread.Turns.Count == 0),
                    "a peer's independent reschedule is never undone and neither active draft nor send queue changes");
                Console.WriteLine("Native single Snooze Undo: physical menu preset, one exact wake, stale receipt and peer reschedule preserved.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", Hidden)!.Invoke(workspace, null);
            }

            Button Row() => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == target.ThreadId);
            bool InSnoozedShelf() => sidebar.FindControl<ItemsControl>("SnoozedShelfRows")!.GetVisualDescendants()
                .OfType<Button>().Any(button => button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == target.ThreadId);
            void ChooseHour()
            {
                var row = Row();
                var point = Center(row, window);
                Require(window.InputHitTest(point) is Visual rowHit &&
                    ReferenceEquals(rowHit.FindAncestorOfType<Button>(includeSelf: true), row),
                    "the ordinary local row owns the physical context click point");
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                ContextMenu? menu = null;
                Await(() => (menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .SingleOrDefault(candidate => candidate.IsOpen)) is not null, "physical right-click opens the native row menu");
                var snooze = menu!.Items.OfType<MenuItem>().Single(item => item.Header is "暂缓" or "Snooze");
                Await(() => snooze.IsEffectivelyVisible && snooze.IsEffectivelyEnabled && snooze.Bounds.Width > 0,
                    "the ordinary Snooze submenu is laid out");
                var host = TopLevel.GetTopLevel(snooze)!;
                Require(snooze.Focus(), "the actual Snooze submenu receives focus");
                host.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                host.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                var hour = snooze.Items.OfType<MenuItem>().Single(item => item.Header is "1 小时" or "1 hour");
                Await(() => snooze.IsSubMenuOpen && hour.IsEffectivelyVisible && hour.IsAttachedToVisualTree() &&
                    hour.Bounds.Width > 0 && hour.Bounds.Height > 0, "physical Right opens the actual one-hour preset");
                var popup = TopLevel.GetTopLevel(hour)!;
                var middle = hour.TranslatePoint(new Point(hour.Bounds.Width / 2, hour.Bounds.Height / 2), popup)!.Value;
                Require(popup.InputHitTest(middle) is Visual itemHit && (itemHit == hour || hour.IsVisualAncestorOf(itemHit)),
                    "the one-hour preset owns its actual native popup click");
                popup.MouseMove(middle);
                popup.MouseDown(middle, MouseButton.Left);
                popup.MouseUp(middle, MouseButton.Left);
                Await(() => !menu!.IsOpen && workspace.IsSnoozed(target) && InSnoozedShelf(),
                    "the actual preset closes the menu and moves only its row into Snoozed");
                Pump(120);
            }
            static void Await(Func<bool> condition, string label)
            {
                for (var i = 0; i < 60 && !condition(); i++) Pump(20);
                Require(condition(), label);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
