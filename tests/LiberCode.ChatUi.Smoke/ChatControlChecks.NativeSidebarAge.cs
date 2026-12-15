using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarAge()
    {
        var store = new InMemoryOrchestrationEngine();
        store.CreateThread("age", "Fixture", "Hour", Selection);
        store.CreateThread("age", "Fixture", "Day", Selection);
        var vm = new MainWindowViewModel(store, staticPreview: true);
        var language = vm.Settings.VisibleGroups.SelectMany(group => group.Pages).Single(page => page.Name == "General")
            .Cards.SelectMany(card => card.Rows).Single(row => row.Name == "语言");
        var prior = language.Value;
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 460, Height = 740, Content = sidebar };
        try
        {
            language.Value = "English";
            window.Show();
            Pump(300);
            var clock = (DispatcherTimer)typeof(ThreadAgeTextBlock)
                .GetField("Clock", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            Require(vm.RecentThreads.Count == 2 && vm.VisibleRecentThreads.Count == 2 && clock.IsEnabled, "two ordinary rows share the attached sidebar clock");

            // Do not let an unrelated wall-clock minute tick satisfy the assertion.
            var left = 60_000 - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 60_000;
            if (left < 6_000) Pump((int)left + 120);
            var start = DateTimeOffset.UtcNow;
            var hourDue = start.AddMilliseconds(1_250);
            var dayDue = start.AddMilliseconds(2_100);
            Stamp(1, dayDue.AddDays(-1));
            Stamp(0, hourDue.AddHours(-1));
            Pump(120);
            var hour = Age(0);
            var day = Age(1);
            Require(hour.Text == "59m" && day.Text == "23h" && DateTimeOffset.UtcNow < hourDue,
                "the actual mounted controls start immediately below their own boundaries");
            var guard = Environment.TickCount64 + 3_500;
            while ((hour.Text != "1h" || day.Text != "1d") && Environment.TickCount64 < guard) DriveClock();
            var now = DateTimeOffset.UtcNow;
            Require(now >= dayDue && now.Ticks / TimeSpan.TicksPerMinute == start.Ticks / TimeSpan.TicksPerMinute &&
                    ReferenceEquals(hour, Age(0)) && ReferenceEquals(day, Age(1)),
                "the same two live rows crossed both deadlines before the next wall minute");
            Require(hour.Text == "1h", "the sidebar must update at the session hour before the next wall minute");
            Require(day.Text == "1d", "the next visible session also reaches its own day boundary");

            sidebar.IsVisible = false;
            Pump(80);
            Require(!clock.IsEnabled, "a hidden sidebar holds no relative age deadline");
            Stamp(0, DateTimeOffset.UtcNow);
            Stamp(1, null);
            Pump(80);
            Require(!clock.IsEnabled, "hidden binding updates cannot restart the clock");
            sidebar.IsVisible = true;
            Pump(120);
            Require(clock.IsEnabled && Age(0).Text == "<1m" && Age(1).Text == vm.VisibleRecentThreads[1].Status,
                "reopening uses the latest timestamp and the other row's unmodified fallback");
            sidebar.DataContext = null;
            Pump(100);
            Require(!clock.IsEnabled, "dropping the row owner releases both deadlines");
            language.Value = "简体中文";
            Stamp(0, DateTimeOffset.UtcNow);
            Stamp(1, DateTimeOffset.UtcNow.AddMinutes(-5).AddSeconds(-5));
            sidebar.DataContext = vm;
            Pump(150);
            Require(clock.IsEnabled && Age(0).Text == "刚刚" && Age(1).Text == "5 分钟",
                "the same native control retains Chinese labels");
            window.Content = null;
            Pump(80);
            Require(!clock.IsEnabled && store.ListThreads().All(t => t.Turns.Count == 0),
                "detaching the final rows stops the timer without submitting a turn");

            void Stamp(int index, DateTimeOffset? at)
            {
                var row = vm.RecentThreads[index];
                vm.RecentThreads[index] = row with { Thread = row.Thread with { LastActivityAt = at } };
                // The sidebar binds the awake shelf, not the source collection.
                typeof(MainWindowViewModel).GetMethod("RefreshShelves", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm, [false]);
                Require(ReferenceEquals(vm.VisibleRecentThreads[index], vm.RecentThreads[index]),
                    "the projected row owns the stamped thread");
            }
            ThreadAgeTextBlock Age(int index) => sidebar.GetVisualDescendants().OfType<ThreadAgeTextBlock>()
                .Single(label => label.IsEffectivelyVisible && ReferenceEquals(label.DataContext, vm.VisibleRecentThreads[index]) &&
                    label.Timestamp == vm.RecentThreads[index].Thread.LastActivityAt);

            static void DriveClock()
            {
                // RunJobs drains queued work; only the platform loop promotes due timers.
                Pump(8);
                using var expiry = new CancellationTokenSource(TimeSpan.FromMilliseconds(35));
                Dispatcher.UIThread.MainLoop(expiry.Token);
                Pump(8);
            }
        }
        finally { window.Close(); language.Value = prior; }
    }
}
