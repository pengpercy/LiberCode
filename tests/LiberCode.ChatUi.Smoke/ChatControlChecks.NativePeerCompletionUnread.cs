using System.Reflection;
using System.Text.Json;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePeerCompletionUnread()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Requires the Linux shell-free fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "peer-completion-unread";
        const string peerDraft = "Peer draft stays authored and unsent";
        var root = Directory.CreateTempSubdirectory("lc-peer-completion-unread-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var selection = new ModelSelection("fixture-peer-unread", ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline fixture", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting($"project.location:{project}", root.FullName);
            var manual = store.CreateThread(project, "Fixture", "Independent manual unread", selection);
            var peer = store.CreateThread(project, "Fixture", "Foreground peer", selection);
            var source = store.CreateThread(project, "Fixture", "Background source", selection);
            store.WriteComposerDraft(peer.ThreadId, peerDraft);
            var peerPayload = Payload(peer.ThreadId);
            var manualPayload = Payload(manual.ThreadId);
            var draftGuard = observer.ReadComposerDraftWriteGuard(peer.ThreadId);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var driver = new PeerCompletionUnreadDriver();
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
                Click(window, Row(source.ThreadId));
                vm.MarkUnread(manual); // Independent preexisting mark, not a claimed new action.
                Send("Complete after visiting peer", 1);
                Require(!Unread(source.ThreadId) && !Dot(source.ThreadId) &&
                    observer.GetThread(source.ThreadId)!.Turns.Count == 0,
                    "the foreground start is not already unread and no durable reply yet exists");
                Click(window, Row(peer.ThreadId));
                Await(() => vm.ActiveThread?.ThreadId == peer.ThreadId && window.IsActive &&
                    input.Text == peerDraft && input.Focus() && input.IsFocused,
                    "physical peer selection owns the active ordinary composer and its existing authored draft");
                var firstAway = MovePointerToComposer(peer.ThreadId);
                Require(!Unread(source.ThreadId) && !Dot(source.ThreadId) && Unread(manual.ThreadId) && Dot(manual.ThreadId),
                    "only the independent manual marker is present before background settlement");
                var sourceBaseline = observer.GetThread(source.ThreadId)!;
                Require(sourceBaseline.Turns.Count == 0 && PreservedPeer(),
                    "real peer selection changes neither durable source history nor peer draft");
                Console.WriteLine("Native peer unread preflight: physical Send and peer selection, real inert owner outstanding, independent untouched peer and manual mark.");
                driver.Release(1, true);
                Finished(1, ThreadStatus.Completed);
                AssertPointerAway(firstAway, peer.ThreadId);
                var completed = observer.GetThread(source.ThreadId)!;
                Require(completed.Turns[0].UserMessage == "Complete after visiting peer" &&
                    completed.Turns[0].AssistantMarkdown.Contains("Offline peer fixture 1", StringComparison.Ordinal) &&
                    completed.Turns[0].Execution is { Started: true, ProviderCompletedAt: not null,
                        Status: ThreadStatus.Completed, ApplicationRunId.Length: > 0 } &&
                    vm.ActiveThread?.ThreadId == peer.ThreadId && window.IsActive && input.IsFocused &&
                    input.Text == peerDraft && PreservedPeer() && Unread(manual.ThreadId) && Dot(manual.ThreadId) &&
                    !Mounted(source.ThreadId).IsRunning,
                    "exact successful durable background reply, no blocker, no focus/draft/peer/manual changes");
                if (!Unread(source.ThreadId) && !Dot(source.ThreadId) && !CompletedCaption(source.ThreadId))
                    Console.WriteLine("Native peer unread OLD red: ordinary successful peer completion must show its unread dot and Completed caption.");
                Require(Unread(source.ThreadId) && Dot(source.ThreadId) && CompletedCaption(source.ThreadId),
                    "Native peer unread OLD red: ordinary successful peer completion must show its unread dot and Completed caption.");
                var completedPayload = Payload(source.ThreadId);
                Pump(150);
                Require(Unread(source.ThreadId) && Dot(source.ThreadId) && Payload(source.ThreadId) == completedPayload &&
                    PreservedPeer() && input.IsFocused && input.Text == peerDraft,
                    "passive updates do not consume the exact unseen completion or alter its stored transcript");
                Click(window, Row(source.ThreadId));
                Await(() => vm.ActiveThread?.ThreadId == source.ThreadId && !Unread(source.ThreadId) &&
                    !Dot(source.ThreadId) && !CompletedCaption(source.ThreadId),
                    "only the actual source revisit clears its local unread indicator and caption");
                Require(Unread(manual.ThreadId) && Dot(manual.ThreadId) && Payload(source.ThreadId) == completedPayload && PreservedPeer(),
                    "actual revisit does not change the completed source, manual peer or saved draft");
                Console.WriteLine("Native peer unread completion: actual ordinary background success dot and Completed label; only explicit source revisit acknowledges.");

                Send("Complete after returning to source", 2);
                Click(window, Row(peer.ThreadId));
                Await(() => vm.ActiveThread?.ThreadId == peer.ThreadId && input.Text == peerDraft,
                    "second run leaves the source by the actual peer row");
                Click(window, Row(source.ThreadId));
                Await(() => vm.ActiveThread?.ThreadId == source.ThreadId && window.IsActive && input.Focus(),
                    "return to source before completion is a real foreground visit");
                var secondAway = MovePointerToComposer(source.ThreadId);
                driver.Release(2, true);
                Finished(2, ThreadStatus.Completed);
                AssertPointerAway(secondAway, source.ThreadId);
                Require(!Unread(source.ThreadId) && !Dot(source.ThreadId) && !CompletedCaption(source.ThreadId) &&
                    Unread(manual.ThreadId) && Dot(manual.ThreadId) && vm.ActiveThread?.ThreadId == source.ThreadId && PreservedPeer(),
                    "a source currently foreground when it completes is not marked unread by an earlier peer visit");

                Send("Fail after visiting peer", 3);
                Click(window, Row(peer.ThreadId));
                Await(() => vm.ActiveThread?.ThreadId == peer.ThreadId && input.Text == peerDraft && input.Focus(),
                    "third run leaves source via actual peer selection");
                var thirdAway = MovePointerToComposer(peer.ThreadId);
                driver.Release(3, false);
                Finished(3, ThreadStatus.Failed);
                AssertPointerAway(thirdAway, peer.ThreadId);
                Require(!Unread(source.ThreadId) && !Dot(source.ThreadId) &&
                    vm.ActiveThread?.ThreadId == peer.ThreadId && input.IsFocused && PreservedPeer() &&
                    Unread(manual.ThreadId) && Dot(manual.ThreadId) &&
                    driver.Requests.Count == 3 && driver.Requests.All(request => request.ConversationOwnerId == source.ThreadId),
                    "unsuccessful peer run does not acquire successful-completion unread, and no peer dispatch or draft mutation occurs");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                var full = reopened.GetThread(source.ThreadId)!;
                Require(full.Turns.Count == 3 && full.Turns[0].Execution!.ApplicationRunId != full.Turns[1].Execution!.ApplicationRunId &&
                    full.Turns[0].Execution!.Status == ThreadStatus.Completed && full.Turns[1].Execution!.Status == ThreadStatus.Completed &&
                    full.Turns[2].Execution!.Status == ThreadStatus.Failed &&
                    JsonSerializer.Serialize(full, LiberCodeJsonContext.Default.ThreadRecord) == Payload(source.ThreadId) &&
                    JsonSerializer.Serialize(reopened.GetThread(peer.ThreadId)!, LiberCodeJsonContext.Default.ThreadRecord) == peerPayload &&
                    reopened.ReadComposerDraftWriteGuard(peer.ThreadId) == draftGuard && reopened.ReadComposerQueue().Count == 0,
                    "fresh independent SQLite reopen preserves only the genuine source settlements and the exact unrelated peer draft");
                Console.WriteLine("Native peer unread accepted: physical ordinary peer completion, foreground return and failed-run controls, preserved manual mark and SQLite.");

                bool PreservedPeer() => Payload(peer.ThreadId) == peerPayload && Payload(manual.ThreadId) == manualPayload &&
                    observer.ReadComposerDraftWriteGuard(peer.ThreadId) == draftGuard && observer.ReadComposerQueue().Count == 0;
                Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row &&
                    row.Thread.ThreadId == id);
                ThreadRow Mounted(string id) => (ThreadRow)Row(id).DataContext!;
                bool Unread(string id) => Mounted(id).IsUnread;
                bool Dot(string id) => Row(id).GetVisualDescendants().OfType<Ellipse>().Any(dot =>
                    dot.Width == 5 && dot.Height == 5 && dot.IsEffectivelyVisible);
                bool CompletedCaption(string id) => Row(id).GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.Classes.Contains("runningStatus") && text.IsEffectivelyVisible &&
                    (text.Text is "Completed" or "已完成"));
                Avalonia.Point MovePointerToComposer(string activeId)
                {
                    Require(vm.ActiveThread?.ThreadId == activeId && window.IsActive && input.IsFocused &&
                        input.IsEffectivelyVisible && input.IsEffectivelyEnabled,
                        "the physically selected ordinary composer owns focus before passive pointer movement");
                    var point = Center(input, window);
                    Require(ExactComposerHit(point), "actual window hit is inside the current composer input");
                    window.MouseMove(point);
                    Await(() => PointerAway(point, activeId),
                        "passive physical pointer movement leaves the sidebar idle and preserves exact composer focus");
                    AssertPointerAway(point, activeId);
                    return point;
                }
                bool ExactComposerHit(Avalonia.Point point) =>
                    window.InputHitTest(point) is Avalonia.Visual hit &&
                    (ReferenceEquals(hit, input) || input.IsVisualAncestorOf(hit));
                bool PointerAway(Avalonia.Point point, string activeId) =>
                    vm.ActiveThread?.ThreadId == activeId && window.IsActive && input.IsFocused &&
                    input.IsPointerOver && ExactComposerHit(point) &&
                    !Row(source.ThreadId).IsPointerOver && !Row(peer.ThreadId).IsPointerOver &&
                    !Row(manual.ThreadId).IsPointerOver &&
                    Row(source.ThreadId).GetVisualDescendants().OfType<StackPanel>().Single(panel =>
                        panel.Classes.Contains("rowIdle")).IsEffectivelyVisible;
                void AssertPointerAway(Avalonia.Point point, string activeId)
                {
                    Require(PointerAway(point, activeId),
                        "actual pointer remains in the exact composer and remounted source idle dot/caption plane is visible");
                }
                void Send(string text, int count)
                {
                    Require(input.Focus() && vm.ActiveThread?.ThreadId == source.ThreadId && (input.Text is "" or null),
                        "exact ordinary main-composer source is ready");
                    window.KeyTextInput(text);
                    Await(() => input.Text == text && send.IsEffectivelyEnabled &&
                        vm.SelectedProvider?.InstanceId == selection.InstanceId, "actual ordinary physical editor and Send readiness");
                    Click(window, send);
                    Await(() => driver.Requests.Count == count && vm.ActiveThread is { Status: ThreadStatus.Running } active &&
                        active.ThreadId == source.ThreadId, "the controlled local source request actually started");
                }
                void Finished(int count, ThreadStatus status)
                {
                    Await(() => observer.GetThread(source.ThreadId) is { } durable && durable.Turns.Count == count &&
                        durable.Turns[^1].Execution?.Status == status &&
                        Mounted(source.ThreadId).Thread.Status == status &&
                        Mounted(source.ThreadId).Thread.Turns.Count == count &&
                        Mounted(source.ThreadId).Thread.Turns[^1].TurnId == durable.Turns[^1].TurnId &&
                        !Mounted(source.ThreadId).IsRunning, "exact durable source settlement and actual mounted status");
                    Pump(160);
                }
            }
            finally
            {
                driver.ReleaseAll();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
            string Payload(string id) => JsonSerializer.Serialize(observer.GetThread(id)!, LiberCodeJsonContext.Default.ThreadRecord);
        }
        finally { root.Delete(recursive: true); }

        static void Await(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 325 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }

    private sealed class PeerCompletionUnreadDriver : IStreamingProviderDriver
    {
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Offline peer unread fixture";
        public List<ProviderTurnRequest> Requests { get; } = [];
        private readonly List<TaskCompletionSource<bool>> _releases = [];
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The inert fixture never starts a provider.");
        public void Release(int count, bool succeeded) => _releases[count - 1].TrySetResult(succeeded);
        public void ReleaseAll()
        {
            foreach (var release in _releases) release.TrySetResult(false);
        }
        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _releases.Add(release);
            Requests.Add(request);
            var count = Requests.Count;
            if (!await release.Task.WaitAsync(cancellationToken))
                throw new InvalidOperationException("Inert controlled fixture failure");
            yield return new(ProviderStreamEventKind.Completed, $"Offline peer fixture {count}");
        }
    }
}
