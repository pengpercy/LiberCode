using System.Reflection;
using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 15a3ce8 packages/client-runtime/src/work-log/threadFeed.test.ts:2722.
    internal static void T3NativeFeedThoughtCap()
    {
        const string opening = "Synthetic thought ";
        var prefix = opening.PadRight(199, 'a');
        var longDetail = prefix + "👩‍💻 remaining first line\n" +
            string.Concat(Enumerable.Repeat("Synthetic additional detail\n", 100));
        const string shortDetail = "Short synthetic thought";
        var turn = new ChatTurnViewModel(new("fixture-thought", "Fixture prompt", "", "Fixture", "Offline",
            "", Time, [], [], Execution: new(Selection, null, null))) { IsLive = true };
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(ChatTurnViewModel).GetMethod("ConfigureLiveActivity", flags)!.Invoke(turn, ["Fixture"]);
        typeof(ChatTurnViewModel).GetMethod("ObserveLiveProviderOutput", flags)!.Invoke(turn, ["正在思考…"]);
        var setActivities = typeof(ChatTurnViewModel).GetMethod("SetLiveActivities", flags)!;
        var item = new TurnActivityItem("thought", ActivityKind.Reasoning, "Fixture thought", longDetail, Time,
            Lifecycle: TurnActivityLifecycle.Running);
        setActivities.Invoke(turn, [new[] { item }]);
        var group = (TurnActivityGroupViewModel)turn.PresentedWorkRows.Single();
        var row = group.Entries.Single();
        Require(group.HasLiveHeader && group.HeaderLabel == prefix + "..." &&
                !group.HeaderLabel.Contains('\n') && row.Detail == longDetail,
            "live thought stand-in is single-line and bounded without breaking a grapheme or changing the detail");

        setActivities.Invoke(turn, [new[] { item with { Detail = shortDetail } }]);
        Require(ReferenceEquals(group, turn.PresentedWorkRows.Single()) && ReferenceEquals(row, group.Entries.Single()) &&
                group.HeaderLabel == shortDetail && row.Detail == shortDetail,
            "the existing live group updates its short preview without artificial truncation");
    }
}
