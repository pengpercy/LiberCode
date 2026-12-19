using System.Reflection;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFocusSettledAnnouncements()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "focus-settled-announcements-fixture";
        const string firstTitle = "First offline completion", secondTitle = "Second offline completion";
        var root = Directory.CreateTempSubdirectory("lc-native-announcement-settle-");
        try
        {
            using var db = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            db.WriteSetting("providers.enableUpdateChecks", "false");
            db.WriteSetting("providers.configured", "[]");
            db.WriteSetting("project.location:" + project, root.FullName);
            var foreground = db.CreateThread(project, "Fixture", "Foreground draft", Selection);
            var a = db.CreateThread(project, "Fixture", firstTitle, Selection);
            var b = db.CreateThread(project, "Fixture", secondTitle, Selection);
            var vm = new MainWindowViewModel(db) { ActiveThread = foreground };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1050, Height = 760, DataContext = vm };
            var clock = new FocusAnnouncementsTestClock();
            typeof(MainWindow).GetField("_backgroundAnnouncementClock", hidden)?.SetValue(window, clock);
            try
            {
                window.Show();
                window.Activate();
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var side = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var region = window.FindControl<TextBlock>("BackgroundThreadAnnouncementRegion")!;
                WaitFor(() => window.IsActive && vm.ActiveThread?.ThreadId == foreground.ThreadId &&
                    input.IsEffectivelyVisible && region.IsEffectivelyVisible && string.IsNullOrEmpty(region.Text),
                    "mounted native main window owns the real Composer and background announcement region");
                var row = side.GetVisualDescendants().OfType<Button>().Single(control =>
                    control.IsEffectivelyVisible && control.Classes.Contains("threadRow") &&
                    control.DataContext is ThreadRow entry && entry.Thread.ThreadId == foreground.ThreadId);
                Require(row.Focus() && row.IsFocused && !input.IsFocused, "actual sidebar receives initial native focus");
                var peer = ControlAutomationPeer.CreatePeerForElement(region)!;
                Require(peer.GetLiveSetting() == AutomationLiveSetting.Polite && !region.Focusable,
                    "the exact mounted peer is a noninteractive polite live region");
                var notices = new List<string>();
                peer.PropertyChanged += (_, args) =>
                {
                    if (args.Property == AutomationElementIdentifiers.NameProperty && args.NewValue is string { Length: > 0 } text)
                        notices.Add(text);
                };
                var idleA = new BackgroundThreadAnnouncement.Snapshot(a.ThreadId, firstTitle, null, null, null, null, null, false);
                var idleB = new BackgroundThreadAnnouncement.Snapshot(b.ThreadId, secondTitle, null, null, null, null, null, false);
                var current = new BackgroundThreadAnnouncement.Snapshot(foreground.ThreadId, foreground.Title, null, null, null, null, null, false);
                Publish(idleA, idleB, current);
                var doneA = idleA with { RunId = "known-a", Terminal = BackgroundThreadAnnouncement.Outcome.Done };
                var doneB = idleB with { RunId = "known-b", Terminal = BackgroundThreadAnnouncement.Outcome.Done };
                Publish(doneA, idleB, current);
                Publish(doneA, doneB, current);
                clock.Advance(200);
                Require(input.Focus() && input.IsFocused, "actual focus changes from sidebar to the same owner's composer at 200 ms");
                clock.Advance(200);
                Console.WriteLine("Native polite announcement preflight: two exact background frames and actual composer focus at 200ms.");
                Require(notices.Count == 0 && string.IsNullOrEmpty(region.Text) && input.IsFocused,
                    "W1178 red: background announcements must wait through the focus-settling point");
                clock.Advance(49);
                Require(notices.Count == 0 && string.IsNullOrEmpty(region.Text), "the native peer remains silent through 449ms");
                clock.Advance(1);
                Require(notices.Count == 1 && notices[0] == peer.GetName() &&
                    notices[0] is "Done: First offline completion. Done: Second offline completion" or
                        "已完成：First offline completion. 已完成：Second offline completion" &&
                    input.IsFocused && vm.ActiveThread?.ThreadId == foreground.ThreadId,
                    "exactly one ordered native polite event arrives at 450ms without changing focus or foreground owner");
                Publish(doneA, doneB with { Pending = BackgroundThreadAnnouncement.Request.Approval, RequestId = "offline-policy-prompt" }, current);
                Require(notices.Count == 2 && notices[^1] is "Needs approval: Second offline completion" or "需要审批：Second offline completion",
                    "a new approval notice stays immediate without entering the completed-notice debounce");
                Publish(doneA with { RunId = "retired-window-candidate" }, doneB, current);
                Require(notices.Count == 2, "a new background completion is pending before view rebind");
                window.DataContext = null;
                clock.Advance(300);
                Require(notices.Count == 2 && string.IsNullOrEmpty(region.Text),
                    "a completion queued by a retired view owner never announces after rebind");
                Require(new[] { a, b, foreground }.All(t => db.GetThread(t.ThreadId)!.Turns.Count == 0) &&
                    db.ReadComposerQueue().Count == 0, "the native polite visitor fixture sends or persists no provider request");
                Console.WriteLine("Native polite announcement accepted: exact focus quiet interval, joined result, and immediate approval.");

                void Publish(params BackgroundThreadAnnouncement.Snapshot[] snapshots) =>
                    typeof(MainWindowViewModel).GetMethod("PublishBackgroundAnnouncementFrame", hidden)!.Invoke(vm, [snapshots]);
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class FocusAnnouncementsTestClock : TimeProvider
    {
        private long _milliseconds;
        private OneShot? _timer;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _milliseconds;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Require(period == Timeout.InfiniteTimeSpan && dueTime >= TimeSpan.Zero, "polite background timer is single-shot");
            return _timer = new OneShot(callback, state, _milliseconds + checked((long)dueTime.TotalMilliseconds));
        }

        public void Advance(long delta)
        {
            _milliseconds += delta;
            if (_timer is { Retired: false } timer && timer.Due <= _milliseconds) timer.Fire();
            Pump(35);
        }

        private sealed class OneShot(TimerCallback callback, object? state, long due) : ITimer
        {
            internal long Due { get; } = due;
            internal bool Retired { get; private set; }
            internal void Fire()
            {
                if (Retired) return;
                Retired = true;
                callback(state);
            }
            public bool Change(TimeSpan dueTime, TimeSpan period) => false;
            public void Dispose() => Retired = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
