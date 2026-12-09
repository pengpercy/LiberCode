using System.Reflection;
using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 15a3ce8 packages/client-runtime/src/work-log/threadFeed.test.ts:2325.
    internal static void T3NativeFeedFailureGroup()
    {
        TurnActivityItem[] recorded =
        [
            new("first", ActivityKind.Command, "Recorded first step", "", Time,
                Lifecycle: TurnActivityLifecycle.Completed),
            new("failed", ActivityKind.Command, "Recorded unsuccessful step", "", Time,
                CommandOutput: "Synthetic exit status 1", Lifecycle: TurnActivityLifecycle.Failed),
            new("last", ActivityKind.Command, "Recorded last step", "", Time,
                Lifecycle: TurnActivityLifecycle.Completed),
        ];
        var live = new ChatTurnViewModel(new("fixture-live", "Fixture question", "", "Fixture", "Offline",
            "", Time, [], [], Execution: new(Selection, null, null))) { IsLive = true };
        var setActivities = typeof(ChatTurnViewModel).GetMethod("SetLiveActivities",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        setActivities.Invoke(live, [(object)recorded]);
        Check(live);

        var settled = new ChatTurnViewModel(new("fixture-settled", "Fixture question", "Fixture answer",
            "Fixture", "Offline", "", Time, recorded, [], Execution: new(Selection, null, null)));
        Require(settled.ShowWorkHeader && !settled.ShowWorkDetails && settled.HasFinalReply,
            "settled outer fold initially hides work and keeps the answer");
        settled.IsWorkExpanded = true;
        Check(settled);
        Require(settled.HasFinalReply, "opening completed work does not displace the answer");

        void Check(ChatTurnViewModel turn)
        {
            var group = (TurnActivityGroupViewModel)turn.PresentedWorkRows.Single();
            Require(group.Entries.Select(row => row.Item.Id).SequenceEqual(recorded.Select(item => item.Id)) &&
                    group.Entries[1].Item.Lifecycle == TurnActivityLifecycle.Failed &&
                    group.Entries[1].Item.CommandOutput == "Synthetic exit status 1" && !group.IsExpanded,
                "the failed middle item remains in one collapsed group with its exact display data");
        }
    }
}
