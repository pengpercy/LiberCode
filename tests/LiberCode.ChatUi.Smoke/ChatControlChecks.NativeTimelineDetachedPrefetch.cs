using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using LiberCode.Core.Orchestration;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTimelineDetachedPrefetch()
    {
        var (workspace, _) = CreatePerformanceTimeline();
        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Width = 730, Height = 495, Content = timeline };
        window.Show();
        try
        {
            Pump(350);
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var list = timeline.FindControl<ItemsControl>("TurnList")!;
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var count = workspace.GetType().GetMethod("LoadEarlierHistory", hidden)!
                .Invoke(workspace, ["perf-turn-200"]);
            bool Detached() => (bool)workspace.GetType().GetProperty("HasNewerHistory", hidden)!.GetValue(workspace)!;
            Require(count is > 0 && Detached(), "the real history projection has a detached window with a newer gap");
            Pump(300);
            var before = workspace.ActiveTurns.ToArray();
            var maximum = scroll.ScrollBarMaximum.Y;
            Require(maximum > 2200 && list.GetRealizedContainers().Any() &&
                before.Any(turn => turn.Record.TurnId == "perf-turn-200"), "a measurable detached viewport surrounds the remembered turn");
            scroll.Offset = new Vector(scroll.Offset.X, maximum - 925);
            Pump(300);
            var start = scroll.Offset.Y;
            maximum = scroll.ScrollBarMaximum.Y;
            Require(maximum - start > 730 && start > 0 && workspace.ActiveTurns.SequenceEqual(before),
                "initial placement away from the detached gap never prefetches it");
            var point = scroll.TranslatePoint(new Point(scroll.Bounds.Width / 2, scroll.Bounds.Height / 2), window)!.Value;
            window.MouseWheel(point, new Vector(0, -8), default);
            Pump(700);
            var after = workspace.ActiveTurns.ToArray();
            Require(after.Length == before.Length + TimelineHistoryPaging.EarlierUserTurns,
                "downward scroll before the detached gap prefetches one contiguous newer page");
            Require(before.SequenceEqual(after.Take(before.Length)) && Detached() &&
                after.Select(turn => turn.Record.TurnId).Distinct().Count() == after.Length,
                "prefetch preserves the same loaded rows and remains detached from the live tail");
            var visible = list.GetRealizedContainers().Where(row =>
                row.TranslatePoint(default, scroll) is { } p && p.Y < scroll.Viewport.Height && p.Y + row.Bounds.Height > 0)
                .Select(row => list.IndexFromContainer(row)).ToArray();
            Require(scroll.Offset.Y > start && scroll.Offset.Y < maximum && visible.Any(i => i >= 0 && i < before.Length),
                "the measured viewport remains within the original detached history and never follows the live tail");
            Pump(400);
            Require(workspace.ActiveTurns.SequenceEqual(after), "passive layout never recursively prefetches the next detached page");
        }
        finally { window.Close(); }
    }
}
