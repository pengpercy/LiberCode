using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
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
    // Remove only one existing queued receipt via a mounted, owner-scoped remove control.
    // No steering, provider dispatch, or run cancellation.
    internal static void NativeSideQueuedRemove()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "side-queued-remove-fixture";
        const string mainDraft = "Keep this independent parent draft.";
        const string first = "Queued follow-up owned only by the first side conversation.";
        const string second = "Second independent follow-up for the first side conversation.";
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
            Submit(second);
            var secondReceipt = ExactReceipt(child.ThreadId, second);
            Open(peer);
            Submit(other);
            var peerReceipt = ExactReceipt(peer.ThreadId, other);
            Require(Immutable() && mailbox.Queued().Select(row => row.RunId).ToHashSet()
                .SetEquals([firstReceipt.RunId, secondReceipt.RunId, peerReceipt.RunId]),
                "three distinct physical busy-child sends persisted exact SQLite receipts without touching the parent");
            WaitFor(() => VisiblePending(other) && !VisiblePending(first) && !VisiblePending(second),
                "the actual peer pane contains only its own pending bubble");
            Open(child);
            WaitFor(() => VisiblePending(first) && VisiblePending(second) && !VisiblePending(other),
                "the actual first-child pane displays exactly its own pending bubbles, not the peer's");
            Require(Read(firstReceipt.RunId) == firstReceipt && Read(secondReceipt.RunId) == secondReceipt &&
                Read(peerReceipt.RunId) == peerReceipt && Immutable(), "all physical sends retain exact durable state");
            Console.WriteLine("native side remove preflight: three actual durable sends, own two mounted dashed rows, peer isolated, main draft intact, no provider");
            var removeFirst = RemoveControl(first);
            var removeSecond = RemoveControl(second);
            if (removeFirst is null && removeSecond is null)
                Console.WriteLine("native side remove old outcome: existing own dashed queued bubbles expose no per-message remove controls");
            Require(removeFirst is not null && removeSecond is not null &&
                !string.IsNullOrWhiteSpace(AutomationProperties.GetName(removeFirst)) &&
                !string.IsNullOrWhiteSpace(AutomationProperties.GetName(removeSecond)),
                "native side remove red: each mounted own queued bubble must expose its accessible remove control");
            Click(removeFirst!);
            WaitFor(() => Read(firstReceipt.RunId) == (firstReceipt with { Status = ThreadStatus.Cancelled }) &&
                !VisiblePending(first) && VisiblePending(second),
                "physical remove cancels only the selected durable receipt and retires only its bubble");
            Require(Read(secondReceipt.RunId) == secondReceipt && Read(peerReceipt.RunId) == peerReceipt &&
                Immutable(), "one removal preserves the second receipt, peer, parent and live run tokens");
            // Simulate the existing exact durable mailbox claim racing the still-mounted row.
            // TryStart is only the SQLite claim CAS; no provider call or dispatch is performed.
            var staleRemove = RemoveControl(second);
            Require(staleRemove is not null && mailbox.TryStart(secondReceipt.RunId) &&
                Read(secondReceipt.RunId) == (secondReceipt with { Status = ThreadStatus.Starting }),
                "existing exact mailbox claim changes only the second receipt before the stale click");
            Require(ReferenceEquals(staleRemove, RemoveControl(second)), "the stale mounted row still represents the old queued receipt");
            Click(staleRemove!);
            WaitFor(() => !VisiblePending(second), "the stale remove refresh retires the now-claimed presentation");
            Require(Read(secondReceipt.RunId) == (secondReceipt with { Status = ThreadStatus.Starting }) &&
                Read(firstReceipt.RunId) == (firstReceipt with { Status = ThreadStatus.Cancelled }) &&
                Read(peerReceipt.RunId) == peerReceipt && Immutable(), "stale removal cannot cancel an already claimed delivery or affect peer and parent");
            Open(peer);
            WaitFor(() => VisiblePending(other) && !VisiblePending(first) && !VisiblePending(second),
                "peer pending presentation remains unchanged after removal and stale refusal");
            Console.WriteLine("native side remove accepted: exact physical remove, stale claimed refusal, peer and parent unchanged, no provider");

            Button? RemoveControl(string text) => surface.GetVisualDescendants().OfType<TextBlock>()
                .Where(label => label.IsEffectivelyVisible && label.Text == text)
                .SelectMany(label => label.GetVisualAncestors().OfType<Panel>()
                    .Where(panel => panel.Name == "SideQueuedPromptRow"))
                .SelectMany(panel => panel.GetVisualDescendants().OfType<Button>())
                .SingleOrDefault(button => button.Name == "SideQueuedPromptRemove" && button.IsEffectivelyVisible);

            void Click(Button button)
            {
                button.BringIntoView();
                Point? point = null;
                WaitFor(() =>
                {
                    if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
                        button.Bounds.Width <= 0 || button.Bounds.Height <= 0) return false;
                    var candidate = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
                    if (candidate is not { } hitPoint || window.InputHitTest(hitPoint) is not Visual hit ||
                        !(ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit))) return false;
                    point = hitPoint;
                    return true;
                }, "the real row remove control owns a physical pointer hit");
                window.MouseMove(point!.Value); window.MouseDown(point.Value, MouseButton.Left);
                window.MouseUp(point.Value, MouseButton.Left);
            }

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
                var receipt = mailbox.Queued().Single(row => row.ThreadId == target && row.Message == text);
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
