using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeFeedArrivalOrder()
    {
        const string firstTime = "2026-06-20T00:00:09+00:00";
        const string earlierTimestamp = "2026-06-20T00:00:01+00:00";
        const string lastTime = "2026-06-20T00:00:02+00:00";
        var first = new TurnActivityItem("first", ActivityKind.ReadOrSearch, "First recorded fixture", "", firstTime,
            Lifecycle: TurnActivityLifecycle.Completed);
        var second = new TurnActivityItem("second", ActivityKind.ReadOrSearch, "Second recorded fixture", "", lastTime,
            Lifecycle: TurnActivityLifecycle.Completed);
        var progress = new TurnProgressMessage(1, "Between recorded rows", earlierTimestamp);
        var turn = new ChatTurnViewModel(new ChatTurnRecord("arrival-order-fixture", "Prompt", "",
            "Offline", "Fixture", "", firstTime, [first, second], [],
            WorkLog: new(firstTime, 1000, [progress], ""))) { IsWorkExpanded = true };
        var rows = turn.PresentedWorkRows;
        Require(rows.Count == 3 &&
            rows[0] is TurnActivityViewModel observedFirst && ReferenceEquals(observedFirst.Item, first) &&
            rows[1] is TurnProgressViewModel observedProgress && ReferenceEquals(observedProgress.Message, progress) &&
            rows[2] is TurnActivityViewModel observedSecond && ReferenceEquals(observedSecond.Item, second),
            "native work feed keeps activity order and the progress anchor instead of sorting mixed rows by timestamps");
    }
}
