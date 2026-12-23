using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native prerequisite to frozen side-own queue shortcuts, useChatShortcuts.browser.test.tsx:222.
    // Only observe the existing durable side follow-up while its exact local child is busy.
    // This does not implement edit, steering, provider dispatch, or a new receipt.
    internal static void NativeSideDurableQueuedBubble()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "side-queued-bubble-fixture";
        const string mainDraft = "Keep this independent parent draft.";
        const string first = "Queued follow-up owned only by the first side conversation.";
        const string other = "Distinct queued follow-up owned only by the peer side conversation.";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout").FullName;
        var path = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(path);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        store.WriteSettings([("project.location:" + project, root), ("providers.enableUpdateChecks", "false"),
            ("providers.configured", "[]")]);
        var selection = new ModelSelection("inert-side-queue", ProviderDriverKind.Codex, "fixture-model", "");
        var parent = store.CreateThread(project, "Fixture", "Side queue parent", selection);
        var child = store.CreateLocalSideChat(parent.ThreadId, project, "First sibling", selection,
            parent.RuntimeMode, parent.InteractionMode)!;
        var peer = store.CreateLocalSideChat(parent.ThreadId, project, "Second sibling", selection,
            parent.RuntimeMode, parent.InteractionMode)!;
        Require(child is not null && peer is not null && child.ThreadId != peer.ThreadId &&
            child.LocalSideChatParentId == parent.ThreadId && peer.LocalSideChatParentId == parent.ThreadId,
            "two actual durable local child conversations belong to the same parent");
        store.WriteComposerDraft(parent.ThreadId, mainDraft);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "inert side fixture disables updates before opening the workspace");
        var vm = new MainWindowViewModel(store) { IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var type = typeof(MainWindowViewModel);
        var driver = new NoFollowUpLaunchDriver(selection.Driver);
        var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(vm)!;
        var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
            .GetField("_drivers", hidden)!.GetValue(router)!;
        drivers[selection.Driver] = driver;
        type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new ProviderInstanceInfo[]
        {
            new(selection.InstanceId, selection.Driver, "Inert local side queue", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root))
        });
        var runs = (IDictionary)type.GetField("_liveRuns", hidden)!.GetValue(vm)!;
        using var childRun = new CancellationTokenSource();
        using var peerRun = new CancellationTokenSource();
        // The existing dispatcher recognizes this exact native in-memory busy
        // owner. No provider session is started and no steer lease is installed.
        runs.Add(child.ThreadId, childRun);
        runs.Add(peer.ThreadId, peerRun);
        vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == parent.ThreadId);
        var mailbox = (ThreadMailbox)type.GetField("_threadMailbox", hidden)!.GetValue(vm)!;
        var readReceipt = typeof(SqliteOrchestrationEngine).GetMethod("ReadThreadDelivery", hidden)!;
        var cancelDeliveries = type.GetMethod("CancelThreadDeliveries", hidden)!;
        var window = new MainWindow { Width = 1360, Height = 900, DataContext = vm };
        window.Show(); window.Activate(); Pump(120);
        try
        {
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var side = inspector.FindControl<TextBox>("SideReplyInput")!;
            var surface = inspector.FindControl<Grid>("SideChat")!;
            var main = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            Open(child);
            Submit(first);
            var firstReceipt = ExactReceipt(child.ThreadId, first);
            Open(peer);
            Submit(other);
            var peerReceipt = ExactReceipt(peer.ThreadId, other);
            Require(Immutable() && firstReceipt.RunId != peerReceipt.RunId &&
                mailbox.Queued().Select(row => row.RunId).ToHashSet().SetEquals([firstReceipt.RunId, peerReceipt.RunId]),
                "actual physical sends queue two distinct local SQLite deliveries without touching the parent");
            Open(child);
            Require(ExactReceipt(child.ThreadId, first) == firstReceipt &&
                ExactReceipt(peer.ThreadId, other) == peerReceipt && Immutable(),
                "original child and peer queues retain the exact receipt and captured permissions on returning");
            Console.WriteLine("native side queued preflight: actual physical side sends persisted two exact busy-child SQLite deliveries, main draft unchanged, no provider call");
            for (var i = 0; i < 10 && !VisiblePending(first); i++) Pump(40);
            if (!VisiblePending(first))
                Console.WriteLine("native side queued old outcome: exact own durable busy follow-up has no visible pending side bubble");
            Require(VisiblePending(first) && !VisiblePending(other),
                "native side queued red: actual side pane must show only its own durable busy follow-up as pending");
            var retired = vm.SideQueuedFollowUps.Single(row => row.RunId == firstReceipt.RunId);
            // Re-run the existing draft restoration path for the identical
            // current context: this advances the actual visit without changing
            // child, project, draft text, or any durable queued receipt.
            type.GetMethod("RestoreComposerDraftFields", hidden)!.Invoke(vm, [parent.ThreadId]);
            WaitFor(() => VisiblePending(first) && Immutable(), "the same-child renewed visit restores the unchanged draft and pending row");
            var renewed = vm.SideQueuedFollowUps.Single(row => row.RunId == firstReceipt.RunId);
            Require(!ReferenceEquals(retired, renewed) && retired == renewed,
                "an identical projection in a renewed visit gets a fresh row identity");
            vm.RemoveSideQueuedFollowUpCommand.Execute(retired);
            Require(Read(firstReceipt.RunId) == firstReceipt && Immutable(),
                "a retired row from the identical previous visit cannot remove its still-queued receipt");
            Open(peer);
            WaitFor(() => VisiblePending(other) && !VisiblePending(first),
                "switching the real side pane shows only the peer's own pending follow-up");
            vm.RemoveSideQueuedFollowUpCommand.Execute(renewed);
            Require(Read(firstReceipt.RunId) == firstReceipt && Read(peerReceipt.RunId) == peerReceipt && Immutable(),
                "a retired first-child row cannot remove either conversation while the peer owns the pane");
            Open(child);
            WaitFor(() => VisiblePending(first) && !VisiblePending(other), "return restores only the exact child's pending receipt");
            vm.RemoveSideQueuedFollowUpCommand.Execute(renewed);
            Require(Read(firstReceipt.RunId) == firstReceipt && Read(peerReceipt.RunId) == peerReceipt && Immutable(),
                "returning to an identical first-child receipt does not re-authorize a retired row");
            Console.WriteLine("native side removal owner accepted: renewed visit and peer roundtrip invalidate retired rows");
            // Exercise the existing exact-target mailbox cancellation/removal
            // path directly; do not add an action, start a provider or fake steer.
            cancelDeliveries.Invoke(vm, [child.ThreadId]);
            WaitFor(() => !VisiblePending(first) && Read(firstReceipt.RunId)?.Status == ThreadStatus.Cancelled,
                "the existing child-local cancellation retires its visible bubble");
            Require(ExactReceipt(peer.ThreadId, other) == peerReceipt && Immutable(),
                "the existing cancellation does not change peer, parent, drafts or provider state");
            Open(peer);
            WaitFor(() => VisiblePending(other) && !VisiblePending(first),
                "peer's actual durable queue remains visible and independent after cancellation");
            Console.WriteLine("native side queued accepted: exact own pending bubbles, peer isolation, existing cancellation retirement, no provider call");

            void Open(ThreadRecord target)
            {
                Require(vm.ActiveThread?.ThreadId == parent.ThreadId, "the main conversation is never retargeted");
                vm.OpenRelatedThreadCommand.Execute(vm.Threads.Single(thread => thread.ThreadId == target.ThreadId));
                WaitFor(() => vm.IsSideThreadTab && vm.SideThread?.ThreadId == target.ThreadId &&
                    side.IsEffectivelyVisible && surface.IsEffectivelyVisible && main.Text == mainDraft,
                    "real side pane mounts its exact local child beside the untouched main editor");
            }

            void Submit(string message)
            {
                // Wait for the actual mounted editor, not Focus()'s immediate
                // return value (which is not evidence that a layout/focus
                // transition completed or that focus was already present).
                side.BringIntoView();
                Point? editorPoint = null;
                WaitFor(() =>
                {
                    if (!window.IsActive || !side.IsEffectivelyVisible || !side.IsEffectivelyEnabled ||
                        !side.Focusable || side.IsReadOnly || !side.IsMeasureValid || !side.IsArrangeValid ||
                        TopLevel.GetTopLevel(side) != window || side.Bounds.Width <= 0 || side.Bounds.Height <= 0) return false;
                    var point = side.TranslatePoint(new Point(side.Bounds.Width / 2, side.Bounds.Height / 2), window);
                    if (point is not { } hitPoint || window.InputHitTest(hitPoint) is not Visual hit ||
                        !(ReferenceEquals(hit, side) || side.IsVisualAncestorOf(hit))) return false;
                    editorPoint = hitPoint;
                    return true;
                }, "the actual side editor is mounted and owns a physical pointer hit");
                window.MouseMove(editorPoint!.Value); window.MouseDown(editorPoint.Value, MouseButton.Left);
                window.MouseUp(editorPoint.Value, MouseButton.Left);
                WaitFor(() => side.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), side),
                    "the actual side editor owns keyboard focus after physical click");
                window.KeyTextInput(message);
                WaitFor(() => side.Text == message && vm.SideReply == message, "physical input belongs only to the child side editor");
                var send = surface.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.SendSideReplyCommand));
                send.BringIntoView();
                Point? point = null;
                WaitFor(() =>
                {
                    if (!send.IsEffectivelyEnabled || !send.IsEffectivelyVisible || send.Bounds.Width <= 0 ||
                        send.Bounds.Height <= 0) return false;
                    var current = send.TranslatePoint(new Point(send.Bounds.Width / 2, send.Bounds.Height / 2), window);
                    if (current is not { } hitPoint || window.InputHitTest(hitPoint) is not Visual hit ||
                        !(ReferenceEquals(hit, send) || send.IsVisualAncestorOf(hit))) return false;
                    point = hitPoint;
                    return true;
                }, "real send control owns pointer hit");
                window.MouseMove(point!.Value); window.MouseDown(point.Value, MouseButton.Left);
                window.MouseUp(point.Value, MouseButton.Left);
                WaitFor(() => vm.SideReply.Length == 0 && string.IsNullOrEmpty(side.Text) &&
                    string.IsNullOrEmpty(vm.SideMessageFeedback), "accepted busy follow-up clears only the submitted side draft");
            }

            ThreadDelivery? Read(string id) => readReceipt.Invoke(observer, [id]) as ThreadDelivery;
            ThreadDelivery ExactReceipt(string target, string text)
            {
                var receipt = mailbox.Queued().Single(row => row.ThreadId == target);
                Require(Read(receipt.RunId) == receipt && receipt.Status == ThreadStatus.Queued &&
                    receipt.Delivery == "queued" && receipt.SenderThreadId == parent.ThreadId &&
                    receipt.ThreadId == target && receipt.Message == text && receipt.Selection == selection &&
                    receipt.RuntimeMode == parent.RuntimeMode && receipt.InteractionMode == parent.InteractionMode &&
                    !receipt.FreshContext && !receipt.EnforceLimits, "an independent SQLite reader sees the exact accepted queue receipt");
                return receipt;
            }

            // The pending projection must not be ordinary side text or the main
            // draft. An actual visible dashed row identifies queued presentation.
            bool VisiblePending(string text) => surface.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.IsEffectivelyVisible && label.Bounds.Width > 0 && label.Bounds.Height > 0 &&
                    label.Text == text && label.GetVisualAncestors().OfType<Panel>()
                        .Any(panel => panel.Name == "SideQueuedPromptRow" && panel.GetVisualDescendants()
                            .OfType<Avalonia.Controls.Shapes.Rectangle>().Any(dash => dash.IsEffectivelyVisible &&
                                dash.StrokeDashArray is { Count: > 0 } && dash.StrokeThickness > 0)));

            bool Immutable() => vm.ActiveThread?.ThreadId == parent.ThreadId && main.Text == mainDraft &&
                vm.ComposerText == mainDraft && observer.ReadComposerDraft(parent.ThreadId) == mainDraft &&
                observer.ReadComposerQueue().Count == 0 && observer.ListThreads().All(thread => thread.Turns.Count == 0) &&
                driver.Calls == 0 && !childRun.IsCancellationRequested && !peerRun.IsCancellationRequested;
        }
        finally
        {
            window.Close();
            runs.Remove(child.ThreadId);
            runs.Remove(peer.ThreadId);
            type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
    }
}
