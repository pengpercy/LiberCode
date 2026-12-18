using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    internal static void NativeBackgroundThreadAnnouncement(bool replayOlder = false)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Requires the opt-in Linux shell-free fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "background-visit-fixture";
        var root = Directory.CreateTempSubdirectory("libercode-background-visit-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var selection = new ModelSelection("fixture-background-visit", ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline fixture", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName));
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting($"project.location:{project}", root.FullName);
            var peer = store.CreateThread(project, "Fixture", "Update docs", selection);
            var selected = store.CreateThread(project, "Fixture", "Fix login redirect", selection);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var driver = new BackgroundAnnouncementFixtureDriver();
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
            ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!)[driver.Kind] = driver;
            var window = new MainWindow { Width = 1250, Height = 830, DataContext = vm };
            try
            {
                window.Show();
                window.Activate();
                Pump(170);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                var region = window.FindControl<TextBlock>("BackgroundThreadAnnouncementRegion");
                var automation = region is null ? null : ControlAutomationPeer.CreatePeerForElement(region);
                var notices = new List<(string EventName, string PeerName)>();
                if (automation is not null)
                    automation.PropertyChanged += (_, args) =>
                    {
                        if (args.Property == AutomationElementIdentifiers.NameProperty &&
                            args.NewValue is string { Length: > 0 } name)
                            notices.Add((name, automation.GetName()));
                    };

                BackgroundThreadAnnouncement.Snapshot? firstCompletion = null;
                Click(window, Row(selected.ThreadId));
                for (var index = 1; index <= 3; index++)
                {
                    var run = index;
                    Require(input.IsFocused || input.Focus(), "the actual selected Composer has focus");
                    window.KeyTextInput($"Fixture request {run}");
                    Await(() => input.Text == $"Fixture request {run}" && send.IsEffectivelyEnabled &&
                        vm.SelectedProvider?.InstanceId == selection.InstanceId,
                        "the real Composer only routes to the controlled local driver");
                    Click(window, send);
                    Await(() => driver.Requests.Count == run && vm.ActiveThread is { Status: ThreadStatus.Running } current &&
                        current.ThreadId == selected.ThreadId, "the exact owned fixture request is running");
                    Click(window, Row(peer.ThreadId));
                    Await(() => vm.ActiveThread?.ThreadId == peer.ThreadId, "a real row mounts the other foreground conversation");
                    Require(input.IsFocused || input.Focus(), "the other foreground editor actually owns focus");

                    if (run == 1)
                    {
                        driver.StepFirstRun(0);
                        Await(BackgroundWaiting, "the exact background owner entered its real approval pause");
                        if (automation is not null)
                        {
                            Await(() => notices.Count >= 1, "the live provider approval caused its own request announcement");
                            RequireNotice(0, "Needs approval: Fix login redirect", "需要审批：Fix login redirect");
                        }
                        driver.StepFirstRun(1);
                        Await(() => Rows().Any(row => row.Thread.ThreadId == selected.ThreadId &&
                            row.Thread.Status == ThreadStatus.Running), "denying the inert approval returns this run to running");
                        driver.StepFirstRun(2);
                        Await(BackgroundWaiting, "the exact background owner entered its real question pause");
                        if (automation is not null)
                        {
                            Await(() => notices.Count >= 2, "the live user question caused its own request announcement");
                            RequireNotice(1, "Needs your input: Fix login redirect", "需要你的输入：Fix login redirect");
                        }
                        driver.StepFirstRun(3);
                    }
                    driver.Complete(run);
                    var status = run == 3 ? ThreadStatus.Failed : ThreadStatus.Completed;
                    Await(() => observer.GetThread(selected.ThreadId) is { } durable && durable.Turns.Count == run &&
                        durable.Turns.LastOrDefault()?.Execution?.Status == status &&
                        Rows().Any(row => row.Thread.ThreadId == selected.ThreadId && row.Thread.Turns.Count == run),
                        "the exact background settlement reached both SQLite and the mounted workspace");
                    Require(vm.ActiveThread?.ThreadId == peer.ThreadId && input.IsFocused && window.IsActive &&
                        observer.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                        driver.Requests.All(request => request.ConversationOwnerId == selected.ThreadId),
                        "the real background transition does not switch conversations, move focus or send from the foreground");
                    if (run == 1)
                    {
                        Console.WriteLine("W1107 native preflight: exact local background run settled in SQLite while another conversation stayed focused.");
                        Require(region is not null && automation is not null,
                            "W1107 red: the mounted workspace has no native background-thread announcement region.");
                        Require(AutomationProperties.GetLiveSetting(region!) == AutomationLiveSetting.Polite &&
                            automation!.GetLiveSetting() == AutomationLiveSetting.Polite && !region!.Focusable && !region.IsFocused,
                            "the mounted accessibility peer is polite and noninteractive");
                    }
                    var expectedCount = run + 2;
                    Await(() => notices.Count >= expectedCount, $"background settlement {run} produced an actual Avalonia automation event");
                    var expected = run == 3 ? new[] { "Failed: Fix login redirect", "失败：Fix login redirect" }
                        : new[] { "Done: Fix login redirect", "已完成：Fix login redirect" };
                    RequireNotice(expectedCount - 1, expected[0], expected[1]);
                    if (replayOlder && run <= 2)
                    {
                        var durable = observer.GetThread(selected.ThreadId)!;
                        var captured = CaptureSnapshot(durable);
                        Require(captured.Id == durable.ThreadId && captured.RunId == durable.Turns[^1].Execution?.ApplicationRunId &&
                            !string.IsNullOrWhiteSpace(captured.RunId) && captured.Terminal == BackgroundThreadAnnouncement.Outcome.Done,
                            "the captured projection belongs to this actual durable local completion");
                        if (run == 1)
                            firstCompletion = captured;
                        else
                        {
                            Require(firstCompletion is not null && firstCompletion.RunId != captured.RunId &&
                                firstCompletion.RunId == durable.Turns[0].Execution?.ApplicationRunId,
                                "the delayed frame is the exact same previously accepted run of the same owner");
                            if (typeof(BackgroundThreadAnnouncement.Snapshot).GetProperty("CompletedAt") is { } time)
                                Require(time.GetValue(firstCompletion) is DateTimeOffset older &&
                                    time.GetValue(captured) is DateTimeOffset newer && older < newer,
                                    "the production snapshots carry ordered exact-owner completion stamps");
                            var foreground = CaptureSnapshot(observer.GetThread(peer.ThreadId)!);
                            Console.WriteLine("Native completion order preflight: two real durable background Done events reached the mounted peer before replaying the captured older projection.");
                            Publish(firstCompletion!, foreground);
                            Pump(100);
                            Require(notices.Count == expectedCount,
                                "Native completion order semantic gap: the delayed older Done frame must not announce again.");
                            Publish(captured, foreground);
                            Pump(100);
                            Require(notices.Count == expectedCount && input.IsFocused && vm.ActiveThread?.ThreadId == peer.ThreadId &&
                                observer.GetThread(selected.ThreadId)!.Turns.Select(turn => turn.TurnId).SequenceEqual(durable.Turns.Select(turn => turn.TurnId)) &&
                                observer.GetThread(peer.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0,
                                "replaying the current projection stays quiet without moving focus or mutating SQLite");
                            Console.WriteLine("Native completion order accepted: neither replayed Done projection announced again.");
                        }
                    }
                    vm.MarkUnread(observer.GetThread(selected.ThreadId)!);
                    Pump(100);
                    Require(notices.Count == expectedCount, "an unrelated sidebar rebuild does not repeat a settled announcement");
                    if (run < 3)
                    {
                        Click(window, Row(selected.ThreadId));
                        Await(() => vm.ActiveThread?.ThreadId == selected.ThreadId, "the next real request reuses the same conversation");
                        Require(notices.Count == expectedCount, "visiting the conversation does not replay an old ending");
                    }
                }
                var runIds = observer.GetThread(selected.ThreadId)!.Turns.Select(turn => turn.Execution?.ApplicationRunId).ToArray();
                Require(observer.ReadComposerQueue().Count == 0 && notices[2] == notices[3] &&
                    runIds.All(id => !string.IsNullOrWhiteSpace(id)) && runIds.Distinct().Count() == 3,
                    "two different durable runs with identical text each reached the same native peer exactly once");
                Console.WriteLine("W1107 native background announcements: approval, input, two distinct Done and one Failed through the real polite peer without focus change or replay.");

                // Deliberately redeliver a previously observed valid snapshot at the
                // projection boundary, not at the protected provider or database boundary.
                BackgroundThreadAnnouncement.Snapshot CaptureSnapshot(ThreadRecord thread) =>
                    (BackgroundThreadAnnouncement.Snapshot)typeof(MainWindowViewModel)
                        .GetMethod("BackgroundAnnouncementSnapshot", hidden)!
                        .Invoke(vm, [thread, LocalThreadActivityPhase.Inactive, false, null, null])!;
                void Publish(params BackgroundThreadAnnouncement.Snapshot[] frame) =>
                    typeof(MainWindowViewModel).GetMethod("PublishBackgroundAnnouncementFrame", hidden)!.Invoke(vm, [frame]);

                bool BackgroundWaiting() => Rows().Any(row => row.Thread.ThreadId == selected.ThreadId &&
                    row.Thread.Status == ThreadStatus.Waiting) && vm.ActiveThread?.ThreadId == peer.ThreadId && input.IsFocused;
                void RequireNotice(int at, string english, string chinese) =>
                    Require(notices.Count == at + 1 && notices[at].EventName == notices[at].PeerName &&
                        (notices[at].EventName == english || notices[at].EventName == chinese),
                        "the actual peer raises the exact localized announcement once without moving focus");
                IEnumerable<ThreadRow> Rows() => vm.RecentThreads.Concat(vm.RunningThreads).Concat(vm.SettledThreads);
                Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row &&
                    row.Thread.ThreadId == id);
            }
            finally
            {
                driver.CompleteAll();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
        static void Await(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 325 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }

    internal static void NativeBackgroundSnoozedAttention()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Requires the opt-in Linux shell-free fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "background-snoozed-fixture";
        const string title = "Snoozed background owner";
        var deadline = new DateTimeOffset(2099, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var root = Directory.CreateTempSubdirectory("libercode-background-snoozed-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var selection = new ModelSelection(project, ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline fixture", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting($"project.location:{project}", root.FullName);
            var foreground = store.CreateThread(project, "Fixture", "Foreground stays focused", selection);
            var target = store.CreateThread(project, "Fixture", title, selection);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var driver = new BackgroundAnnouncementFixtureDriver(requestRun: 2);
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
            ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!)[driver.Kind] = driver;
            var window = new MainWindow { Width = 1250, Height = 830, DataContext = vm };
            try
            {
                window.Show();
                window.Activate();
                Pump(170);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                var region = window.FindControl<TextBlock>("BackgroundThreadAnnouncementRegion")!;
                var automation = ControlAutomationPeer.CreatePeerForElement(region)!;
                var notices = new List<(string EventName, string PeerName)>();
                automation.PropertyChanged += (_, args) =>
                {
                    if (args.Property == AutomationElementIdentifiers.NameProperty &&
                        args.NewValue is string { Length: > 0 } name)
                        notices.Add((name, automation.GetName()));
                };

                StartBackgroundRun(1);
                driver.Complete(1);
                Await(() => observer.GetThread(target.ThreadId) is { Turns.Count: 1 } durable &&
                    durable.Turns[0].Execution?.Status == ThreadStatus.Completed &&
                    vm.Threads.Any(row => row.ThreadId == target.ThreadId && row.Turns.Count == 1 &&
                        row.Status == ThreadStatus.Completed),
                    "the first snoozed background completion is mounted and persisted");
                Require(notices.Count == 0 && ForegroundOwnsInput() &&
                    observer.ReadThreadUiStates()[target.ThreadId].SnoozedUntil == deadline,
                    "completing while snoozed remains silent without moving the foreground");
                vm.Snooze(Target(), null);
                Await(() => observer.ReadThreadUiStates()[target.ThreadId].SnoozedUntil is null,
                    "waking goes through the ordinary durable local snooze path");
                Require(notices.Count == 0 && ForegroundOwnsInput(), "waking the identical completed run cannot replay its notice");

                StartBackgroundRun(2);
                driver.StepFirstRun(0);
                Await(() => Rows().Any(row => row.Thread.ThreadId == target.ThreadId &&
                    row.Thread.Status == ThreadStatus.Waiting) && ForegroundOwnsInput() &&
                    observer.ReadThreadUiStates()[target.ThreadId].SnoozedUntil == deadline,
                    "a real background provider approval is waiting while this exact run remains durably snoozed");
                Console.WriteLine("Native snoozed attention preflight: a completed snoozed run stays silent after waking; a newer owned approval waits on a snoozed background route.");
                Await(() => notices.Count >= 1,
                    "Native snoozed attention semantic gap: the fresh background approval must announce while its conversation is snoozed.");
                Require(notices.Count == 1 && notices[0].EventName == notices[0].PeerName &&
                    notices[0].EventName is "Needs approval: Snoozed background owner" or "需要审批：Snoozed background owner" &&
                    ForegroundOwnsInput(),
                    "the mounted polite accessibility peer announces only the exact new approval without stealing focus");
                vm.MarkUnread(Target());
                Pump(125);
                Require(notices.Count == 1 && ForegroundOwnsInput() &&
                    driver.Requests.All(request => request.ConversationOwnerId == target.ThreadId) &&
                    observer.GetThread(foreground.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0,
                    "a sidebar rebuild does not duplicate the approval, switch conversation, or send another message");
                Console.WriteLine("Native snoozed attention accepted: a snoozed completion stays silent and a fresh approval announces once.");

                void StartBackgroundRun(int run)
                {
                    if (run == 1) Click(window, Row(target.ThreadId));
                    else
                    {
                        Require(vm.SelectThreadCommand.CanExecute(Target()), "the real workspace navigation command can reopen the same conversation");
                        vm.SelectThreadCommand.Execute(Target());
                    }
                    Await(() => vm.ActiveThread?.ThreadId == target.ThreadId, "the actual target is selected");
                    Require(input.IsFocused || input.Focus(), "the actual target composer takes focus");
                    window.KeyTextInput($"Snoozed request {run}");
                    Await(() => input.Text == $"Snoozed request {run}" && send.IsEffectivelyEnabled,
                        "the fixture prompt appears in the actual Composer");
                    Click(window, send);
                    Await(() => driver.Requests.Count == run && vm.ActiveThread?.Status == ThreadStatus.Running,
                        "the owned runtime reached the offline driver and is still running");
                    Click(window, Row(foreground.ThreadId));
                    Await(() => vm.ActiveThread?.ThreadId == foreground.ThreadId, "the foreground stays on the other conversation");
                    Require(input.IsFocused || input.Focus(), "the other foreground composer owns keyboard focus");
                    vm.Snooze(Target(), deadline);
                    Await(() => observer.ReadThreadUiStates()[target.ThreadId].SnoozedUntil == deadline && ForegroundOwnsInput(),
                        "the real snooze path commits before the held background activity proceeds");
                }
                ThreadRecord Target() => vm.Threads.Single(item => item.ThreadId == target.ThreadId);
                bool ForegroundOwnsInput() => vm.ActiveThread?.ThreadId == foreground.ThreadId && input.IsFocused && window.IsActive;
                IEnumerable<ThreadRow> Rows() => vm.RecentThreads.Concat(vm.RunningThreads).Concat(vm.SettledThreads).Concat(vm.SnoozedThreads);
                Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row &&
                    row.Thread.ThreadId == id);
            }
            finally
            {
                driver.CompleteAll();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }

        static void Await(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 325 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }

    private sealed class BackgroundAnnouncementFixtureDriver(int requestRun = 1) : IStreamingProviderDriver
    {
        private readonly TaskCompletionSource[] _release = Enumerable.Range(0, 3)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private readonly TaskCompletionSource<bool> _requestsEnabled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource[] _requestPhase = Enumerable.Range(0, 4)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Inert background announcement fixture";
        public List<ProviderTurnRequest> Requests { get; } = [];
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This fixture must not start any real provider");
        internal void Complete(int run) => _release[run - 1].TrySetResult();
        internal void StepFirstRun(int phase)
        {
            if (phase == 0) _requestsEnabled.TrySetResult(true);
            _requestPhase[phase].TrySetResult();
        }

        internal void SkipFirstRunRequests() => _requestsEnabled.TrySetResult(false);
        internal void CompleteAll()
        {
            SkipFirstRunRequests();
            foreach (var phase in _release) phase.TrySetResult();
            foreach (var phase in _requestPhase) phase.TrySetResult();
        }

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var run = Requests.Count;
            if (run == requestRun && await _requestsEnabled.Task.WaitAsync(cancellationToken))
            {
                await _requestPhase[0].Task.WaitAsync(cancellationToken);
                var approval = (ProviderApproval)Activator.CreateInstance(typeof(ProviderApproval),
                    BindingFlags.Instance | BindingFlags.NonPublic, binder: null,
                    ["FixtureTool", "Synthetic approval", cancellationToken, TimeSpan.FromSeconds(20)], culture: null)!;
                yield return new(ProviderStreamEventKind.ApprovalRequired, "", Approval: approval);
                await _requestPhase[1].Task.WaitAsync(cancellationToken);
                approval.TryDecide(ProviderApprovalDecision.Deny);
                yield return new(ProviderStreamEventKind.ApprovalResolved, "", Approval: approval);

                await _requestPhase[2].Task.WaitAsync(cancellationToken);
                var question = (ProviderUserQuestion)Activator.CreateInstance(typeof(ProviderUserQuestion),
                    BindingFlags.Instance | BindingFlags.NonPublic, binder: null,
                    ["fixture-background-question", new ProviderUserQuestionItem[]
                        { new("input", "Synthetic", "Fixture question", false, [new("reply", "Synthetic option")]) }],
                    culture: null)!;
                yield return new(ProviderStreamEventKind.UserQuestionRequired, "", UserQuestion: question);
                await _requestPhase[3].Task.WaitAsync(cancellationToken);
                question.TryCancel();
                yield return new(ProviderStreamEventKind.UserQuestionResolved, "", UserQuestion: question);
            }
            await _release[run - 1].Task.WaitAsync(cancellationToken);
            yield return run == 3 ? new(ProviderStreamEventKind.Error, "Controlled fixture failure")
                : new(ProviderStreamEventKind.Completed, "Controlled fixture response");
        }
    }
}
