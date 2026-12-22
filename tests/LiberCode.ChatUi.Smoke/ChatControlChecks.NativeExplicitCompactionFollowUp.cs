using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Diagnostics;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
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
    // Frozen composerDispatch.test.ts:5–49, explicit-compaction slice only.
    internal static void NativeExplicitCompactionFollowUp()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-explicit-compact-queue", followUp = "Check the new changes after compacting";
        const string peerText = "Unrelated unsent draft";
        var root = Directory.CreateTempSubdirectory("libercode-explicit-compact-queue-");
        try
        {
            var path = System.IO.Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            store.WriteSettings([("project.location:" + project, root.FullName), ("providers.enableUpdateChecks", "false"),
                ("providers.configured", "[]"), ("client.composer.followUp", "steer")]);
            var selection = new ModelSelection(project, ProviderDriverKind.Codex, "fixture-model", "");
            var thread = store.CreateThread(project, "Fixture", "Compaction", selection);
            var peer = store.CreateThread(project, "Fixture", "Peer", selection);
            store.WriteComposerDraft(peer.ThreadId, peerText);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var owner = typeof(MainWindowViewModel);
            var router = (ProviderRouter)owner.GetField("_providerRouter", hidden)!.GetValue(vm)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            var driver = new CompactQueueFixtures();
            drivers[driver.Kind] = driver;
            owner.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new ProviderInstanceInfo[]
            {
                new(selection.InstanceId, driver.Kind, "Inert Codex", "", true, true,
                    [new(selection.ModelId, "Fixture model", driver.Kind, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName))
            });
            vm.ActiveThread = null;
            vm.ActiveThread = thread;

            var composer = new Composer { DataContext = vm };
            var timeline = new MessagesTimeline { DataContext = vm };
            var frame = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            Grid.SetRow(composer, 1);
            frame.Children.Add(timeline);
            frame.Children.Add(composer);
            var window = new Window { Content = frame, Width = 1080, Height = 820 };
            try
            {
                window.Show(); window.Activate();
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var queue = composer.FindControl<Button>("QueueOnlyFollowUpSendButton")!;
                var ordinary = composer.FindControl<Button>("FollowUpSendButton")!;
                WaitFor(() => window.IsActive && input.IsEffectivelyVisible && input.IsEffectivelyEnabled,
                    "the mounted window owns the real composer");
                Type("Open the fixture session");
                Enter();
                WaitFor(() => !vm.IsActiveThreadRunning && reader.GetThread(thread.ThreadId)?.Turns is
                        [{ Execution: { NativeSessionConfirmed: true, SessionId: CompactQueueFixtures.Session } }],
                    "the inert warm-up established a real persisted exact Codex resume anchor");
                // Use the normal submit control for the initial slash command;
                // the plain follow-up below specifically exercises keyboard Enter.
                vm.ComposerText = "/compact";
                var primary = composer.FindControl<Button>("PrimarySendButton")!;
                WaitFor(() => primary.IsEffectivelyVisible && primary.IsEffectivelyEnabled && input.Text == "/compact",
                    "the exact explicit command can be submitted through the real native Send control");
                Click(window, primary);
                WaitFor(() => driver.Starts == 2 && driver.ExplicitReady && vm.IsActiveThreadRunning &&
                        vm.ActiveTurns.LastOrDefault()?.Record.UserMessage == "/compact" &&
                        ordinary.IsEffectivelyVisible && !queue.IsEffectivelyVisible && !vm.CanSteer &&
                        input.Text == "",
                    "the real explicit compact submission reached the original session but the compact item is not yet observed");
                Type(followUp);
                Enter();
                Require(input.Text == followUp && reader.ReadComposerQueue().Count == 0 && driver.Starts == 2 &&
                    !queue.IsEffectivelyVisible && !driver.ExplicitToken.IsCancellationRequested,
                    "absence of a steer lease before accepted compaction is not permission to queue");

                driver.BeginExplicit.TrySetResult();
                WaitFor(() => Compacting() == 1 && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                        vm.ActiveTurns.LastOrDefault()?.VisibleActivities is [{ Item.Lifecycle: TurnActivityLifecycle.Running }] &&
                        !vm.CanSteer && input.Text == followUp &&
                        ComposerPreferences.Read(reader.ReadSetting).FollowUp == ComposerFollowUp.Steer,
                    "the same owned explicit compact item visibly runs with a real follow-up and default Steer");
                Console.WriteLine("Native explicit compaction queue preflight: exact resumed run, real visible compact item, and untouched plain draft.");
                Enter();
                var stored = reader.ReadComposerQueue();
                Require(stored.Count == 1 && stored[0].ThreadId == thread.ThreadId && stored[0].Text == followUp &&
                        !stored[0].Claimed && stored[0].Selection == selection && input.Text == "" && driver.Starts == 2,
                    "Explicit compact queue red: normal Enter must queue one owned plain follow-up without interrupting compaction");
                var persisted = stored.Single();
                WaitFor(() => vm.QueuedPrompts.Count == 1 && queue.IsEffectivelyVisible &&
                        !ordinary.IsEffectivelyVisible && !queue.IsEffectivelyEnabled,
                    "the explicit compact seat remains Queue-only after its submitted draft was cleared");
                var row = vm.QueuedPrompts.Single();
                T Row<T>(string name) where T : Control => composer.GetVisualDescendants().OfType<T>().Single(item =>
                    item.Name == name && item.IsEffectivelyVisible && ReferenceEquals(item.DataContext, row));
                var sendNow = Row<Button>("QueueSendNowButton");
                var edit = Row<Button>("QueueEditButton");
                var remove = Row<Button>("QueueRemoveButton");
                var dash = Row<Rectangle>("QueuedPromptDash");
                Require(dash.StrokeDashArray is { Count: > 0 } && dash.StrokeThickness > 0 &&
                        dash.Bounds.Width > 0 && !sendNow.IsEffectivelyEnabled && edit.IsEffectivelyEnabled && remove.IsEffectivelyEnabled &&
                        !composer.GetVisualDescendants().OfType<StackPanel>().Any(p => p.Name == "QueueShortcutKeys" && p.IsEffectivelyVisible),
                    "the dashed row is mounted with no force-send shortcut and with the safe actions intact");
                Hint(sendNow, "still queued", "仍在队列中");
                Hint(edit, "Edit in the composer", "在输入框中编辑");
                Hint(remove, "Remove from queue", "从队列中移除");
                Click(window, edit);
                var queuedEditor = composer.FindControl<TextBox>("QueuedEditInput")!;
                WaitFor(() => queuedEditor.IsFocused && queuedEditor.Text == followUp && vm.IsEditingQueuedPrompt,
                    "the actual Edit action opens this exact local queued text during compaction");
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                WaitFor(() => !vm.IsEditingQueuedPrompt && input.Text == "" &&
                        reader.ReadComposerQueue().SingleOrDefault()?.Id == persisted.Id && Compacting() == 1,
                    "native Escape leaves the edit and keeps the exact durable queue and live compact run");

                vm.ActiveThread = peer;
                WaitFor(() => !queue.IsEffectivelyVisible && input.Text == peerText && !vm.HasQueuedPrompts,
                    "a compact notice and its queue never leak onto the peer's active composer");
                Require(reader.ReadComposerQueue().Single().Id == persisted.Id && reader.ReadComposerDraft(peer.ThreadId) == peerText,
                    "a visit switch leaves both durable owners intact");
                vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == thread.ThreadId);
                WaitFor(() => vm.ActiveThread?.ThreadId == thread.ThreadId && Compacting() == 1 &&
                        vm.QueuedPrompts.SingleOrDefault()?.Id == persisted.Id,
                    "the original running visit retains its exact queued row");
                row = vm.QueuedPrompts.Single();
                Click(window, Row<Button>("QueueRemoveButton"));
                WaitFor(() => reader.ReadComposerQueue().Count == 0 && !vm.HasQueuedPrompts &&
                        driver.Starts == 2 && !driver.ExplicitToken.IsCancellationRequested && Compacting() == 1,
                    "safe removal never interrupts compaction or launches work");
                driver.EndExplicit.TrySetResult();
                WaitFor(() => !vm.IsActiveThreadRunning && reader.GetThread(thread.ThreadId)?.Turns.Count == 2,
                    "the explicit compact run ended normally without another provider invocation");

                Type("Continue the original work");
                Enter();
                CheckAutomaticCompaction();
                Require(input.Text == "Keep this automatic-phase draft",
                    "ordinary automatic compaction preserves its refused draft when the normal steer lease later arrives");
                Require(reader.ReadComposerQueue().Count == 0 && driver.SteerCalls == 0 &&
                        reader.ReadComposerDraft(peer.ThreadId) == peerText,
                    "a phase transition never changes queue, peer draft or provider without a user action");
                driver.EndAutomatic.TrySetResult();
                WaitFor(() => !vm.IsActiveThreadRunning && reader.GetThread(thread.ThreadId)?.Turns.Count == 3,
                    "the ordinary inert turn settles with no follow-up launches");
                Console.WriteLine("Native explicit compaction queue accepted: Enter queued the exact owner once; disabled send, real hover, safe actions, peer and automatic phase intact.");

                int Compacting() => timeline.GetVisualDescendants().OfType<TextBlock>().Count(block =>
                    block.IsEffectivelyVisible && block.Text is ("正在压缩上下文" or "Compacting context"));
                void CheckAutomaticCompaction()
                {
                    WaitFor(() => Compacting() == 1 && driver.Starts == 3 && !vm.CanSteer &&
                            ordinary.IsEffectivelyVisible && !queue.IsEffectivelyVisible && input.Text == "",
                        "the same rendered compaction activity without an accepted explicit token or steer lease remains ordinary");
                    Type("Keep this automatic-phase draft");
                    Enter();
                    Require(input.Text == "Keep this automatic-phase draft" && reader.ReadComposerQueue().Count == 0 &&
                            driver.Starts == 3 && driver.SteerCalls == 0 && !queue.IsEffectivelyVisible && Compacting() == 1,
                        "ordinary automatic compaction with no lease preserves the fresh follow-up, creating no queue or new turn");
                    driver.OfferAutomaticLease.TrySetResult();
                    WaitFor(() => Compacting() == 1 && vm.CanSteer && ordinary.IsEffectivelyVisible &&
                            !queue.IsEffectivelyVisible,
                        "the same automatic phase keeps its confirmed original steer capability when the lease arrives");
                }
                void Type(string value)
                {
                    Require(input.Focus() && input.IsFocused && string.IsNullOrEmpty(input.Text),
                        "the real empty composer input owns the physical text");
                    window.KeyTextInput(value);
                    WaitFor(() => input.Text == value && vm.ComposerText == value, "native input owns the exact fixture text");
                }
                void Enter()
                {
                    Require(input.Focus() && input.IsFocused, "the native editor owns primary Enter");
                    var before = vm.SendPromptCommand.ExecutionTask;
                    var observed = 0;
                    void ObserveEnter(object? _, KeyEventArgs args)
                    {
                        if (args.Key == Key.Enter && args.KeyModifiers == KeyModifiers.None && args.Handled && ReferenceEquals(args.Source, input))
                            observed++;
                    }
                    input.AddHandler(InputElement.KeyDownEvent, ObserveEnter,
                        Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
                    try
                    {
                        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        Pump(160);
                    }
                    finally { input.RemoveHandler(InputElement.KeyDownEvent, ObserveEnter); }
                    Require(observed == 1, "one genuine unmodified Enter reached the focused real composer input");
                    if (vm.SendPromptCommand.ExecutionTask is { } action && !ReferenceEquals(action, before))
                        WaitFor(() => action.IsCompletedSuccessfully,
                            "the actual dispatched send-or-queue action settled");
                }
                void Hint(Button button, string en, string zh)
                {
                    window.MouseMove(Center(button, window));
                    if (!ToolTip.GetIsOpen(button)) RunTimerLoop();
                    WaitFor(() => ToolTip.GetIsOpen(button) && button.GetValue(ToolTipDiagnostics.ToolTipProperty) is
                        ToolTip { IsEffectivelyVisible: true, Content: string content } &&
                        (content.Contains(en, StringComparison.OrdinalIgnoreCase) || content.Contains(zh, StringComparison.Ordinal)),
                        "actual queued row hover shows its own hint: " + en);
                }
            }
            finally
            {
                window.Close();
                owner.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class CompactQueueFixtures : IStreamingProviderDriver
    {
        internal const string Session = "native-compact-queue-session";
        private int _starts, _steerCalls, _explicitReady;
        internal int Starts => Volatile.Read(ref _starts);
        internal int SteerCalls => Volatile.Read(ref _steerCalls);
        internal bool ExplicitReady => Volatile.Read(ref _explicitReady) != 0;
        internal TaskCompletionSource BeginExplicit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource EndExplicit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource OfferAutomaticLease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource EndAutomatic { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken ExplicitToken { get; private set; }
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Inert compact fixture";
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No provider probing or launch.");
        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref _starts);
            Require(call is >= 1 and <= 3 && request.Launch is { Remote: null } && !request.IsDelegated &&
                    request.ConversationOwnerId is not null && request.CodexThreadReuseScope is not null,
                "only the three expected locally owned inert turns are admitted");
            if (request.StartupBoundary is { } startup)
                Require(await startup.BeforeFirstPromptWrite(cancellationToken) &&
                        await startup.OnProviderAcceptedPrompt(cancellationToken),
                    "the fixture observes the same owned startup receipt route before acknowledging");
            var nativeTurn = "native-compact-queue-turn-" + call;
            var explicitCompact = call == 2;
            if (call > 1)
                Require(request.ResumeSessionId == Session && request.Command is null &&
                        request.Attachments is (null or { Count: 0 }) &&
                        request.Prompt == (explicitCompact ? "/compact" : "Continue the original work"),
                    "the resumed explicit compact is the exact attachment-free command, never an ordinary lookalike");
            if (explicitCompact)
            {
                ExplicitToken = cancellationToken;
                Volatile.Write(ref _explicitReady, 1);
            }
            yield return new(ProviderStreamEventKind.SessionIdentity, Session, NativeTurnId: nativeTurn);
            if (call > 1)
            {
                if (explicitCompact) await BeginExplicit.Task.WaitAsync(cancellationToken);
                yield return Project("item/started");
                if (!explicitCompact)
                {
                    await OfferAutomaticLease.Task.WaitAsync(cancellationToken);
                    var identity = new NativeSteerTurnIdentity(request.NativeSteerRunId!.Value, Session, nativeTurn);
                    request.RegisterNativeSteer!(new(identity, new NativeSteerLease(identity,
                        new(request.Selection, request.RuntimeMode, request.InteractionMode), true, (_, _) =>
                        {
                            Interlocked.Increment(ref _steerCalls);
                            throw new InvalidOperationException("This fixture does not send any steer.");
                        })));
                }
                await (explicitCompact ? EndExplicit : EndAutomatic).Task.WaitAsync(cancellationToken);
                yield return Project("item/completed");
            }
            yield return new(ProviderStreamEventKind.Completed, "Finished.");
            ProviderStreamEvent Project(string method)
            {
                const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
                using var raw = JsonDocument.Parse("{\"threadId\":\"" + Session + "\",\"turnId\":\"" + nativeTurn +
                    "\",\"item\":{\"type\":\"contextCompaction\",\"id\":\"item-1\"}}");
                var projection = typeof(CodexCliDriver).GetMethod("ProjectNotification", flags)!;
                var item = (ProviderStreamEvent)projection.Invoke(null,
                    [method, raw.RootElement, new HashSet<string>(StringComparer.Ordinal)])!;
                var bind = typeof(CodexCliDriver).GetMethod("BindOwnedExplicitCompaction", flags);
                return bind is null ? item : (ProviderStreamEvent)bind.Invoke(null, [item, explicitCompact, nativeTurn])!;
            }
        }
    }
}
