using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Diagnostics;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;
using Path = System.IO.Path;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // QueuedRunsControl.tsx:304–464,586–684. No injected queue, run state or preview renderer.
    internal static void NativeQueueBubble()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string first = "  retries: 3\n  timeout: 30", second = "Check the headings", draft = "Independent draft";
        var root = Directory.CreateTempSubdirectory("libercode-queue-bubble-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSettings([("project.location:fixture", root.FullName), ("providers.enableUpdateChecks", "false"),
                ("providers.configured", "[]")]);
            var driver = new QueueBubbleDriver();
            var selection = new ModelSelection("queue-fixture", driver.Kind, "fixture-model", "");
            var thread = store.CreateThread("fixture", "Fixture", "Queue bubble", selection);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var type = typeof(MainWindowViewModel);
            var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(vm)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            drivers[driver.Kind] = driver;
            type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new ProviderInstanceInfo[]
            {
                new(selection.InstanceId, driver.Kind, "Inert Codex", "", true, true,
                    [new(selection.ModelId, "Fixture model", driver.Kind, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName))
            });
            vm.ActiveThread = null;
            vm.ActiveThread = thread;
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 900, Height = 820, Content = composer };
            try
            {
                window.Show();
                Submit("Work.", null);
                WaitFor(() => driver.Starts == 1 && vm.IsActiveThreadRunning && vm.CanSendActiveFollowUp && !vm.CanSteer &&
                    store.ReadProviderStartup(thread.ThreadId)?.Phase == ProviderStartupPhase.Accepted,
                    "one in-process turn is running before it registers its steer lease");
                Submit(first, "queue");
                Submit(second, "queue");
                var main = composer.FindControl<TextBox>("MessageInput")!;
                WaitFor(() => main.IsEffectivelyVisible && string.IsNullOrEmpty(main.Text) && vm.QueuedPrompts.Count == 2 &&
                    store.ReadComposerQueue().Select(x => x.Text).SequenceEqual([first, second]),
                    "both ordinary Queue actions persist their full messages and clear only the submitted draft");
                var head = vm.QueuedPrompts[0];
                var tail = vm.QueuedPrompts[1];
                Pump(80);
                Require(Row<Rectangle>(head, "QueuedPromptDash") is { StrokeDashArray.Count: > 0, StrokeThickness: > 0 } dash &&
                    !Transparent(dash.Stroke) && Transparent(dash.Fill) && dash.Bounds.Width > 0 && dash.Bounds.Height > 0,
                    "a running turn exposes a dashed queued bubble without opening a drawer");
                var bubble = Row<Control>(head, "QueuedPromptBubble")!;
                var text = bubble.GetVisualDescendants().OfType<TextBlock>().Single(x => x.IsEffectivelyVisible && x.Text == first);
                Require(text.TextWrapping == TextWrapping.Wrap && text.Bounds.Height > text.FontSize * 1.5 &&
                    bubble.Bounds.Width <= main.Bounds.Width * .85 && Center(bubble, window).X > Center(main, window).X &&
                    Center(bubble, window).Y < Center(main, window).Y, "the right-aligned wrapped bubble preserves indentation above the main editor");
                Require(Row<Button>(head, "QueueSendNowButton") is { IsEffectivelyEnabled: false } disabled &&
                    ToolTip.GetTip(disabled) is string { Length: > 0 } &&
                    Edit(head).IsEffectivelyEnabled && Remove(head).IsEffectivelyEnabled && driver.Writes.Count == 0,
                    "before a confirmed lease, only safe queue actions are available");
                driver.Ready.SetResult();
                WaitFor(() => vm.CanSteer && Row<Button>(head, "QueueSendNowButton") is { IsEffectivelyEnabled: true } &&
                    Row<Button>(tail, "QueueSendNowButton") is { IsEffectivelyEnabled: true },
                    "the active lease enables explicit per-row Send now");
                var send = Row<Button>(head, "QueueSendNowButton")!;
                var parts = Labels(send);
                Require(parts.Any(t => t is "立即发送" or "Send now") && parts.Contains("Ctrl") && parts.Contains("↵") &&
                    !Labels(Row<Button>(tail, "QueueSendNowButton")!).Contains("↵") &&
                    Center(send, window).Y > Center(bubble, window).Y && Center(send, window).X < Center(Edit(head), window).X &&
                    Center(Edit(head), window).X < Center(Remove(head), window).X, "only the head shows shortcut keys; edit and remove follow send");
                Hint(send, "发送到当前轮次 (Ctrl+Enter)", "Send into the current turn (Ctrl+Enter)");
                vm.ComposerText = draft;
                WaitFor(() => main.Text == draft, "a separate draft remains available while the queue is live");
                Hint(Edit(tail), "在输入框中编辑 (Alt+Up)", "Edit in the composer (Alt+Up)");
                Press(Edit(tail));
                var input = composer.FindControl<TextBox>("QueuedEditInput")!;
                WaitFor(() => input.IsFocused && input.Text == second, "editing opens the selected queued text");
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                WaitFor(() => !input.IsEffectivelyVisible && main.IsFocused && main.Text == draft, "Escape restores the independent editor");
                var selected = Row<Button>(tail, "QueueSendNowButton")!;
                Require(selected.Focusable && selected.IsTabStop && ToolTip.GetTip(selected) is "发送到当前这一轮" or "Send into the current turn",
                    "the later send action is keyboard reachable and does not advertise the head shortcut");
                Press(selected);
                WaitFor(() => driver.Writes.Count == 1 && store.ReadComposerQueue().Single(x => x.Id == tail.Id).Claimed,
                    "only the clicked later row is reserved while awaiting the inert receipt");
                Require(driver.Writes.Single() == second && !store.ReadComposerQueue().Single(x => x.Id == head.Id).Claimed &&
                    vm.QueuedPrompts.SequenceEqual([head, tail]) && main.Text == draft && !vm.CanSteer,
                    "the first row, unsent draft and pending guide are not consumed before acknowledgement");
                driver.Accept.SetResult();
                WaitFor(() => vm.QueuedPrompts.SequenceEqual([head]) && store.ReadComposerQueue().Single().Id == head.Id,
                    "the matching receipt consumes just the chosen row");
                Hint(Remove(head), "从队列中移除", "Remove from queue");
                Press(Remove(head));
                WaitFor(() => !vm.HasQueuedPrompts && store.ReadComposerQueue().Count == 0, "remove cancels only the remaining prompt");
                driver.Release.SetResult();
                WaitFor(() => !vm.IsActiveThreadRunning && store.GetThread(thread.ThreadId)!.Turns.Count == 1, "one offline turn settles");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                Require(reopened.GetThread(thread.ThreadId)!.Turns.Single().Execution!.SteerTexts().SequenceEqual([second]) &&
                    driver.Starts == 1 && driver.Writes.SequenceEqual([second]) && reopened.ReadComposerQueue().Count == 0 &&
                    main.Text == draft && vm.ComposerText == draft, "one acknowledged guide, no extra turn and no loss of the main draft");

                void Submit(string body, string? action)
                {
                    vm.ComposerText = body;
                    var task = vm.SendPromptCommand.ExecuteAsync(action);
                    WaitFor(() => task.IsCompletedSuccessfully && vm.ComposerText == "", "the native composer accepts the local action");
                }
                T? Row<T>(QueuedPrompt row, string name) where T : Control => composer.GetVisualDescendants().OfType<T>()
                    .SingleOrDefault(x => x.IsEffectivelyVisible && ReferenceEquals(x.DataContext, row) && x.Name == name);
                Button Edit(QueuedPrompt row) => Row<Button>(row, "QueueEditButton")!;
                Button Remove(QueuedPrompt row) => Row<Button>(row, "QueueRemoveButton")!;
                static string?[] Labels(Button button) => button.GetVisualDescendants().OfType<TextBlock>()
                    .Where(x => x.IsEffectivelyVisible).Select(x => x.Text).ToArray();
                void Hint(Button button, string zh, string en)
                {
                    Require(button.Focusable && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)) &&
                        ToolTip.GetTip(button) is string value && (value == zh || value == en), "native accessible action and tip: " + en);
                    window.MouseMove(Center(button, window));
                    if (!ToolTip.GetIsOpen(button)) RunTimerLoop();
                    WaitFor(() => ToolTip.GetIsOpen(button) && button.GetValue(ToolTipDiagnostics.ToolTipProperty) is
                        ToolTip { IsEffectivelyVisible: true, Content: string live } && live == (string)ToolTip.GetTip(button)!,
                        "the native hover opens the correct action hint: " + en);
                }
                void Press(Button button)
                {
                    Require(button.IsEffectivelyEnabled && window.InputHitTest(Center(button, window)) is Visual hit &&
                        (hit == button || button.IsVisualAncestorOf(hit)), "the actual queued action owns its hit target");
                    Click(window, button);
                }
            }
            finally
            {
                window.Close();
                type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(true); }
    }

    private sealed class QueueBubbleDriver : IStreamingProviderDriver
    {
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "In-process queue fixture";
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Accept { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Starts { get; private set; }
        public List<string> Writes { get; } = [];
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No real provider probe.");
        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Starts++;
            // Match the real Codex driver's callback ordering before registering a native steer lease.
            Require(request.StartupBoundary is { } && await request.StartupBoundary.BeforeFirstPromptWrite(cancellationToken) &&
                await request.StartupBoundary.OnProviderAcceptedPrompt(cancellationToken),
                "the inert provider owns an accepted direct-start receipt");
            var id = new NativeSteerTurnIdentity(request.NativeSteerRunId!.Value, "queue-session", "queue-turn");
            yield return new(ProviderStreamEventKind.SessionIdentity, id.ThreadId, NativeTurnId: id.NativeTurnId);
            await Ready.Task.WaitAsync(cancellationToken);
            var lease = new NativeSteerLease(id, new(request.Selection, request.RuntimeMode, request.InteractionMode), true, Offer);
            request.RegisterNativeSteer!(new(id, lease));
            await Release.Task.WaitAsync(cancellationToken);
            yield return new(ProviderStreamEventKind.Completed, "Finished.");

            async ValueTask<NativeSteerReceipt> Offer(NativeSteerRequest input, CancellationToken token)
            {
                Writes.Add(input.Text);
                await Accept.Task.WaitAsync(token);
                return new(id.NativeTurnId);
            }
        }
    }
}
