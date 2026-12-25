using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen useThreadListActions.test.ts:831, native local subset: one
    // outstanding bulk confirmation/deletion, including synchronous focus return.
    internal static void NativeSidebarDeleteReentry()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "sidebar-delete-reentry-fixture";
        const string firstDraft = "Disposable A draft", secondDraft = "Disposable B draft";
        const string peerDraft = "Keep the unmarked peer draft.";
        const string peerQuestion = "Keep the peer question.", peerAnswer = "Keep the peer answer.";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var database = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSettings([("project.location:" + project, checkout.FullName),
            ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
        store.WriteSetting(ProjectConfiguration.SettingKey(project), new ProjectConfiguration { Pinned = true }.Serialize());
        var first = store.CreateThread(project, "Fixture", "Disposable first", Selection);
        var second = store.CreateThread(project, "Fixture", "Disposable second", Selection);
        var peer = store.CreateThread(project, "Fixture", "Keep this peer", Selection);
        var peerTurn = store.AppendTurn(peer.ThreadId, peerQuestion, peerAnswer, Selection);
        store.WriteComposerDraft(first.ThreadId, firstDraft);
        store.WriteComposerDraft(second.ThreadId, secondDraft);
        store.WriteComposerDraft(peer.ThreadId, peerDraft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, IsTerminalOpen = false,
            IsRightPanelOpen = false, ActiveThread = store.GetThread(first.ThreadId) };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1220, Height = 820, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(180);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var overlay = window.FindControl<Grid>("DeleteConversationOverlay")!;
            var title = window.FindControl<TextBlock>("DeleteConversationTitle")!;
            var name = window.FindControl<TextBlock>("DeleteConversationName")!;
            var cancel = window.FindControl<Button>("CancelConversationDeletionButton")!;
            var accept = overlay.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("destructive"));
            var confirmation = typeof(MainWindow).GetField("_conversationDeletion", hidden)!;
            WaitFor(() => window.IsActive && Row(first.ThreadId) is not null && Row(second.ThreadId) is not null &&
                Row(peer.ThreadId) is not null && vm.ActiveThread?.ThreadId == first.ThreadId && Original(),
                "actual local disposable rows and independent peer are mounted with exact persisted drafts");

            // Capture an actual native menu action for the unmarked peer before
            // the batch, without activating it. It models a queued/stale routed
            // callback delivered synchronously when focus returns, not a fake
            // delete command and not a second physical click through the overlay.
            var peerAction = OpenDelete(Row(peer.ThreadId)!);
            MenuOf(peerAction).Close(); Pump(80);
            Require(!overlay.IsEffectivelyVisible && Original(), "opening and dismissing peer menu does not delete anything");

            // The first modifier mark in the active shelf also marks its active
            // row. Both are disposable, while the independent peer is unmarked.
            var secondRow = Row(second.ThreadId)!;
            var secondPoint = OwnedPoint(secondRow);
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.MouseMove(secondPoint);
            window.MouseDown(secondPoint, MouseButton.Left, mod);
            window.MouseUp(secondPoint, MouseButton.Left, mod);
            WaitFor(() => SelectedPair(), "actual modifier selection marks exactly the two disposable rows");
            var firstAction = OpenDelete(Row(second.ThreadId)!);
            ClickMenu(firstAction);
            WaitFor(() => BulkOverlay() && cancel.IsFocused, "actual bulk delete opens the owned native confirmation and focuses Cancel");
            var pending = confirmation.GetValue(window);
            Require(pending is not null && Original(), "opening the confirmation leaves all database records untouched");
            // Re-deliver the already-created real native action while its
            // confirmation is open. The existing overlay is not replaced.
            firstAction.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(80);
            Require(BulkOverlay() && ReferenceEquals(confirmation.GetValue(window), pending) && Original(),
                "duplicate actual action while awaiting confirmation leaves the original intent and drafts unchanged");
            ClickOwned(cancel);
            WaitFor(() => !overlay.IsEffectivelyVisible && confirmation.GetValue(window) is null && Original(),
                "physically canceling the first confirmation leaves both disposable rows and peer untouched");
            Require(SelectedPair(), "cancel does not remove the exact batch selection");

            var invoker = Row(second.ThreadId)!;
            var retry = OpenDelete(invoker);
            ClickMenu(retry);
            WaitFor(() => BulkOverlay() && cancel.IsFocused && !invoker.IsFocused,
                "a fresh real bulk confirmation opens after cancellation");
            var returned = false;
            var originalAtReturn = false;
            var hiddenAtReturn = false;
            var reentered = false;
            var peerNamed = false;
            void AttemptDuringFocusReturn(object? sender, FocusChangedEventArgs args)
            {
                if (returned) return;
                returned = true;
                originalAtReturn = Original() && invoker.IsFocused &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), invoker);
                hiddenAtReturn = !overlay.IsEffectivelyVisible;
                // Actual focus return occurs before the TCS continuation can
                // remove the accepted rows. Invoke the actual native menu action
                // for the independent unmarked peer during that precise window.
                peerAction.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                reentered = overlay.IsEffectivelyVisible && confirmation.GetValue(window) is not null;
                peerNamed = name.IsEffectivelyVisible && name.Text == peer.Title;
            }
            invoker.GotFocus += AttemptDuringFocusReturn;
            try { ClickOwned(accept); }
            finally { invoker.GotFocus -= AttemptDuringFocusReturn; }
            Require(returned && originalAtReturn && hiddenAtReturn,
                "actual accepted overlay restores exact invoker focus synchronously before either disposable row is deleted");
            Console.WriteLine("native sidebar delete reentry preflight: real bulk menu, duplicate open refusal, physical cancel and retry; actual focus return precedes durable deletion");
            if (reentered && peerNamed && overlay.IsEffectivelyVisible && name.Text == peer.Title)
                throw new InvalidOperationException("native sidebar delete reentry red: queued peer deletion opens while first accepted bulk intent is still in flight");
            Require(!reentered && !peerNamed && !overlay.IsEffectivelyVisible,
                "a queued actual peer menu action cannot create another confirmation during accepted deletion");
            WaitFor(() => observer.GetThread(first.ThreadId) is null && observer.GetThread(second.ThreadId) is null &&
                vm.Threads.All(thread => thread.ThreadId != first.ThreadId && thread.ThreadId != second.ThreadId) &&
                !overlay.IsEffectivelyVisible && confirmation.GetValue(window) is null && PeerIntact(),
                "only the explicitly confirmed disposable pair is durably deleted; peer stays intact");
            Require(observer.ReadComposerDraft(first.ThreadId) is null && observer.ReadComposerDraft(second.ThreadId) is null &&
                vm.ActiveThread?.ThreadId == peer.ThreadId && vm.ComposerText == peerDraft &&
                observer.ReadComposerQueue().Count == 0,
                "real deletion removes own drafts, restores independent fallback and never queues or sends a new turn");
            // The guard is one intent, not a permanent menu disable: later
            // explicit peer request really opens, then cancel preserves it.
            var later = OpenDelete(Row(peer.ThreadId)!);
            ClickMenu(later);
            WaitFor(() => overlay.IsEffectivelyVisible && name.IsEffectivelyVisible && name.Text == peer.Title && cancel.IsFocused,
                "a new physical request after completed deletion can open its real confirmation");
            ClickOwned(cancel);
            WaitFor(() => !overlay.IsEffectivelyVisible && confirmation.GetValue(window) is null && PeerIntact(),
                "later explicit cancellation releases the overlay and preserves peer transcript and draft");
            Require(observer.ListThreads().Select(thread => thread.ThreadId).SequenceEqual([peer.ThreadId]) &&
                observer.ReadComposerQueue().Count == 0, "no accidental second deletion or new thread was created");
            Console.WriteLine("native sidebar delete reentry accepted: actual duplicate confirmation and accepted-focus queued peer request refused, only confirmed pair removed, next request and cancellation work, peer history and draft preserved");

            Button? Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == id && button.Bounds.Width > 0 && button.Bounds.Height > 0);
            bool SelectedPair() => vm.SelectedThreads.Select(thread => thread.ThreadId).ToHashSet(StringComparer.Ordinal)
                .SetEquals([first.ThreadId, second.ThreadId]);
            bool PeerIntact() => observer.GetThread(peer.ThreadId)?.Turns is [var saved] &&
                saved.TurnId == peerTurn.TurnId && saved.UserMessage == peerQuestion && saved.AssistantMarkdown == peerAnswer &&
                observer.ReadComposerDraft(peer.ThreadId) == peerDraft && observer.ReadComposerQueue().Count == 0;
            bool Original() => observer.GetThread(first.ThreadId) is { Turns.Count: 0 } &&
                observer.GetThread(second.ThreadId) is { Turns.Count: 0 } &&
                observer.ReadComposerDraft(first.ThreadId) == firstDraft && observer.ReadComposerDraft(second.ThreadId) == secondDraft &&
                observer.ListThreads().Count == 3 && PeerIntact();
            bool BulkOverlay() => overlay.IsEffectivelyVisible && !name.IsEffectivelyVisible &&
                title.Text is "删除 2 个会话？" or "Delete 2 conversations?";

            Point OwnedPoint(Control control)
            {
                Point? point = null;
                WaitFor(() =>
                {
                    if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled) return false;
                    foreach (var fraction in new[] { .5, .7, .3 })
                        if (control.TranslatePoint(new Point(control.Bounds.Width * fraction, control.Bounds.Height / 2), window) is { } at &&
                            window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)))
                        { point = at; return true; }
                    return false;
                }, "actual visible native row or confirmation button owns its physical pointer point");
                return point!.Value;
            }
            void ClickOwned(Button button)
            {
                var at = OwnedPoint(button);
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
                Pump(130);
            }
            ContextMenu MenuOf(MenuItem item) => window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                .Single(menu => menu.IsOpen && menu.Items.Contains(item));
            MenuItem OpenDelete(Button row)
            {
                var at = OwnedPoint(row);
                window.MouseMove(at); window.MouseDown(at, MouseButton.Right); window.MouseUp(at, MouseButton.Right);
                MenuItem? delete = null;
                WaitFor(() => (delete = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .SingleOrDefault(menu => menu.IsOpen)?.Items.OfType<MenuItem>().SingleOrDefault(item =>
                        item.Header is "删除" or "Delete")) is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds.Height: > 0 },
                    "actual sidebar context menu mounts its native deletion action");
                return delete!;
            }
            void ClickMenu(MenuItem item)
            {
                var popup = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("No actual delete menu popup.");
                var at = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)
                    ?? throw new InvalidOperationException("No actual deletion menu hit point.");
                Require(popup.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, item) || item.IsVisualAncestorOf(hit)),
                    "actual native MenuItem owns its physical activation point");
                popup.MouseMove(at); popup.MouseDown(at, MouseButton.Left); popup.MouseUp(at, MouseButton.Left);
                Pump(120);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
