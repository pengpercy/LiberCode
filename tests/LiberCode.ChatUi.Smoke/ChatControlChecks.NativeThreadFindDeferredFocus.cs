using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native focus ownership only, no frozen browser or provider parity claim.
    internal static void NativeThreadFindDeferredFocus()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "thread-find-deferred-focus";
        const string query = "needle", reply = "Find needle in this local reply.";
        const string draft = "Keep the original unsent draft.", suffix = " Newer input.";
        const string peerDraft = "Independent peer draft.";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSettings([("project.location:" + project, checkout.FullName),
            ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
        var home = store.CreateThread(project, "Fixture", "Original", Selection);
        var peer = store.CreateThread(project, "Fixture", "Independent peer", Selection);
        var homeTurn = store.AppendTurn(home.ThreadId, "Home question.", reply, Selection);
        var peerTurn = store.AppendTurn(peer.ThreadId, "Peer question.", "Peer answer.", Selection);
        store.WriteComposerDraft(home.ThreadId, draft);
        store.WriteComposerDraft(peer.ThreadId, peerDraft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(home.ThreadId),
            IsSidebarOpen = true, IsRightPanelOpen = false, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1280, Height = 800, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(150);
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var field = timeline.FindControl<TextBox>("ThreadFindField")!;
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            WaitFor(() => window.IsActive && input.Text == draft && !vm.IsThreadFindOpen &&
                timeline.GetVisualDescendants().OfType<FindTextBlock>().Any(block =>
                    block.IsEffectivelyVisible && (block.Text ?? block.Inlines?.Text) == reply) &&
                OwnedPoint(input).HasValue && Original(draft),
                "actual local timeline, composer and independent persisted peer have mounted");
            RawClick(input);
            WaitFor(() => InputOwnsFocus(), "actual composer click owns keyboard focus");
            Stroke(Key.F, PhysicalKey.F, "f", primary); Pump(100);
            WaitFor(() => field.IsFocused && field.IsEffectivelyVisible, "ordinary actual Mod+F focuses native Find");
            window.KeyTextInput(query);
            WaitFor(() => SameFind() && field.IsFocused && field.Text == query && field.SelectionStart == field.SelectionEnd,
                "actual physical query produces one exact owned hit");
            Stroke(Key.End, PhysicalKey.End, null, RawInputModifiers.None); Pump(60);
            Require(field.SelectionStart == query.Length && field.SelectionEnd == query.Length && Original(draft),
                "the actual query caret is collapsed before the second physical shortcut");
            var eventCount = 0;
            var newerDelivered = false;
            var callbackBeforeSelection = false;
            var newerCaret = -1;
            void NewerDuringRequest()
            {
                eventCount++;
                // The actual Timeline subscribed before this test observer.
                // Its Loaded callback must not yet have replayed SelectAll.
                LogRequestState("entry");
                callbackBeforeSelection = field.IsFocused &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), field) &&
                    field.SelectionStart == query.Length && field.SelectionEnd == query.Length &&
                    SameOrPendingFind();
                Require(callbackBeforeSelection, "real Find request still owns collapsed query before its delayed focus callback");
                // No Pump, Focus(), private method, or helper invocation. Deliver
                // physical newer pointer/key input in this actual event turn.
                RawClick(input);
                LogRequestState("after physical click");
                Require(InputOwnsFocus(), "newer physical same-window click really transfers focus to the composer");
                Stroke(Key.End, PhysicalKey.End, null, RawInputModifiers.None);
                Require(input.CaretIndex == draft.Length, "newer physical End targets the actual composer");
                window.KeyTextInput(suffix);
                newerCaret = input.CaretIndex;
                newerDelivered = InputOwnsFocus() && input.Text == draft + suffix &&
                    newerCaret == (draft + suffix).Length && input.SelectionStart == input.SelectionEnd;
                LogRequestState("after physical input");
                Require(newerDelivered && SameOrPendingFind() && Original(draft),
                    "actual newer text and caret are live in the same owner before delayed Find replays");
            }
            // Observe the actual internal event; the smoke assembly is not a
            // friend of LiberCode. Add/remove only, never invoke the event.
            var focusRequested = typeof(MainWindowViewModel).GetEvent("ThreadFindFocusRequested", hidden)!;
            Action handler = NewerDuringRequest;
            focusRequested.GetAddMethod(nonPublic: true)!.Invoke(vm, [handler]);
            try { Stroke(Key.F, PhysicalKey.F, "f", primary); }
            finally { focusRequested.GetRemoveMethod(nonPublic: true)!.Invoke(vm, [handler]); }
            Require(eventCount == 1 && callbackBeforeSelection && newerDelivered,
                "exactly one actual native Find request delivered the more recent physical composer intent");
            Console.WriteLine("native thread Find deferred focus preflight: actual same-window shortcut request, collapsed query, newer physical composer click and input before deferred focus");
            Pump(180);
            RunTimerLoop(); // Drive the existing native draft debounce, not a direct save.
            WaitFor(() => SameFind() && input.Text == draft + suffix && vm.ComposerText == draft + suffix &&
                Original(draft + suffix), "same open Find settles and exact newly edited composer draft persists; peer unchanged");
            LogRequestState("settled after timer");
            if (field.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), field) &&
                Math.Min(field.SelectionStart, field.SelectionEnd) == 0 &&
                Math.Max(field.SelectionStart, field.SelectionEnd) == query.Length)
                throw new InvalidOperationException("native thread Find deferred focus red: older request steals newer physical composer focus and selects query");
            Require(InputOwnsFocus() && input.CaretIndex == newerCaret && input.SelectionStart == input.SelectionEnd,
                "the more recent physical composer focus and caret survive older deferred request");
            // A new explicit Find request still works; no permanent focus disable.
            Stroke(Key.F, PhysicalKey.F, "f", primary); Pump(100);
            WaitFor(() => field.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), field) &&
                Math.Min(field.SelectionStart, field.SelectionEnd) == 0 &&
                Math.Max(field.SelectionStart, field.SelectionEnd) == query.Length && SameFind() &&
                Original(draft + suffix), "fresh physical Mod+F still focuses and selects the exact preserved query");
            Console.WriteLine("native thread Find deferred focus accepted: newer physical composer focus and persisted input win, fresh shortcut still works");

            bool InputOwnsFocus() => input.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), input);
            bool SameFindOwner() => vm.ActiveThread?.ThreadId == home.ThreadId && vm.IsThreadFindOpen &&
                field.IsEffectivelyVisible && vm.ThreadFindQuery == query && field.Text == query &&
                window.IsActive && ReferenceEquals(TopLevel.GetTopLevel(field), window) &&
                ReferenceEquals(TopLevel.GetTopLevel(input), window);
            bool ExactHit() => vm.ActiveThreadFindHit is { IsUser: false, Occurrence: 0, Offset: 5 } hit &&
                hit.TurnId == homeTurn.TurnId;
            bool SameFind() => SameFindOwner() && vm.ThreadFindCount == "1/1" &&
                !vm.IsThreadFindPending && ExactHit();
            // A genuine reopen may legitimately restart the count before it
            // publishes the focus request. Admit only the same exact visible
            // owner/query and no unrelated hit while that search is pending.
            bool SameOrPendingFind() => SameFind() || (SameFindOwner() && vm.IsThreadFindPending &&
                !vm.ThreadFindFailed && (vm.ActiveThreadFindHit is null || ExactHit()));
            void LogRequestState(string phase)
            {
                var focused = window.FocusManager?.GetFocusedElement();
                var hit = vm.ActiveThreadFindHit;
                Console.WriteLine($"native thread Find deferred focus diagnostic {phase}: " +
                    $"windowActive={window.IsActive} owner={vm.ActiveThread?.ThreadId == home.ThreadId} " +
                    $"open={vm.IsThreadFindOpen} fieldVisible={field.IsEffectivelyVisible} " +
                    $"queryExact={vm.ThreadFindQuery == query && field.Text == query} " +
                    $"fieldFocused={field.IsFocused} actualFocus={(focused as Control)?.Name ?? focused?.GetType().Name ?? "none"} " +
                    $"querySelection={field.SelectionStart}:{field.SelectionEnd}/{query.Length} " +
                    $"pending={vm.IsThreadFindPending} count={vm.ThreadFindCount} failed={vm.ThreadFindFailed} " +
                    $"hasHit={hit is not null} hitOwner={hit?.TurnId == homeTurn.TurnId} hitUser={hit?.IsUser} " +
                    $"occurrence={hit?.Occurrence} offset={hit?.Offset} exactHit={ExactHit()} " +
                    $"scrollAnimating={typeof(MessagesTimeline).GetField("_scrollAnimating", hidden)?.GetValue(timeline)} " +
                    $"composerFocused={InputOwnsFocus()} composerCaret={input.CaretIndex} " +
                    $"draftLength={input.Text?.Length} same={SameFind()} pendingOrSame={SameOrPendingFind()}");
            }
            bool Original(string body) => observer.GetThread(home.ThreadId)?.Turns is [var h] &&
                h.TurnId == homeTurn.TurnId && h.UserMessage == "Home question." && h.AssistantMarkdown == reply &&
                observer.GetThread(peer.ThreadId)?.Turns is [var p] && p.TurnId == peerTurn.TurnId &&
                p.UserMessage == "Peer question." && p.AssistantMarkdown == "Peer answer." &&
                observer.ReadComposerDraft(home.ThreadId) == body && observer.ReadComposerDraft(peer.ThreadId) == peerDraft &&
                observer.ReadComposerQueue().Count == 0 && observer.ListThreads().Count == 2;
            Point? OwnedPoint(Control control)
            {
                if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || !control.IsArrangeValid ||
                    control.Bounds.Width <= 0 || control.Bounds.Height <= 0) return null;
                foreach (var fraction in new[] { .65, .45, .25 })
                    if (control.TranslatePoint(new Point(control.Bounds.Width * fraction, control.Bounds.Height / 2), window) is { } at &&
                        window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)))
                        return at;
                return null;
            }
            void RawClick(Control control)
            {
                var at = OwnedPoint(control) ?? throw new InvalidOperationException("No actual owned pointer point for physical control.");
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
            }
            void Stroke(Key key, PhysicalKey physical, string? symbol, RawInputModifiers modifiers)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
