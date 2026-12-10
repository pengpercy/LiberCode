using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeVisitProjection()
    {
        var seed = new InMemoryOrchestrationEngine();
        var first = seed.CreateThread("visit-fixture", "Fixture", "First", Selection);
        var second = first with { ThreadId = "visit-second", Title = "Second" };
        var left = new MainWindowViewModel(new InMemoryOrchestrationEngine([first, second]), staticPreview: true);
        var right = new MainWindowViewModel(new InMemoryOrchestrationEngine([first, second]), staticPreview: true);
        left.SelectThreadCommand.Execute(first);
        right.SelectThreadCommand.Execute(second);

        // Inject local unread projections, not a running/completed provider event.
        left.MarkUnread(first);
        left.MarkUnread(second);
        right.MarkUnread(first);
        left.RenameThread(second, "Updated inactive fixture");
        Require(left.ActiveThread?.ThreadId == first.ThreadId &&
                left.RecentThreads.All(row => row.IsUnread),
            "an unrelated passive row update does not mark the selected or inactive fixture as read");

        left.SelectThreadCommand.Execute(first);
        Require(!left.RecentThreads.Single(row => row.Thread.ThreadId == first.ThreadId).IsUnread &&
                left.RecentThreads.Single(row => row.Thread.ThreadId == second.ThreadId).IsUnread &&
                right.RecentThreads.Single(row => row.Thread.ThreadId == first.ThreadId).IsUnread &&
                right.ActiveThread?.ThreadId == second.ThreadId,
            "explicitly revisiting an already selected row clears only its local unread state, not either peer");
    }
}
