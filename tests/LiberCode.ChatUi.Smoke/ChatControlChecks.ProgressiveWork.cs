using Stopwatch = System.Diagnostics.Stopwatch;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ProgressiveWorkDisclosure()
    {
        if (CaptureColdPerformanceFrame()) return;
        LongTimelinePerformanceBaseline();
        Probe(600, expectDeferred: true);
        Probe(11, expectDeferred: true, mixed: true);
        Probe(4, expectDeferred: false);
        ProbeOuter();

        static void Probe(int count, bool expectDeferred, bool mixed = false)
        {
            var items = Enumerable.Range(0, count).Select(i =>
                mixed && i >= 8
                    ? new TurnActivityItem($"edit-{i}", ActivityKind.FileEdit, $"fixture-{i}.cs", "Edited fixture", Time,
                        AddedLines: 1, RemovedLines: 0)
                    : new TurnActivityItem($"batch-command-{i}", ActivityKind.Command,
                        $"echo 'fixture {i}' | grep --fixed-strings fixture", "",
                        Time, CommandOutput: $"output for step {i}", Lifecycle: TurnActivityLifecycle.Completed)).ToArray();
            var turn = new ChatTurnViewModel(new ChatTurnRecord($"progressive-{count}", "Prompt", "Answer",
                "Codex", "Offline", "", Time, items, [], Execution: new(Selection, null, null), WorkLog: MakeWork(0)));
            var log = new TurnWorkLogView { DataContext = turn };
            var window = new Window { Width = 660, Height = 570, Content = log };
            window.Show();
            try
            {
                Pump(160);
                Click(window, log.FindControl<Button>("TurnWorkHeader")!, 250);
                var header = log.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader"));
                var group = (TurnActivityGroupViewModel)header.DataContext!;
                if (mixed)
                    Require(group.Label.Contains('8') && group.Label.Contains('3'), "the mixed summary reports both command and file counts");
                var placeholder = log.GetVisualDescendants().OfType<Border>()
                    .Single(border => border.Classes.Contains("workGroupPlaceholder"));
                var initial = Stopwatch.GetTimestamp();
                RaiseClick(header);
                var handlerMilliseconds = Stopwatch.GetElapsedTime(initial).TotalMilliseconds;
                Require(group.IsExpanded && group.IsPreparingEntries == expectDeferred,
                    $"the click immediately gives the correct expanded/loading state ({count}: expanded={group.IsExpanded}, preparing={group.IsPreparingEntries}, items={group.PresentedEntries.Count})");
                if (expectDeferred)
                {
                    Require(group.PresentedEntries.Count == 0 && placeholder.IsEffectivelyVisible && VisibleSteps().Count == 0,
                        "first click exposes the lightweight placeholder before any command-row templates");
                    RaiseClick(header);
                    Require(!group.IsExpanded && !group.IsPreparingEntries, "a second click cancels the pending expansion");
                    Pump(165);
                    Require(group.PresentedEntries.Count == 0 && VisibleSteps().Count == 0,
                        "cancelled callback must not realize rows while the group is closed");
                    RaiseClick(header);
                }
                else
                {
                    Require(!placeholder.IsEffectivelyVisible && group.PresentedEntries.Count == count,
                        "small groups bind their real rows immediately without the loading treatment");
                }

                Pump(340);
                Require(group.IsExpanded && !group.IsPreparingEntries && !placeholder.IsEffectivelyVisible &&
                    group.PresentedEntries.Count == count, "the placeholder is replaced by the original complete list");
                var viewport = log.GetVisualDescendants().OfType<WorkGroupScrollViewer>().Single(x => x.IsEffectivelyVisible);
                var list = viewport.GetVisualDescendants().OfType<ItemsControl>()
                    .Single(x => ReferenceEquals(x.ItemsSource, group.PresentedEntries));
                var realizedCount = VisibleSteps().Count;
                Require(realizedCount > 0 && (!expectDeferred || realizedCount < 60),
                    "viewport virtualization keeps realized command controls proportional to the visible surface");
                if (count > 100)
                {
                    list.ScrollIntoView(count - 11);
                    Pump(210);
                    Require(VisibleSteps().Any(button => button.DataContext is TurnActivityViewModel activity &&
                        activity.Item.Id == items[count - 11].Id), "unrealized later steps remain reachable");
                    var previousOffset = viewport.Offset.Y;
                    RaiseClick(header);
                    Pump(250);
                    Click(window, header, settleMs: 0);
                    Require(group.IsExpanded && !group.IsPreparingEntries && group.PresentedEntries.Count == count,
                        "warm reopen uses the same realized list without returning to the placeholder");
                    Pump(270);
                    Near(viewport.Offset.Y, previousOffset, "warm reopen preserves the nested scroll offset");
                }

                Console.WriteLine($"Work group {count} steps{(mixed ? " (8 commands plus 3 edits)" : "")}: click {handlerMilliseconds:F1} ms on this headless run; {realizedCount} initially realized.");

                List<Button> VisibleSteps() => log.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("workStep")).ToList();
            }
            finally { window.Close(); }
        }

        static void ProbeOuter()
        {
            var turn = new ChatTurnViewModel(new ChatTurnRecord("busy-outer", "Prompt", "Answer",
                "Codex", "Offline", "", Time, [], [], Execution: new(Selection, null, null), WorkLog: MakeWork(40)));
            var log = new TurnWorkLogView { DataContext = turn };
            var window = new Window { Width = 660, Height = 530, Content = log };
            window.Show();
            try
            {
                Pump(145);
                var toggle = log.FindControl<Button>("TurnWorkHeader")!;
                var placeholder = log.GetVisualDescendants().OfType<Border>()
                    .Single(border => border.Classes.Contains("workOuterPlaceholder"));
                RaiseClick(toggle);
                Require(turn.IsWorkExpanded && turn.IsPreparingWorkRows && placeholder.IsEffectivelyVisible &&
                    turn.PresentedWorkRows.Count == 0, "large outer disclosure paints before it attaches its Markdown rows");
                RaiseClick(toggle);
                Pump(150);
                Require(!turn.IsWorkExpanded && !turn.IsPreparingWorkRows && turn.PresentedWorkRows.Count == 0,
                    "outer close supersedes a pending layout");
                RaiseClick(toggle);
                Pump(360);
                Require(turn.IsWorkExpanded && !turn.IsPreparingWorkRows && turn.PresentedWorkRows.Count == 40,
                    "outer disclosure reveals all intermediate rows");
            }
            finally { window.Close(); }
        }

        // No dispatcher pump here: inspect exactly what the real button handler
        // has done before any animation or input continuation can run.
        static void RaiseClick(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
