using System.Reflection;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void ComposerQueueRace()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-composer-window-race-");
        MainWindowViewModel? desktop = null;
        SqliteOrchestrationEngine? userWindow = null;
        try
        {
            var db = Path.Combine(directory.FullName, "local.sqlite");
            using var otherWindow = new SqliteOrchestrationEngine(db);
            userWindow = new SqliteOrchestrationEngine(db);
            const string project = "local-only-queue-fixture";
            userWindow.WriteSetting($"project.location:{project}", directory.FullName);
            var thread = userWindow.CreateThread(project, "Fixture", "Competing window", Selection);
            var first = new StoredComposerPrompt(Guid.NewGuid(), thread.ThreadId, "First", Selection, null, null, 1);
            var next = first with { Id = Guid.NewGuid(), Text = "Next", QueueOrder = 2 };
            Require(userWindow.TryQueueComposerPrompt(first, false) && userWindow.TryQueueComposerPrompt(next, false),
                "both prompts have real local SQLite queue rows");
            desktop = new MainWindowViewModel(userWindow) { ActiveThread = thread };
            Require(desktop.QueuedPrompts.Select(item => item.Id).SequenceEqual([first.Id, next.Id]),
                "user window initially sees both pending records");
            Require(otherWindow.TryClaimComposerPrompt(thread.ThreadId, first.Id),
                "the first window acquired the durable claim");

            // Same dispatcher used by the queue control after provider selection
            // validation. Neither window starts a provider; the winner is simulated
            // only by its committed SQLite claim.
            var advance = typeof(MainWindowViewModel).GetMethod("TryRunNextQueuedPrompt",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            advance.Invoke(desktop, [thread.ThreadId, true]);
            Require(desktop.QueuedPrompts.Select(item => item.Id).SequenceEqual([next.Id]) &&
                desktop.AttachmentFeedback is "另一窗口已领取该会话的排队消息，本窗口不会重复发送。" or
                    "Another window claimed this conversation’s queued message. This window will not send it again.",
                "losing window removes only its stale copy and preserves the later prompt");
            advance.Invoke(desktop, [thread.ThreadId, true]);
            Require(desktop.QueuedPrompts.Select(item => item.Id).SequenceEqual([next.Id]) &&
                userWindow.ReadComposerQueue().Single(item => item.Id == next.Id).Claimed == false &&
                userWindow.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "a repeat dispatch action cannot overtake the first claim or show phantom work");
        }
        finally
        {
            if (desktop is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(desktop, []);
            userWindow?.Dispose();
            directory.Delete(recursive: true);
        }
        Console.WriteLine("Composer competing window: real SQLite queue / no repeated local dispatch or ghost progress.");
    }
}
