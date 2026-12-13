using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline
{
    internal bool QuoteWorkActivity(ChatTurnViewModel turn, TurnActivityViewModel activity)
    {
        if (_workspace?.BeginActivityReply(turn, activity) != true) return false;
        if (TopLevel.GetTopLevel(this) is MainWindow window &&
            window.FindControl<Composer>("ChatComposer") is { } editor)
            Dispatcher.UIThread.Post(editor.FocusEditor, DispatcherPriority.Input);
        return true;
    }

    private void ScrollToActivityReply(string turnId, string activityId)
    {
        var index = FindDisplayedTurn(turnId);
        if (_workspace is not { } workspace || index < 0 ||
            workspace.ActiveTurns[index].VisibleActivities.Count(a => a.CanQuoteThisStep && a.Item.Id == activityId) != 1)
            return;

        var turn = workspace.ActiveTurns[index];
        // An explicit jump to a citation is allowed to open its containing group.
        // This is not search's temporary reveal and never opens command output.
        turn.EnsureWorkExpandedForNavigation(activityId);
        if (FindCitationGroup(turn, activityId) is { } group) group.EnsureExpandedForNavigation();
        JumpToIndex(index, workActivityId: activityId);
    }

    private static TurnActivityGroupViewModel? FindCitationGroup(ChatTurnViewModel turn, string activityId) =>
        turn.PresentedWorkRows.OfType<TurnActivityGroupViewModel>()
            .FirstOrDefault(group => group.Entries.Any(activity => activity.Item.Id == activityId));

    private static Control? LocateWorkCitationTarget(ChatTurnViewModel turn, Control? row, string activityId)
    {
        if (row is null) return null;
        var activity = turn.VisibleActivities.FirstOrDefault(a => a.CanQuoteThisStep && a.Item.Id == activityId);
        if (activity is null) return null;
        var target = row.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
            control.IsEffectivelyVisible && control.Classes.Contains("workCitationTarget") && ReferenceEquals(control.DataContext, activity));
        if (target is not null) return target;
        // Tool groups have their own virtualized scroll panel. Realize the exact
        // entry there before trying to anchor the parent transcript.
        if (FindCitationGroup(turn, activityId) is { } group)
        {
            var entries = group.PresentedEntries;
            for (var i = 0; i < entries.Count; i++)
                if (ReferenceEquals(entries[i], activity))
                {
                    row.GetVisualDescendants().OfType<ItemsControl>()
                        .FirstOrDefault(list => ReferenceEquals(list.ItemsSource, entries))?.ScrollIntoView(i);
                    break;
                }
        }
        return null;
    }
}
