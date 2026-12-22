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
    // Frozen useThreadListActions.test.ts:493, local pinned + live snoozed subset.
    internal static void NativeSidebarBulkSettle()
    {
        CheckNativeSidebarBulkSettle(refuseFirst: false);
        CheckNativeSidebarBulkSettle(refuseFirst: true);
    }

    private static void CheckNativeSidebarBulkSettle(bool refuseFirst)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-sidebar-bulk-settle";
        const string draft = "Keep the unmarked foreground draft.";
        using var root = new TempInspectorFindDirectory();
        var db = Path.Combine(root.Root.FullName, "fixture.db");
        using var owner = new SqliteOrchestrationEngine(db);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        owner.WriteSetting("project.location:" + project, root.Root.FullName);
        owner.WriteSetting("providers.enableUpdateChecks", "false");
        owner.WriteSetting("providers.configured", "[]");
        var first = owner.CreateThread(project, "Fixture", "Ranked pin", Selection);
        var second = owner.CreateThread(project, "Fixture", "Sleeping row", Selection);
        var neighbor = owner.CreateThread(project, "Fixture", "Unmarked draft", Selection);
        owner.WriteComposerDraft(neighbor.ThreadId, draft);
        var deadline = new DateTimeOffset(2099, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var pinned = new ThreadUiState(true, false, false, null, false, 17, null, null);
        var asleep = new ThreadUiState(false, false, false, deadline, false, 5, null, null);
        owner.WriteThreadUiStates([new(first.ThreadId, pinned), new(second.ThreadId, asleep)]);
        var vm = new MainWindowViewModel(owner)
        {
            IsSidebarOpen = true, IsSnoozedSectionOpen = true, ActiveThread = owner.GetThread(neighbor.ThreadId)
        };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Content = sidebar, Width = 420, Height = 850 };
        try
        {
            window.Show(); window.Activate(); Pump(260);
            Require(peer.ReadThreadUiStates()[first.ThreadId] == pinned &&
                peer.ReadThreadUiStates()[second.ThreadId] == asleep && ForegroundUnchanged(),
                "fixture starts with exact persisted rank, live deadline and an independent draft");
            // The first modifier-click in the same shelf also marks its active
            // row. Start in the other shelf to keep the foreground draft unmarked.
            Mark(second.ThreadId);
            Require(vm.SelectedThreads.Select(thread => thread.ThreadId).ToHashSet().SetEquals([second.ThreadId]),
                "the first physical mark in Snoozed leaves the foreground unmarked");
            Mark(first.ThreadId);
            Require(vm.SelectedThreads.Select(thread => thread.ThreadId).ToHashSet().SetEquals([first.ThreadId, second.ThreadId]),
                "real modifier marks span the ranked pin and snoozed shelf");
            var action = OpenSettleAction();
            string? refusal = null;
            if (refuseFirst)
            {
                var changed = asleep with { SortIndex = 6 };
                peer.WriteThreadUiStates([new(second.ThreadId, changed)]);
                HitSettleAction(action);
                WaitFor(() =>
                {
                    var rows = peer.ReadThreadUiStates();
                    return rows[first.ThreadId] == pinned && rows[second.ThreadId] == changed &&
                        (vm.AttachmentFeedback is "无法批量收尾，会话未更改。请重新打开菜单后再试。" or
                            "Could not settle the conversations. Nothing changed. Reopen the menu to try again.");
                }, "a physical stale menu claim leaves both rows alone and shows why no action occurred");
                refusal = vm.AttachmentFeedback;
                peer.WriteThreadUiStates([new(second.ThreadId, asleep)]);
                action = OpenSettleAction();
            }
            HitSettleAction(action);

            MenuItem OpenSettleAction()
            {
                var row = Row(second.ThreadId);
                var point = Center(row, window);
                window.MouseMove(point);
                Require(window.InputHitTest(point) is Visual hit && (hit == row || row.IsVisualAncestorOf(hit)),
                    "the native context gesture hits the marked snoozed row");
                window.MouseDown(point, MouseButton.Right); window.MouseUp(point, MouseButton.Right);
                MenuItem? settle = null;
                WaitFor(() => (settle = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .SingleOrDefault(menu => menu.IsOpen)?.Items.OfType<MenuItem>()
                    .SingleOrDefault(item => item.Header is "收尾" or "Settle")) is { Bounds.Height: > 0 },
                    "actual marked-row context menu shows the bulk Settle action");
                return settle!;
            }

            void HitSettleAction(MenuItem item)
            {
                var popup = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("No bulk Settle popup.");
                var at = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)
                    ?? throw new InvalidOperationException("Settle has no popup hit point.");
                popup.MouseMove(at); popup.MouseDown(at, MouseButton.Left); popup.MouseUp(at, MouseButton.Left);
            }
            WaitFor(() =>
            {
                var rows = peer.ReadThreadUiStates();
                return rows[first.ThreadId] is { IsSettled: true, IsPinned: false, SnoozedUntil: null } &&
                    rows[second.ThreadId] is { IsSettled: true, IsPinned: false, SnoozedUntil: null };
            }, "actual bulk Settle reaches both marked durable rows");
            Require(ForegroundUnchanged(), "bulk Settle does not change the unrelated draft or start a turn");
            WaitFor(() => UndoButton() is { IsEffectivelyEnabled: true } &&
                sidebar.GetVisualDescendants().OfType<TextBlock>().Count(label => label.IsEffectivelyVisible &&
                    label.Text is "已收尾 2 个会话" or "Settled 2 conversations") == 1,
                "native bulk settle undo red: the successful two-row action offers exactly one grouped Undo");
            Require(refusal is null || string.IsNullOrEmpty(vm.AttachmentFeedback),
                "a fresh successful physical retry clears the preceding failure in the same draft visit");
            var undo = UndoButton()!;
            var command = undo.Command!;
            var token = undo.CommandParameter;
            var peerReopened = peer.ReadThreadUiStates()[first.ThreadId] with { IsSettled = false, SettledAt = null };
            peer.WriteThreadUiStates([new(first.ThreadId, peerReopened)]);
            Click(window, undo);
            WaitFor(() =>
            {
                var rows = peer.ReadThreadUiStates();
                return rows[first.ThreadId] == peerReopened && rows[second.ThreadId] == asleep && UndoButton() is null;
            }, "one real Undo skips the independently reopened pin and restores the exact still-live snooze");
            command.Execute(token);
            Require(peer.ReadThreadUiStates()[first.ThreadId] == peerReopened &&
                peer.ReadThreadUiStates()[second.ThreadId] == asleep && ForegroundUnchanged(),
                "a consumed grouped Undo does not replay or affect the unrelated draft");

            bool ForegroundUnchanged() => vm.ActiveThread?.ThreadId == neighbor.ThreadId &&
                peer.ReadComposerDraft(neighbor.ThreadId) == draft &&
                peer.ListThreads().All(thread => thread.Turns.Count == 0) && peer.ReadComposerQueue().Count == 0;

            Button? UndoButton() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name is "SidebarUndoSettle" or "SidebarUndoBulkSettle" && button.IsEffectivelyVisible &&
                button.Bounds is { Width: > 0, Height: > 0 });

            Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == id);

            void Mark(string id)
            {
                var target = Row(id);
                var atRow = Center(target, window);
                Require(window.InputHitTest(atRow) is Visual hit &&
                    (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit)),
                    "physical modifier mark hits the expected mounted row");
                var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.MouseDown(atRow, MouseButton.Left, modifier);
                window.MouseUp(atRow, MouseButton.Left, modifier);
                Pump(100);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
    }
}
