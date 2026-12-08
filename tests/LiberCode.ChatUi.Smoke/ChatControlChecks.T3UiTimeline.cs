using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 15a3ce8 apps/web/src/components/chat/MessagesTimeline.active-tools.test.ts:
    // "preserves chronological order and the latest activity, expanded=%s".
    private static void T3UiLongActiveTools()
    {
        foreach (var shouldExpand in new[] { false, true })
        {
            var turn = new ChatTurnViewModel(new ChatTurnRecord("long-active-run", "Prompt", "", "Codex", "Offline",
                "", Time, [], [], Execution: new(Selection, null, null))) { IsLive = true };
            var activities = Enumerable.Range(0, 1000).Select(index => new TurnActivityItem(
                $"work-{index}", index % 2 == 0 ? ActivityKind.Reasoning : ActivityKind.Command,
                $"tool{index}", index % 2 == 0 ? $"Thought {index}" : "", Time,
                Lifecycle: index == 999 ? TurnActivityLifecycle.Running : TurnActivityLifecycle.Completed)).ToArray();
            var log = new TurnWorkLogView { DataContext = turn };
            var window = new Window { Width = 700, Height = 630, Content = new ScrollViewer { Content = log } };
            window.Show();
            try
            {
                Apply("ConfigureLiveActivity", "Codex");
                Apply("ObserveLiveProviderOutput", "正在执行工具…");
                Apply("SetLiveActivities", (object)activities);
                Pump(140);
                var header = log.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Classes.Contains("workGroupHeader") && button.IsEffectivelyVisible);
                var group = (TurnActivityGroupViewModel)header.DataContext!;
                if (shouldExpand) Click(window, header, 530);
                Require(group.HasLiveHeader && group.HeaderLabel.Contains("999", StringComparison.Ordinal) &&
                    group.IsExpanded == shouldExpand && group.Entries[0].Item.Id == "work-0",
                    "latest tool, group anchor, and fold survive a 1,000-entry run");
                Require(group.Entries.Select(row => row.Item.Id).SequenceEqual(activities.Select(item => item.Id)) &&
                    group.Entries[^2].Item.Detail == "Thought 998", "equal timestamps preserve chronological order and previous thought");
                Require(shouldExpand
                    ? group.PresentedEntries.Select(row => row.Item.Id).SequenceEqual(activities.Select(item => item.Id))
                    : group.PresentedEntries.Count == 0, "real disclosure exposes the same history only after expansion");
            }
            finally { window.Close(); }

            void Apply(string method, params object?[] parameters) => typeof(ChatTurnViewModel)
                .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(turn, parameters);
        }
        Console.WriteLine("T3 active tools: 1,000 same-timestamp entries preserve order, latest activity and both fold states.");
    }
}
